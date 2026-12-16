using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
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
    bool SelectionIsExact);

/// <summary>
/// Reads the highlighted candidate of the active IME through UI Automation.
/// This is the Windows counterpart of AXCandidateReader + CandidateReaderRouter:
/// it only touches the IME candidate window, never the text field contents.
/// </summary>
public sealed partial class CandidateReader : IDisposable
{
    /// <summary>Candidate window classes known to expose their items through UIA.</summary>
    public static readonly HashSet<string> KnownCandidateClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        // Microsoft Pinyin / Microsoft IME (Windows 10 2004+ and Windows 11)
        "Microsoft.IME.UIManager.CandidateWindow.Host",
        "Microsoft.IME.CandidateWindow.View",
        "IME_CandWnd",
        // Rime / Weasel (小狼毫)
        "WeaselPanel",
    };

    /// <summary>AutomationId the modern Microsoft IME uses for its candidate list (also used by NVDA).</summary>
    public const string MicrosoftCandidatePanelId = "TEMPLATE_PART_CandidatePanel";

    private static readonly TimeSpan DiscoveryInterval = TimeSpan.FromMilliseconds(600);

    private readonly UIA3Automation _automation = new();
    private readonly uint _ownProcessId = (uint)Environment.ProcessId;
    private readonly HashSet<string> _learnedClasses = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastDiscovery = DateTime.MinValue;
    private IntPtr _lastWindow;

    public UIA3Automation Automation => _automation;

    public IReadOnlyCollection<string> LearnedClasses => _learnedClasses;

    public CandidateSnapshot? Read()
    {
        var windows = Native.VisibleTopLevelWindows();

        // Fast path: the window that produced the previous snapshot.
        if (_lastWindow != IntPtr.Zero && windows.Contains(_lastWindow) && TryRead(_lastWindow) is { } cached)
        {
            return cached;
        }
        _lastWindow = IntPtr.Zero;

        foreach (var hwnd in windows)
        {
            var className = Native.ClassName(hwnd);
            if (!KnownCandidateClasses.Contains(className) && !_learnedClasses.Contains(className))
            {
                continue;
            }
            if (TryRead(hwnd) is { } snapshot)
            {
                _lastWindow = hwnd;
                return snapshot;
            }
        }

        // Adaptive discovery for unknown IMEs: probe small topmost popups, throttled.
        if (DateTime.UtcNow - _lastDiscovery < DiscoveryInterval)
        {
            return null;
        }
        _lastDiscovery = DateTime.UtcNow;
        foreach (var hwnd in windows.Where(IsCandidateLikePopup))
        {
            // Unknown windows must expose a real selection and must not be a generic
            // app/browser popup class, so autocomplete lists are never mistaken for an IME.
            if (TryRead(hwnd) is { SelectionIsExact: true } snapshot && !IsGenericPopupClass(snapshot.WindowClass))
            {
                _learnedClasses.Add(snapshot.WindowClass);
                _lastWindow = hwnd;
                return snapshot;
            }
        }
        return null;
    }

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
        return rect.Width is > 20 and < 2400 && rect.Height is > 10 and < 1200;
    }

    private CandidateSnapshot? TryRead(IntPtr hwnd)
    {
        var pid = Native.ProcessId(hwnd);
        if (pid == _ownProcessId || !Native.GetWindowRect(hwnd, out var windowRect))
        {
            return null;
        }
        try
        {
            var root = _automation.FromHandle(hwnd);
            var container = root.FindFirstDescendant(cf => cf.ByAutomationId(MicrosoftCandidatePanelId)) ?? root;
            var items = container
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
                if (selectedIndex < 0 && IsSelected(item))
                {
                    selectedIndex = texts.Count;
                }
                var r = item.Properties.BoundingRectangle.ValueOrDefault;
                texts.Add(text);
                rects.Add(new ScreenRect(r.X, r.Y, r.Width, r.Height));
            }
            // A real candidate list contains Chinese text; this rejects toolbars and menus.
            if (texts.Count == 0 || !texts.Any(ContainsHan))
            {
                return null;
            }
            // Many IMEs highlight the first candidate without exposing selection state.
            var exact = selectedIndex >= 0;
            if (!exact)
            {
                selectedIndex = 0;
            }
            if (!ContainsHan(texts[selectedIndex]))
            {
                return null;
            }
            var vertical = rects.Count > 1 && Math.Abs(rects[1].Y - rects[0].Y) > Math.Abs(rects[1].X - rects[0].X);
            return new CandidateSnapshot(
                texts[selectedIndex],
                texts,
                selectedIndex,
                rects[selectedIndex],
                new ScreenRect(windowRect.Left, windowRect.Top, windowRect.Width, windowRect.Height),
                pid,
                Native.ClassName(hwnd),
                vertical,
                exact);
        }
        catch (Exception)
        {
            // UIA calls can fail when the window disappears mid-read: treat as no candidate.
            return null;
        }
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

    public void Dispose() => _automation.Dispose();
}
