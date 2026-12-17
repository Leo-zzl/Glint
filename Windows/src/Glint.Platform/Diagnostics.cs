using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.EventHandlers;
using FlaUI.Core.Identifiers;
using FlaUI.UIA3;

namespace Glint.Platform;

/// <summary>
/// Produces a text report describing the IME candidate UI so readers can be calibrated
/// for IMEs that cannot be verified ahead of time (the Windows analogue of AXCandidateLab).
/// Start a recording, let the user type pinyin, then call <see cref="Recording.Finish"/>.
/// </summary>
public static class Diagnostics
{
    public sealed class Recording : IDisposable
    {
        private readonly CandidateReader _reader;
        private readonly UIA3Automation _automation = new();
        private readonly List<AutomationEventHandlerBase> _handlers = [];
        private readonly StringBuilder _events = new();
        private readonly StringBuilder _samples = new();
        private readonly object _lock = new();
        private readonly DateTime _start = DateTime.UtcNow;
        private int _eventCount;

        internal Recording(CandidateReader reader)
        {
            _reader = reader;
            var desktop = _automation.GetDesktop();
            var library = _automation.EventLibrary;
            foreach (var id in new[]
            {
                library.SelectionItem.ElementSelectedEvent,
                library.SelectionItem.ElementAddedToSelectionEvent,
                library.Element.MenuOpenedEvent,
                library.Element.MenuClosedEvent,
                library.Element.ToolTipOpenedEvent,
            })
            {
                try
                {
                    _handlers.Add(desktop.RegisterAutomationEvent(id, TreeScope.Subtree, OnEvent));
                }
                catch (Exception error)
                {
                    Append(_events, $"register {id.Name} failed: {error.GetType().Name}");
                }
            }
        }

        /// <summary>Takes an intermediate snapshot while the user is typing.</summary>
        public void Sample()
        {
            var snapshot = _reader.Read();
            Append(_samples, snapshot is null
                ? $"+{Elapsed()} snapshot: NONE"
                : $"+{Elapsed()} snapshot: {Redact(snapshot.Text)} via {snapshot.Source} index={snapshot.SelectedIndex} exact={snapshot.SelectionIsExact} of {snapshot.VisibleTexts.Count} items class={snapshot.WindowClass} item={snapshot.ItemRect} window={snapshot.WindowRect}");
            if (snapshot is not null)
            {
                foreach (var line in _reader.DescribeImeSession())
                {
                    Append(_samples, "    " + line);
                }
            }
        }

        public string Finish()
        {
            Sample();
            var report = new StringBuilder();
            report.AppendLine($"Glint for Windows diagnostics v3  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            report.AppendLine($"OS: {Environment.OSVersion}  Arch: {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}  App: {typeof(Diagnostics).Assembly.GetName().Version}");
            report.AppendLine($"Foreground PID: {InputContext.ForegroundProcessId()}  Caret: {InputContext.CaretRect()?.ToString() ?? "none"}");
            report.AppendLine($"Reader listens for selection events: {_reader.ListeningForEvents}  Learned classes: {string.Join(", ", _reader.LearnedClasses)}");
            report.AppendLine();
            report.AppendLine("== Samples ==");
            lock (_lock)
            {
                report.Append(_samples);
                report.AppendLine();
                report.AppendLine($"== UIA events ({_eventCount}) ==");
                report.Append(_events);
            }
            report.AppendLine();
            report.AppendLine("== Windows ==");
            AppendWindows(report);
            return report.ToString();
        }

        private void OnEvent(AutomationElement element, EventId id)
        {
            var count = Interlocked.Increment(ref _eventCount);
            if (count > 120)
            {
                return;
            }
            var line = new StringBuilder($"+{Elapsed()} {id.Name}: {Describe(element)}");
            try
            {
                var pid = (uint)element.Properties.ProcessId.ValueOrDefault;
                line.Append($" pid={pid} ({_reader.ProcessName(pid)})");
                var walker = _automation.TreeWalkerFactory.GetRawViewWalker();
                var parent = walker.GetParent(element);
                for (var depth = 1; depth <= 8 && parent is not null; depth++)
                {
                    line.Append($"\n        ^{depth} {Describe(parent)}");
                    parent = walker.GetParent(parent);
                }
            }
            catch (Exception error)
            {
                line.Append($" (ancestry failed: {error.GetType().Name})");
            }
            Append(_events, line.ToString());
        }

        private void AppendWindows(StringBuilder report)
        {
            foreach (var hwnd in Native.VisibleTopLevelWindows())
            {
                var className = Native.ClassName(hwnd);
                Native.GetWindowRect(hwnd, out var rect);
                var pid = Native.ProcessId(hwnd);
                var processName = _reader.ProcessName(pid);
                var known = CandidateReader.KnownCandidateClasses.Contains(className);
                var inputHost = _reader.IsInputHostWindow(hwnd);
                var popup = _reader.IsCandidateLikePopup(hwnd);
                var imeLike = className.Contains("IME", StringComparison.OrdinalIgnoreCase)
                    || className.Contains("Cand", StringComparison.OrdinalIgnoreCase)
                    || processName.Equals("ctfmon", StringComparison.OrdinalIgnoreCase);
                report.AppendLine(
                    $"HWND 0x{hwnd.ToInt64():X} class='{className}' pid={pid} ({processName}) rect=({rect.Left},{rect.Top},{rect.Width}x{rect.Height}) " +
                    $"style=0x{Native.Style(hwnd):X} ex=0x{Native.ExStyle(hwnd):X} known={known} inputHost={inputHost} popup={popup}");
                if (!known && !inputHost && !popup && !imeLike)
                {
                    continue;
                }
                try
                {
                    // Raw view, deep: XAML content of the input host is several levels down.
                    var element = _automation.FromHandle(hwnd);
                    Dump(element, report, 1, inputHost ? 16 : 7, _automation.TreeWalkerFactory.GetRawViewWalker());
                }
                catch (Exception error)
                {
                    report.AppendLine($"    UIA error: {error.GetType().Name}: {error.Message}");
                }
            }
        }

        private string Elapsed() => $"{(DateTime.UtcNow - _start).TotalSeconds:F1}s";

        private void Append(StringBuilder target, string line)
        {
            lock (_lock)
            {
                target.AppendLine(line);
            }
        }

        public void Dispose()
        {
            foreach (var handler in _handlers)
            {
                try
                {
                    handler.Dispose();
                }
                catch (Exception)
                {
                }
            }
            _automation.Dispose();
        }
    }

    public static Recording Start(CandidateReader reader) => new(reader);

    private static string Safe(Func<string?> f)
    {
        try
        {
            return f() ?? "";
        }
        catch
        {
            return "?";
        }
    }

    private static string Describe(AutomationElement element) =>
        $"{Safe(() => element.Properties.ControlType.ValueOrDefault.ToString())} " +
        $"name={Redact(Safe(() => element.Properties.Name.ValueOrDefault))} " +
        $"id='{Safe(() => element.Properties.AutomationId.ValueOrDefault)}' " +
        $"class='{Safe(() => element.Properties.ClassName.ValueOrDefault)}' " +
        $"selected={Safe(() => element.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault.ToString())} " +
        $"offscreen={Safe(() => element.Properties.IsOffscreen.ValueOrDefault.ToString())} " +
        $"rect={Safe(() => element.Properties.BoundingRectangle.ValueOrDefault.ToString())}";

    /// <summary>
    /// Describes a UIA name by shape only (length, scripts, numeric prefix), never its text:
    /// diagnostics must not become an on-disk record of what the user typed.
    /// </summary>
    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "<empty>";
        }
        if (text == "?")
        {
            return "<unreadable>";
        }
        var han = CandidateReader.ContainsHan(text);
        var latin = text.Any(c => c < 128 && char.IsLetter(c));
        var digitPrefix = char.IsDigit(text.TrimStart().FirstOrDefault());
        var lines = text.Count(c => c == '\n') + 1;
        return $"<len={text.Length} han={han} latin={latin} digitPrefix={digitPrefix} lines={lines}>";
    }

    private static void Dump(AutomationElement element, StringBuilder report, int depth, int maxDepth, FlaUI.Core.ITreeWalker walker)
    {
        report.AppendLine($"{new string(' ', depth * 4)}- {Describe(element)}");
        if (depth >= maxDepth)
        {
            return;
        }
        AutomationElement? child;
        try
        {
            child = walker.GetFirstChild(element);
        }
        catch
        {
            return;
        }
        var count = 0;
        while (child is not null && count++ < 60)
        {
            Dump(child, report, depth + 1, maxDepth, walker);
            try
            {
                child = walker.GetNextSibling(child);
            }
            catch
            {
                break;
            }
        }
    }
}
