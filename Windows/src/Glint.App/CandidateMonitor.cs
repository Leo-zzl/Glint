using System.Diagnostics;
using System.Windows.Threading;
using Glint.Core;
using Glint.Platform;

namespace Glint.App;

/// <summary>
/// Polls the IME candidate window, waits for the candidate to settle, translates it
/// and drives the HUD. Windows counterpart of MonitoringController: 40 ms polling while
/// typing, 80 ms once settled, 100 ms default dwell.
/// </summary>
public sealed class CandidateMonitor : IDisposable
{
    private const int ActiveIntervalMs = 40;
    private const int StableIntervalMs = 80;
    private const int PausedIntervalMs = 250;
    private const int MissesBeforeHide = 2;

    private readonly Dispatcher _ui;
    private readonly HudWindow _hud;
    private readonly Func<AppSettings> _settings;
    private readonly Func<SmartRouter> _router;
    private volatile CandidateSession? _session;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly CancellationTokenSource _stop = new();
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private Thread? _thread;
    private CandidateReader? _reader;
    private InputContext.SecureFocusTracker? _secureFocus;
    private int _misses;
    private volatile bool _hasCandidate;
    private int _inserting;

    /// <summary>
    /// What the HUD currently offers for insertion: the translation's token (cancelled as soon as
    /// the candidate changes or ends) and the window the candidate was typed in. UI thread only.
    /// </summary>
    private (CancellationToken Candidate, IntPtr Window)? _offer;

    public CandidateMonitor(Dispatcher ui, HudWindow hud, Func<AppSettings> settings, Func<SmartRouter> router)
    {
        _ui = ui;
        _hud = hud;
        _settings = settings;
        _router = router;
        StartSession(settings());
    }

    public CandidateReader? Reader => _reader;

    public void Start()
    {
        if (_thread is not null)
        {
            return;
        }
        // UI Automation client calls belong on an MTA thread that is not the UI thread.
        _thread = new Thread(Run) { IsBackground = true, Name = "Glint candidate monitor" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public void StopSession()
    {
        _ui.VerifyAccess();
        _session?.Invalidate();
        _session = null;
        _hud.HideHud();
    }

    public void StartSession(AppSettings settings)
    {
        _ui.VerifyAccess();
        if (settings.Enabled)
        {
            _session = new CandidateSession(settings.Target, settings.Mode, settings.DwellMilliseconds);
        }
    }

    private void Run()
    {
        _reader = new CandidateReader();
        _secureFocus = new InputContext.SecureFocusTracker(_reader.Automation);
        while (!_stop.IsCancellationRequested)
        {
            int interval;
            try
            {
                interval = Tick();
            }
            catch (Exception error)
            {
                Log.Write($"monitor tick failed: {error.GetType().Name}: {error.Message}");
                interval = PausedIntervalMs;
            }
            _stop.Token.WaitHandle.WaitOne(interval);
        }
        _secureFocus.Dispose();
        _reader.Dispose();
    }

    private int Tick()
    {
        var session = _session;
        if (session is null || _reader is null)
        {
            _misses = 0;
            return PausedIntervalMs;
        }
        if (InputContext.ForegroundProcessId() == _ownPid)
        {
            EndCandidate(session);
            return PausedIntervalMs;
        }

        // Secure input is skipped entirely: no candidate is read while a password field has focus.
        if (_secureFocus?.IsSecure == true)
        {
            EndCandidate(session);
            return StableIntervalMs;
        }

        var snapshot = _reader.Read();
        if (snapshot is null)
        {
            if (++_misses >= MissesBeforeHide)
            {
                EndCandidate(session);
            }
            return ActiveIntervalMs;
        }
        _misses = 0;
        _hasCandidate = true;

        var now = _clock.ElapsedMilliseconds;
        switch (session.Observe(snapshot.Text, snapshot.ItemRect, now))
        {
            case CandidateActivityKind.Changed:
                _ui.BeginInvoke(() =>
                {
                    if (!session.IsInvalidated && _hud.IsVisible)
                    {
                        _hud.MarkStale();
                    }
                });
                break;
            case CandidateActivityKind.Dwelling:
                BeginTranslation(snapshot, session);
                break;
        }

        if (session.IsDwelling)
        {
            return StableIntervalMs;
        }
        var untilDwell = session.MillisecondsUntilDwell(now);
        return untilDwell is { } ms ? (int)Math.Clamp(ms, 10, ActiveIntervalMs) : ActiveIntervalMs;
    }

    private void BeginTranslation(CandidateSnapshot snapshot, CandidateSession session)
    {
        if (InputContext.IsSecureFieldFocused(_reader!.Automation))
        {
            EndCandidate(session);
            return;
        }
        var cancellation = session.BeginTranslation();
        var target = session.Target;
        var mode = session.Mode;
        var candidate = new Candidate(snapshot.Text, CandidateClassifier.Classify(snapshot.Text));
        var request = new TranslationRequest(candidate, new TranslationDirection(target));
        var includeAlternatives = target.SupportsMultipleMeanings();
        var caret = InputContext.CaretRect();
        var window = Native.GetForegroundWindow();
        _ = Task.Run(async () =>
        {
            try
            {
                var router = _router();
                var result = await session.Memo.GetOrAddAsync(
                    TranslationMemo.Key(request, mode, includeAlternatives),
                    token => router.RouteAsync(request, mode, includeAlternatives, token),
                    cancellation);
                if (cancellation.IsCancellationRequested)
                {
                    return;
                }
                var displayable = result?.Options
                    .Where(o => TranslationTextPolicy.IsDisplayable(o.Text, target))
                    .ToList();
                await _ui.InvokeAsync(() =>
                {
                    if (cancellation.IsCancellationRequested)
                    {
                        return;
                    }
                    if (displayable is null || displayable.Count == 0)
                    {
                        // Runtime misses are silent: hide rather than show stale text.
                        _hud.HideHud();
                        return;
                    }
                    var settings = _settings();
                    _hud.SetContent(new TranslationResult(displayable), settings);
                    _hud.ShowAt(snapshot, caret, settings);
                    _offer = (cancellation, window);
                });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception error)
            {
                Log.Write($"translation failed: {error.GetType().Name}");
                // Runtime errors hide the translation silently instead of leaving stale text.
                await _ui.InvokeAsync(() =>
                {
                    if (!cancellation.IsCancellationRequested)
                    {
                        _hud.HideHud();
                    }
                });
            }
        }, cancellation);
    }

    private void EndCandidate(CandidateSession session)
    {
        _misses = 0;
        _hasCandidate = false;
        if (session.Reset())
        {
            _ui.BeginInvoke(() =>
            {
                if (!session.IsInvalidated)
                {
                    _hud.HideHud();
                }
            });
        }
    }

    /// <summary>
    /// Click-to-insert: replaces the pinyin still being typed with <paramref name="text"/>.
    /// Only while the IME candidate is on screen, outside password fields, and into the window
    /// that was in front when the user clicked. Logs the outcome, never the text.
    /// </summary>
    public void Insert(string text)
    {
        _ui.VerifyAccess();
        var session = _session;
        var target = Native.GetForegroundWindow();
        // The click must belong to the candidate the HUD is showing, typed in the window in front.
        if (session is null || !_hasCandidate || _offer is not { } offer
            || offer.Candidate.IsCancellationRequested || offer.Window != target
            || Native.ProcessId(target) == _ownPid
            || Interlocked.Exchange(ref _inserting, 1) == 1)
        {
            return;
        }
        _offer = null;
        _hud.HideHud();
        // Not re-checking the candidate itself: Esc is meant to make it disappear.
        bool MayInsert() => ReferenceEquals(_session, session) && !session.IsInvalidated
            && _secureFocus?.IsSecure != true;
        _ = Task.Run(async () =>
        {
            try
            {
                var outcome = await TextInserter.ReplaceCompositionAsync(text, target, MayInsert);
                Log.Write($"insert outcome={outcome} length={text.Length}");
            }
            catch (Exception error)
            {
                Log.Write($"insert failed: {error.GetType().Name}");
            }
            finally
            {
                Volatile.Write(ref _inserting, 0);
            }
        });
    }

    public void Dispose()
    {
        StopSession();
        _stop.Cancel();
        _thread?.Join(1000);
    }
}
