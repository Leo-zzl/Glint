using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Glint.Core;
using Glint.Platform;

namespace Glint.App;

/// <summary>
/// Single, click-through, non-activating, top-most HUD (counterpart of the macOS NSPanel HUD).
/// It never takes focus and never changes the IME selection.
/// </summary>
public sealed class HudWindow : Window
{
    private static readonly Brush Background_ = new SolidColorBrush(Color.FromArgb(0xEE, 0x1F, 0x22, 0x28));
    private static readonly Brush Primary = Brushes.White;
    private static readonly Brush Secondary = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));
    private static readonly Brush IndexBrush = new SolidColorBrush(Color.FromRgb(0x6C, 0xA8, 0xFF));

    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal };
    private readonly Border _border;
    private IntPtr _hwnd;

    public HudWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Glint HUD";
        _border = new Border
        {
            Background = Background_,
            CornerRadius = new CornerRadius(8),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 4, 10, 4),
            Child = _row,
        };
        Content = _border;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        var ex = Native.ExStyle(_hwnd)
            | Native.WS_EX_NOACTIVATE
            | Native.WS_EX_TOOLWINDOW
            | Native.WS_EX_TRANSPARENT
            | Native.WS_EX_TOPMOST;
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));
    }

    public void EnsureCreated()
    {
        if (_hwnd == IntPtr.Zero)
        {
            new WindowInteropHelper(this).EnsureHandle();
        }
    }

    /// <summary>Renders numbered options: "1 hello n.   2 hi".</summary>
    public void SetContent(TranslationResult result, AppSettings settings)
    {
        _row.Children.Clear();
        var options = result.Options.Take(settings.Target.SupportsMultipleMeanings() ? settings.MaxOptions : 1).ToList();
        for (var i = 0; i < options.Count; i++)
        {
            var option = options[i];
            var block = new TextBlock
            {
                FontSize = settings.FontSize,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"),
                Margin = new Thickness(i == 0 ? 0 : 14, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (options.Count > 1)
            {
                block.Inlines.Add(new System.Windows.Documents.Run($"{i + 1} ") { Foreground = IndexBrush, FontWeight = FontWeights.SemiBold });
            }
            block.Inlines.Add(new System.Windows.Documents.Run(option.Text) { Foreground = Primary });
            if (settings.ShowPartsOfSpeech && settings.Target.SupportsPartsOfSpeech() && option.PartsOfSpeech.Count > 0)
            {
                var pos = string.Join(" ", option.PartsOfSpeech.Select(p => p.Abbreviation()));
                block.Inlines.Add(new System.Windows.Documents.Run($" {pos}") { Foreground = Secondary, FontSize = settings.FontSize * 0.8 });
            }
            _row.Children.Add(block);
        }
        _row.Opacity = 1;
    }

    /// <summary>Dims the current text while a newer candidate is being translated.</summary>
    public void MarkStale() => _row.Opacity = 0.45;

    /// <summary>Positions the HUD next to the candidate window (physical pixels) and shows it without activation.</summary>
    public void ShowAt(CandidateSnapshot snapshot, ScreenRect? caret, AppSettings settings)
    {
        EnsureCreated();
        var anchor = new Native.RECT
        {
            Left = (int)snapshot.WindowRect.X,
            Top = (int)snapshot.WindowRect.Y,
            Right = (int)snapshot.WindowRect.Right,
            Bottom = (int)snapshot.WindowRect.Bottom,
        };
        var scale = Native.ScaleFor(anchor);
        _border.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var desired = _border.DesiredSize;
        var width = desired.Width * scale;
        var height = desired.Height * scale;
        var work = Native.WorkAreaFor(anchor) is { } w
            ? new ScreenRect(w.Left, w.Top, w.Width, w.Height)
            : new ScreenRect(0, 0, 1920, 1080);
        var placement = HudPlacement.Resolve(
            snapshot.WindowRect,
            snapshot.ItemRect,
            snapshot.IsVertical,
            width,
            height,
            work,
            caret,
            settings.Position,
            4 * scale);
        if (!IsVisible)
        {
            Show();
        }
        Native.SetWindowPos(
            _hwnd,
            Native.HWND_TOPMOST,
            (int)Math.Round(placement.X),
            (int)Math.Round(placement.Y),
            0,
            0,
            Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW | Native.SWP_NOOWNERZORDER);
    }

    public void HideHud()
    {
        if (IsVisible)
        {
            Hide();
        }
    }
}
