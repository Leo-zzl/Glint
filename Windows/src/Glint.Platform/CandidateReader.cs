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

    private readonly UIA3Automation _automation = new();
    private readonly uint _ownProcessId = (uint)Environment.ProcessId;
    private readonly HashSet<string> _learnedClasses = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, string> _processNames = new();
    private readonly HashSet<string> _sourcesWithSelectionEvidence = new();
    private readonly object _eventLock = new();
    private AutomationEventHandlerBase? _selectionHandler;
    private AutomationElement? _eventItem;
    private AutomationElement? _sessionMenu;
    private string _eventName = "";
    private System.Drawing.Rectangle _eventRect;
    private long _eventTime;
    private AutomationEventHandlerBase? _menuHandler;
    private readonly CandidateSelectionResolver _selection = new();
    private DateTime _lastDiscovery = DateTime.MinValue;
    private IntPtr _lastWindow;

    public CandidateReader(bool listenForSelectionEvents = true)
    {
        if (listenForSelectionEvents)
        {
            try
            {
                var desktop = _automation.GetDesktop();
                _selectionHandler = desktop.RegisterAutomationEvent(
                    _automation.EventLibrary.SelectionItem.ElementSelectedEvent,
                    TreeScope.Subtree,
                    OnElementSelected);
                _menuHandler = desktop.RegisterAutomationEvent(
                    _automation.EventLibrary.Element.MenuOpenedEvent,
                    TreeScope.Subtree,
                    OnMenuOpened);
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
        if (ReadImeSession() is { } fromEvent)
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
        // Generic app/browser popup classes are rejected before any UIA read, so their
        // list contents (autocomplete etc.) are never inspected.
        foreach (var hwnd in windows.Where(h => IsCandidateLikePopup(h) && !IsGenericPopupClass(Native.ClassName(h))))
        {
            // Unknown windows must expose a real selection to be accepted as an IME.
            if (TryReadWindow(hwnd) is { SelectionIsExact: true } snapshot)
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

    private void OnMenuOpened(AutomationElement element, FlaUI.Core.Identifiers.EventId _)
    {
        try
        {
            if (!CandidateContainerIds.Contains(element.Properties.AutomationId.ValueOrDefault ?? "")
                || (uint)element.Properties.ProcessId.ValueOrDefault == _ownProcessId)
            {
                return;
            }
            lock (_eventLock)
            {
                _sessionMenu = element;
                _eventItem = null;
                _selection.Reset();
            }
        }
        catch (Exception)
        {
        }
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
            if (!ContainsHan(CleanCandidateText(element.Properties.Name.ValueOrDefault ?? "")))
            {
                return;
            }
            // Only IME candidate lists: the item must sit under a known candidate container.
            if (FindContainerAncestor(element) is not { } container)
            {
                return;
            }
            lock (_eventLock)
            {
                if (_sessionMenu is null || !SafeEquals(_sessionMenu, container))
                {
                    _sessionMenu = container;
                    _selection.Reset();
                }
                _eventItem = element;
                _eventName = element.Properties.Name.ValueOrDefault ?? "";
                _eventRect = element.Properties.BoundingRectangle.ValueOrDefault;
                _eventTime = Environment.TickCount64;
            }
        }
        catch (Exception)
        {
            // The element may vanish while the event is delivered.
        }
    }

    private static bool SafeEquals(AutomationElement a, AutomationElement b)
    {
        try
        {
            return a.Equals(b);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private AutomationElement? FindContainerAncestor(AutomationElement element)
    {
        var walker = _automation.TreeWalkerFactory.GetRawViewWalker();
        AutomationElement? found = null;
        var current = element;
        for (var depth = 0; depth < 8 && current is not null; depth++)
        {
            var id = current.Properties.AutomationId.ValueOrDefault ?? "";
            if (id == CandidateContainerIds[0] || id == CandidateContainerIds[1])
            {
                return current;
            }
            if (id == CandidateContainerIds[2] || KnownCandidateClasses.Contains(current.Properties.ClassName.ValueOrDefault ?? ""))
            {
                found ??= current;
            }
            current = walker.GetParent(current);
        }
        return found;
    }

    /// <summary>
    /// Reads the IME candidate session discovered through MenuOpened / ElementSelected
    /// events (Windows 11 Microsoft IME, whose candidate UI is not reachable from any
    /// top-level window). The highlighted item comes from live selection state when the
    /// IME exposes it, otherwise from <see cref="CandidateSelectionResolver"/>.
    /// </summary>
    private CandidateSnapshot? ReadImeSession()
    {
        AutomationElement? menu;
        AutomationElement? eventItem;
        string eventName;
        System.Drawing.Rectangle eventRect;
        long eventTime;
        lock (_eventLock)
        {
            menu = _sessionMenu;
            eventItem = _eventItem;
            eventName = _eventName;
            eventRect = _eventRect;
            eventTime = _eventTime;
        }
        if (menu is null)
        {
            return null;
        }
        try
        {
            var menuRect = menu.Properties.BoundingRectangle.ValueOrDefault;
            if (menu.Properties.IsOffscreen.ValueOrDefault || menuRect.Width <= 0 || menuRect.Height <= 0)
            {
                EndImeSession(menu);
                return null;
            }
            var list = menu.Properties.AutomationId.ValueOrDefault == CandidateContainerIds[2]
                ? menu
                : menu.FindFirstDescendant(cf => cf.ByAutomationId(CandidateContainerIds[2])) ?? menu;
            var items = list
                .FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
                .Where(e => !e.Properties.IsOffscreen.ValueOrDefault)
                .ToList();

            var texts = new List<string>();
            var rects = new List<ScreenRect>();
            int? live = null;
            int? evt = null;
            foreach (var item in items)
            {
                var name = item.Properties.Name.ValueOrDefault ?? "";
                var text = CleanCandidateText(name);
                if (text.Length == 0)
                {
                    continue;
                }
                var r = item.Properties.BoundingRectangle.ValueOrDefault;
                if (live is null && HasLiveSelection(item))
                {
                    live = texts.Count;
                }
                if (evt is null && eventItem is not null
                    && (SafeEquals(item, eventItem) || (name == eventName && r == eventRect)))
                {
                    evt = texts.Count;
                }
                texts.Add(text);
                rects.Add(new ScreenRect(r.X, r.Y, r.Width, r.Height));
            }
            live ??= ListSelectionIndex(list, items);
            if (texts.Count == 0 || !texts.Any(ContainsHan))
            {
                EndImeSession(menu);
                return null;
            }
            int index;
            lock (_eventLock)
            {
                index = _selection.Resolve(texts, live, evt, eventTime, Environment.TickCount64);
            }
            if (index < 0 || !ContainsHan(texts[index]) || rects[index].IsEmpty)
            {
                return null;
            }
            var vertical = rects.Count > 1 && Math.Abs(rects[1].Y - rects[0].Y) > Math.Abs(rects[1].X - rects[0].X);
            return new CandidateSnapshot(
                texts[index],
                texts,
                index,
                rects[index],
                new ScreenRect(menuRect.X, menuRect.Y, menuRect.Width, menuRect.Height),
                (uint)menu.Properties.ProcessId.ValueOrDefault,
                menu.Properties.ClassName.ValueOrDefault ?? "",
                vertical,
                SelectionIsExact: true,
                Source: live is not null ? "ime-live" : "ime-session");
        }
        catch (Exception)
        {
            // The candidate UI is torn down when composition ends.
            EndImeSession(menu);
            return null;
        }
    }

    /// <summary>Per-item highlight signals of the current IME session, for diagnostics (no text).</summary>
    public IReadOnlyList<string> DescribeImeSession()
    {
        AutomationElement? menu;
        lock (_eventLock)
        {
            menu = _sessionMenu;
        }
        if (menu is null)
        {
            return ["ime session: none"];
        }
        var lines = new List<string>();
        try
        {
            var list = menu.FindFirstDescendant(cf => cf.ByAutomationId(CandidateContainerIds[2])) ?? menu;
            var hasSelectionPattern = list.Patterns.Selection.IsSupported;
            lines.Add($"ime session: menu id={menu.Properties.AutomationId.ValueOrDefault} list selectionPattern={hasSelectionPattern}");
            var index = 0;
            foreach (var item in list.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem)))
            {
                string Probe(Func<object?> f)
                {
                    try { return f()?.ToString() ?? "null"; } catch (Exception e) { return e.GetType().Name; }
                }
                lines.Add(
                    $"  item {index++}: han={ContainsHan(item.Properties.Name.ValueOrDefault ?? "")} " +
                    $"selItemPattern={Probe(() => item.Patterns.SelectionItem.IsSupported)} " +
                    $"isSelected={Probe(() => item.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault)} " +
                    $"focus={Probe(() => item.Properties.HasKeyboardFocus.ValueOrDefault)} " +
                    $"offscreen={Probe(() => item.Properties.IsOffscreen.ValueOrDefault)} " +
                    $"status='{Probe(() => item.Properties.ItemStatus.ValueOrDefault)}' " +
                    $"rect={Probe(() => item.Properties.BoundingRectangle.ValueOrDefault)}");
            }
        }
        catch (Exception error)
        {
            lines.Add($"ime session read failed: {error.GetType().Name}");
        }
        return lines;
    }

    private void EndImeSession(AutomationElement menu)
    {
        lock (_eventLock)
        {
            if (ReferenceEquals(_sessionMenu, menu))
            {
                _sessionMenu = null;
                _eventItem = null;
                _selection.Reset();
            }
        }
    }

    /// <summary>Live highlight signals an IME may expose: SelectionItem.IsSelected or keyboard focus.</summary>
    public static bool HasLiveSelection(AutomationElement item)
    {
        try
        {
            if (item.Patterns.SelectionItem.TryGetPattern(out var selection) && selection.IsSelected.ValueOrDefault)
            {
                return true;
            }
        }
        catch (Exception)
        {
        }
        try
        {
            return item.Properties.HasKeyboardFocus.ValueOrDefault;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static int? ListSelectionIndex(AutomationElement list, List<AutomationElement> items)
    {
        try
        {
            if (!list.Patterns.Selection.TryGetPattern(out var selection))
            {
                return null;
            }
            var selected = selection.Selection.ValueOrDefault;
            if (selected is not { Length: > 0 })
            {
                return null;
            }
            var named = items.Where(i => CleanCandidateText(i.Properties.Name.ValueOrDefault ?? "").Length > 0).ToList();
            var index = named.FindIndex(i => SafeEquals(i, selected[0]));
            return index >= 0 ? index : null;
        }
        catch (Exception)
        {
            return null;
        }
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
            if (selectedIndex < 0 && (HasLiveSelection(item) || (selectedEvidence is not null && item.Equals(selectedEvidence))))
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
            _menuHandler?.Dispose();
        }
        catch (Exception)
        {
        }
        _automation.Dispose();
    }
}
