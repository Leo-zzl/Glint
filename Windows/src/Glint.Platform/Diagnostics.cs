using System.Text;
using FlaUI.Core.AutomationElements;

namespace Glint.Platform;

/// <summary>
/// Produces a text report describing visible popup windows and their UI Automation
/// trees while the IME candidate window is open. Used to calibrate candidate readers
/// for IMEs that cannot be verified ahead of time (the Windows analogue of AXCandidateLab).
/// </summary>
public static class Diagnostics
{
    public static string Capture(CandidateReader reader, int maxDepth = 7)
    {
        var report = new StringBuilder();
        report.AppendLine($"Glint for Windows diagnostics  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        report.AppendLine($"OS: {Environment.OSVersion}  64-bit: {Environment.Is64BitOperatingSystem}  Arch: {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}");
        report.AppendLine($"Foreground PID: {InputContext.ForegroundProcessId()}  Caret: {InputContext.CaretRect()?.ToString() ?? "none"}");
        report.AppendLine($"Learned candidate classes: {string.Join(", ", reader.LearnedClasses)}");

        var snapshot = reader.Read();
        report.AppendLine(snapshot is null
            ? "Candidate snapshot: NONE"
            : $"Candidate snapshot: '{snapshot.Text}' index={snapshot.SelectedIndex} of [{string.Join(" | ", snapshot.VisibleTexts)}] class={snapshot.WindowClass} item={snapshot.ItemRect} window={snapshot.WindowRect} vertical={snapshot.IsVertical}");
        report.AppendLine();

        foreach (var hwnd in Native.VisibleTopLevelWindows())
        {
            var className = Native.ClassName(hwnd);
            Native.GetWindowRect(hwnd, out var rect);
            var ex = Native.ExStyle(hwnd);
            var style = Native.Style(hwnd);
            var pid = Native.ProcessId(hwnd);
            var known = CandidateReader.KnownCandidateClasses.Contains(className);
            var candidateLike = reader.IsCandidateLikePopup(hwnd);
            var processName = ProcessName(pid);
            report.AppendLine(
                $"HWND 0x{hwnd.ToInt64():X} class='{className}' pid={pid} ({processName}) rect=({rect.Left},{rect.Top},{rect.Width}x{rect.Height}) " +
                $"style=0x{style:X} ex=0x{ex:X} known={known} popup={candidateLike}");
            var imeLike = className.Contains("IME", StringComparison.OrdinalIgnoreCase)
                || className.Contains("Cand", StringComparison.OrdinalIgnoreCase)
                || processName.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase)
                || processName.Equals("ctfmon", StringComparison.OrdinalIgnoreCase);
            if (!known && !candidateLike && !imeLike)
            {
                continue;
            }
            try
            {
                var element = reader.Automation.FromHandle(hwnd);
                Dump(element, report, 1, maxDepth);
            }
            catch (Exception error)
            {
                report.AppendLine($"    UIA error: {error.GetType().Name}: {error.Message}");
            }
        }
        return report.ToString();
    }

    private static void Dump(AutomationElement element, StringBuilder report, int depth, int maxDepth)
    {
        var indent = new string(' ', depth * 4);
        string Safe(Func<string?> f)
        {
            try { return f() ?? ""; } catch { return "?"; }
        }
        var selected = Safe(() => element.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault.ToString());
        report.AppendLine(
            $"{indent}- {Safe(() => element.Properties.ControlType.ValueOrDefault.ToString())} " +
            $"name='{Safe(() => element.Properties.Name.ValueOrDefault)}' " +
            $"id='{Safe(() => element.Properties.AutomationId.ValueOrDefault)}' " +
            $"class='{Safe(() => element.Properties.ClassName.ValueOrDefault)}' " +
            $"selected={selected} rect={Safe(() => element.Properties.BoundingRectangle.ValueOrDefault.ToString())}");
        if (depth >= maxDepth)
        {
            return;
        }
        AutomationElement[] children;
        try
        {
            children = element.FindAllChildren();
        }
        catch
        {
            return;
        }
        foreach (var child in children.Take(40))
        {
            Dump(child, report, depth + 1, maxDepth);
        }
    }

    private static string ProcessName(uint pid)
    {
        try
        {
            return System.Diagnostics.Process.GetProcessById((int)pid).ProcessName;
        }
        catch
        {
            return "?";
        }
    }
}
