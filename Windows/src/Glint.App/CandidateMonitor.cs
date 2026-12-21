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
    private readonly TranslationMemo _memo = new();
    private readonly TypingActivityTracker _tracker = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly CancellationTokenSource _stop = new();
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private Thread? _thread;
    private CandidateReader? _reader;
    private InputContext.SecureFocusTracker? _secureFocus;
    private CancellationTokenSource? _translation;
    private CandidateSnapshot? _lastSnapshot;
    private int _misses;
    private bool _hudVisible;

    public CandidateMonitor(Dispatcher ui, HudWindow hud, Func<AppSettings> settings, Func<SmartRouter> router)
    {
        _ui = ui;
        _hud = hud;
        _settings = settings;
        _router = router;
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

    public void ClearCache() => _memo.Clear();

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
        var settings = _settings();
        if (!settings.Enabled || _reader is null)
        {
            EndSession();
            return PausedIntervalMs;
        }
        if (InputContext.ForegroundProcessId() == _ownPid)
        {
            EndSession();
            return PausedIntervalMs;
        }

        // Secure input is skipped entirely: no candidate is read while a password field has focus.
        if (_secureFocus?.IsSecure == true)
        {
            EndSession();
            return StableIntervalMs;
        }

        var snapshot = _reader.Read();
        if (snapshot is null)
        {
            if (++_misses >= MissesBeforeHide)
            {
                EndSession();
            }
            return ActiveIntervalMs;
        }
        _misses = 0;

        var now = _clock.ElapsedMilliseconds;
        var activity = _tracker.Observe(snapshot.Text, snapshot.ItemRect, now, settings.DwellMilliseconds);
        _lastSnapshot = snapshot;
        switch (activity.Kind)
        {
            case CandidateActivityKind.Changed:
                CancelTranslation();
                if (_hudVisible)
                {
                    _ui.BeginInvoke(_hud.MarkStale);
                }
                break;
            case CandidateActivityKind.Dwelling:
                BeginTranslation(snapshot, activity.Revision, settings);
                break;
        }

        if (_tracker.IsDwelling)
        {
            return StableIntervalMs;
        }
        var untilDwell = _tracker.MillisecondsUntilDwell(now, settings.DwellMilliseconds);
        return untilDwell is { } ms ? (int)Math.Clamp(ms, 10, ActiveIntervalMs) : ActiveIntervalMs;
    }

    private void BeginTranslation(CandidateSnapshot snapshot, ulong revision, AppSettings settings)
    {
        CancelTranslation();
        if (InputContext.IsSecureFieldFocused(_reader!.Automation))
        {
            EndSession();
            return;
        }
        var cts = new CancellationTokenSource();
        _translation = cts;
        var target = settings.Target;
        var mode = settings.Mode;
        var candidate = new Candidate(snapshot.Text, CandidateClassifier.Classify(snapshot.Text));
        var request = new TranslationRequest(candidate, new TranslationDirection(target));
        var includeAlternatives = target.SupportsMultipleMeanings();
        var caret = InputContext.CaretRect();
        _ = Task.Run(async () =>
        {
            try
            {
                var router = _router();
                var result = await _memo.GetOrAddAsync(
                    TranslationMemo.Key(request, mode, includeAlternatives),
                    token => router.RouteAsync(request, mode, includeAlternatives, token),
                    cts.Token);
                if (cts.IsCancellationRequested || _tracker.Revision != revision)
                {
                    return;
                }
                var displayable = result?.Options
                    .Where(o => TranslationTextPolicy.IsDisplayable(o.Text, target))
                    .ToList();
                await _ui.InvokeAsync(() =>
                {
                    if (cts.IsCancellationRequested || _tracker.Revision != revision)
                    {
                        return;
                    }
                    if (displayable is null || displayable.Count == 0)
                    {
                        // Runtime misses are silent: hide rather than show stale text.
                        _hud.HideHud();
                        _hudVisible = false;
                        return;
                    }
                    _hud.SetContent(new TranslationResult(displayable), _settings());
                    _hud.ShowAt(_lastSnapshot ?? snapshot, caret, _settings());
                    _hudVisible = true;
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
                    if (!cts.IsCancellationRequested && _tracker.Revision == revision)
                    {
                        _hud.HideHud();
                        _hudVisible = false;
                    }
                });
            }
        });
    }

    private void CancelTranslation()
    {
        _translation?.Cancel();
        _translation = null;
    }

    private void EndSession()
    {
        CancelTranslation();
        _misses = 0;
        _tracker.Reset();
        _lastSnapshot = null;
        if (_hudVisible)
        {
            _hudVisible = false;
            _ui.BeginInvoke(_hud.HideHud);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _thread?.Join(1000);
    }
}
