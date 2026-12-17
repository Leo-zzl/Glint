using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.EventHandlers;
using FlaUI.UIA3;
using Glint.Core;

namespace Glint.Platform;

public sealed record CandidateSnapshot(
    string Text,
    IReadOnlyList<string> VisibleTexts,
    int SelectedIndex,
    ScreenRect ItemRect,
    ScreenRect WindowRect,
    uint ProcessId,
    string WindowClass,
    bool IsVertical,
    bool SelectionIsExact,
    string Source);

/// <summary>
/// Reads the highlighted candidate of the active IME through UI Automation.
/// This is the Windows counterpart of AXCandidateReader + CandidateReaderRouter:
/// it only touches the IME candidate window, never the text field contents.
///
/// Sources, in order:
///  1. Windows 11 Microsoft IME: the candidate list lives inside TextInputHost.exe
///     ("Windows Input Experience" CoreWindow), under AutomationId IME_Candidate_Window.
///  2. ElementSelected events raised by IME candidate items (works even when the list
///     is not reachable by walking the window tree).
///  3. Known classic candidate window classes (Rime/Weasel, older Microsoft IME).
///  4. Throttled discovery of unknown top-most popups exposing a selected list item.
/// </summary>
public sealed partial class CandidateReader : IDisposable
{
    public static readonly HashSet<string> KnownCandidateClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.IME.UIManager.CandidateWindow.Host",
        "Microsoft.IME.CandidateWindow.View",
        "IME_CandWnd",
        "WeaselPanel",
    };

    /// <summary>AutomationIds used by the Microsoft IME candidate UI (also relied on by NVDA).</summary>
    public static readonly string[] CandidateContainerIds =
    [
        "IME_Candidate_Window",
        "IME_Prediction_Window",
        "TEMPLATE_PART_CandidatePanel",
    ];

    public const string InputHostProcess = "TextInputHost";
    public const string InputHostClass = "Windows.UI.Core.CoreWindow";

    private static readonly TimeSpan DiscoveryInterval = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan EventFreshness = TimeSpan.FromSeconds(30);

    private readonly UIA3Automation _automation = new();
    private readonly uint _ownProcessId = (uint)Environment.ProcessId;
    private readonly HashSet<string> _learnedClasses = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, string> _processNames = new();
    private readonly HashSet<string> _sourcesWithSelectionEvidence = new();
    private readonly object _eventLock = new();
    private AutomationEventHandlerBase? _selectionHandler;
    private AutomationElement? _eventItem;
    private DateTime _eventTime;
    private DateTime _lastDiscovery = DateTime.MinValue;
    private IntPtr _lastWindow;

    public CandidateReader(bool listenForSelectionEvents = true)
    {
        if (listenForSelectionEvents)
        {
            try
            {
                _selectionHandler = _automation.GetDesktop().RegisterAutomationEvent(
                    _automation.EventLibrary.SelectionItem.ElementSelectedEvent,
                    TreeScope.Subtree,
                    OnElementSelected);
            }
            catch (Exception)
            {
                _selectionHandler = null;
            }
        }
    }

    public UIA3Automation Automation => _automation;

    public IReadOnlyCollection<string> LearnedClasses => _learnedClasses;

    public bool ListeningForEvents => _selectionHandler is not null;

    public string ProcessName(uint pid)
    {
        lock (_processNames)
        {
            if (_processNames.TryGetValue(pid, out var name))
            {
                return name;
            }
            try
            {
                name = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName;
            }
            catch (Exception)
            {
                name = "";
            }
            if (_processNames.Count > 512)
            {
                _processNames.Clear();
            }
            _processNames[pid] = name;
            return name;
        }
    }

    public bool IsInputHostWindow(IntPtr hwnd) =>
        Native.ClassName(hwnd) == InputHostClass
        && string.Equals(ProcessName(Native.ProcessId(hwnd)), InputHostProcess, StringComparison.OrdinalIgnoreCase);

    public CandidateSnapshot? Read()
    {
        var windows = Native.VisibleTopLevelWindows();
        CandidateSnapshot? unverified = null;

        if (_lastWindow != IntPtr.Zero && windows.Contains(_lastWindow) && TryReadWindow(_lastWindow) is { } cached)
        {
            if (cached.SelectionIsExact)
            {
                return cached;
            }
            unverified = cached;
        }
        else
        {
            _lastWindow = IntPtr.Zero;
            foreach (var hwnd in windows)
            {
                var className = Native.ClassName(hwnd);
                var candidateHost = KnownCandidateClasses.Contains(className)
                    || _learnedClasses.Contains(className)
                    || (className == InputHostClass && IsInputHostWindow(hwnd));
                if (!candidateHost || TryReadWindow(hwnd) is not { } snapshot)
                {
                    continue;
                }
                _lastWindow = hwnd;
                if (snapshot.SelectionIsExact)
                {
                    return snapshot;
                }
                unverified = snapshot;
                break;
            }
        }

        // A selection event is verifiable highlight evidence: prefer it over any guess.
        if (ReadFromSelectionEvent() is { } fromEvent)
        {
            return fromEvent;
        }

        if (unverified is not null)
        {
            // Only an IME that has never exposed its highlight may fall back to the first
            // candidate (its default highlight). Once a source has shown real selection
            // state, an unverified reading is ambiguous and is dropped instead of guessed.
            return _sourcesWithSelectionEvidence.Contains(SourceKey(unverified)) ? null : unverified;
        }

        if (DateTime.UtcNow - _lastDiscovery < DiscoveryInterval)
        {
            return null;
        }
        _lastDiscovery = DateTime.UtcNow;
        foreach (var hwnd in windows.Where(IsCandidateLikePopup))
        {
            // Unknown windows must expose a real selection and must not be a generic
            // app/browser popup class, so autocomplete lists are never mistaken for an IME.
            if (TryReadWindow(hwnd) is { SelectionIsExact: true } snapshot && !IsGenericPopupClass(Native.ClassName(hwnd)))
            {
                _learnedClasses.Add(Native.ClassName(hwnd));
                _lastWindow = hwnd;
                return snapshot;
            }
        }
        return null;
    }

    private static string SourceKey(CandidateSnapshot snapshot) => $"{snapshot.ProcessId}|{snapshot.WindowClass}";

    public bool IsCandidateLikePopup(IntPtr hwnd)
    {
        if (Native.ProcessId(hwnd) == _ownProcessId)
        {
            return false;
        }
        var ex = Native.ExStyle(hwnd);
        var style = Native.Style(hwnd);
        if ((ex & Native.WS_EX_TOPMOST) == 0 || (style & Native.WS_POPUP) == 0)
        {
            return false;
        }
        if (!Native.GetWindowRect(hwnd, out var rect))
        {
            return false;
        }
        return rect.Width is > 20 and < 1600 && rect.Height is > 10 and < 900;
    }

    private void OnElementSelected(AutomationElement element, FlaUI.Core.Identifiers.EventId _)
    {
        try
        {
            var pid = (uint)element.Properties.ProcessId.ValueOrDefault;
            if (pid == _ownProcessId || element.Properties.ControlType.ValueOrDefault != ControlType.ListItem)
            {
                return;
            }
            var name = CleanCandidateText(element.Properties.Name.ValueOrDefault ?? "");
            if (!ContainsHan(name))
            {
                return;
            }
            var process = ProcessName(pid);
            // Only IME-hosted lists: TextInputHost, or a list inside a known/learned candidate container.
            if (!string.Equals(process, InputHostProcess, StringComparison.OrdinalIgnoreCase) && !HasCandidateAncestor(element))
            {
                return;
            }
            lock (_eventLock)
            {
                _eventItem = element;
                _eventTime = DateTime.UtcNow;
            }
        }
        catch (Exception)
        {
            // The element may vanish while the event is delivered.
        }
    }

    private bool HasCandidateAncestor(AutomationElement element)
    {
        var walker = _automation.TreeWalkerFactory.GetRawViewWalker();
        var current = element;
        for (var depth = 0; depth < 8 && current is not null; depth++)
        {
            var id = current.Properties.AutomationId.ValueOrDefault ?? "";
            var className = current.Properties.ClassName.ValueOrDefault ?? "";
            if (CandidateContainerIds.Contains(id) || KnownCandidateClasses.Contains(className))
            {
                return true;
            }
            current = walker.GetParent(current);
        }
        return false;
    }

    private CandidateSnapshot? ReadFromSelectionEvent()
    {
        AutomationElement? item;
        lock (_eventLock)
        {
            if (_eventItem is null || DateTime.UtcNow - _eventTime > EventFreshness)
            {
                _eventItem = null;
                return null;
            }
            item = _eventItem;
        }
        try
        {
            if (item.Properties.IsOffscreen.ValueOrDefault)
            {
                return null;
            }
            var walker = _automation.TreeWalkerFactory.GetRawViewWalker();
            var list = walker.GetParent(item);
            if (list is null)
            {
                return null;
            }
            var container = FindContainerAncestor(list) ?? list;
            return BuildSnapshot(container, list, (uint)item.Properties.ProcessId.ValueOrDefault, "event", null, item);
        }
        catch (Exception)
        {
            lock (_eventLock)
            {
                _eventItem = null;
            }
            return null;
        }
    }

    private AutomationElement? FindContainerAncestor(AutomationElement element)
    {
        var walker = _automation.TreeWalkerFactory.GetRawViewWalker();
        var current = element;
        for (var depth = 0; depth < 6 && current is not null; depth++)
        {
            if (CandidateContainerIds.Contains(current.Properties.AutomationId.ValueOrDefault ?? ""))
            {
                return current;
            }
            current = walker.GetParent(current);
        }
        return null;
    }

    private CandidateSnapshot? TryReadWindow(IntPtr hwnd)
    {
        var pid = Native.ProcessId(hwnd);
        if (pid == _ownProcessId || !Native.GetWindowRect(hwnd, out var windowRect))
        {
            return null;
        }
        try
        {
            var root = _automation.FromHandle(hwnd);
            var container = root.FindFirstDescendant(cf =>
                cf.ByAutomationId(CandidateContainerIds[0])
                    .Or(cf.ByAutomationId(CandidateContainerIds[1]))
                    .Or(cf.ByAutomationId(CandidateContainerIds[2])));
            var inputHost = Native.ClassName(hwnd) == InputHostClass;
            if (container is null && inputHost)
            {
                // The input host is always present; without the candidate container
                // it is showing something else (emoji panel, clipboard, nothing).
                return null;
            }
            var hostRect = new ScreenRect(windowRect.Left, windowRect.Top, windowRect.Width, windowRect.Height);
            return BuildSnapshot(
                container ?? root,
                container ?? root,
                pid,
                inputHost ? "input-host" : "window",
                container is null ? hostRect : null);
        }
        catch (Exception)
        {
            // UIA calls can fail when the window disappears mid-read: treat as no candidate.
            return null;
        }
    }

    private CandidateSnapshot? BuildSnapshot(
        AutomationElement container,
        AutomationElement searchRoot,
        uint pid,
        string source,
        ScreenRect? windowRectOverride,
        AutomationElement? selectedEvidence = null)
    {
        var items = searchRoot
            .FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
            .Where(e => !e.Properties.IsOffscreen.ValueOrDefault)
            .ToList();
        if (items.Count == 0)
        {
            return null;
        }

        var texts = new List<string>();
        var rects = new List<ScreenRect>();
        var selectedIndex = -1;
        foreach (var item in items)
        {
            var text = CleanCandidateText(item.Properties.Name.ValueOrDefault ?? "");
            if (text.Length == 0)
            {
                continue;
            }
            if (selectedIndex < 0 && (IsSelected(item) || (selectedEvidence is not null && item.Equals(selectedEvidence))))
            {
                selectedIndex = texts.Count;
            }
            var r = item.Properties.BoundingRectangle.ValueOrDefault;
            texts.Add(text);
            rects.Add(new ScreenRect(r.X, r.Y, r.Width, r.Height));
        }
        if (texts.Count == 0 || !texts.Any(ContainsHan))
        {
            return null;
        }
        var exact = selectedIndex >= 0;
        if (!exact)
        {
            // Many IMEs highlight the first candidate without exposing selection state.
            selectedIndex = 0;
        }
        if (!ContainsHan(texts[selectedIndex]) || rects[selectedIndex].IsEmpty)
        {
            return null;
        }

        ScreenRect windowRect;
        if (windowRectOverride is { } overrideRect)
        {
            windowRect = overrideRect;
        }
        else
        {
            var c = container.Properties.BoundingRectangle.ValueOrDefault;
            windowRect = c.Width > 0 && c.Height > 0 && c.Width < 2400 && c.Height < 1200
                ? new ScreenRect(c.X, c.Y, c.Width, c.Height)
                : Union(rects);
        }
        var vertical = rects.Count > 1 && Math.Abs(rects[1].Y - rects[0].Y) > Math.Abs(rects[1].X - rects[0].X);
        var className = container.Properties.ClassName.ValueOrDefault ?? "";
        if (exact)
        {
            _sourcesWithSelectionEvidence.Add($"{pid}|{className}");
        }
        return new CandidateSnapshot(
            texts[selectedIndex],
            texts,
            selectedIndex,
            rects[selectedIndex],
            windowRect,
            pid,
            className,
            vertical,
            exact,
            source);
    }

    private static ScreenRect Union(List<ScreenRect> rects)
    {
        var left = rects.Min(r => r.X);
        var top = rects.Min(r => r.Y);
        var right = rects.Max(r => r.Right);
        var bottom = rects.Max(r => r.Bottom);
        return new ScreenRect(left, top, right - left, bottom - top);
    }

    private static readonly string[] GenericPopupPrefixes =
    [
        "Chrome_", "Mozilla", "HwndWrapper", "WindowsForms", "#32768", "tooltips_class", "ApplicationFrame",
    ];

    public static bool IsGenericPopupClass(string className) =>
        className.Length == 0 || GenericPopupPrefixes.Any(p => className.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    private static bool IsSelected(AutomationElement item)
    {
        var selection = item.Patterns.SelectionItem.PatternOrDefault;
        return selection is not null && selection.IsSelected.ValueOrDefault;
    }

    [GeneratedRegex(@"^\s*\d{1,2}[\.\s:：、]*")]
    private static partial Regex LeadingIndex();

    /// <summary>Strips the numeric shortcut prefix ("1. 你好", "1你好") and whitespace.</summary>
    public static string CleanCandidateText(string name)
    {
        var text = LeadingIndex().Replace(name, "").Trim();
        return text.Length > 64 ? "" : text;
    }

    public static bool ContainsHan(string text) =>
        text.EnumerateRunes().Any(r => r.Value is (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF));

    public void Dispose()
    {
        try
        {
            _selectionHandler?.Dispose();
        }
        catch (Exception)
        {
        }
        _automation.Dispose();
    }
}
