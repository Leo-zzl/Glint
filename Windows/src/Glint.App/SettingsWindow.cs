using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Glint.Core;

namespace Glint.App;

/// <summary>Main window: status, language, display, general options and diagnostics.</summary>
public sealed class SettingsWindow : Window
{
    private readonly GlintApplication _app;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _languageNote = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, FontSize = 12 };
    private readonly CheckBox _enabled = new() { Content = "启用 Glint" };
    private bool _loading;

    public SettingsWindow(GlintApplication app)
    {
        _app = app;
        Title = "Glint";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        FontSize = 14;
        Content = Build();
        Closing += (_, e) =>
        {
            // Closing only hides the window; monitoring continues in the tray.
            e.Cancel = true;
            Hide();
        };
        Refresh();
    }

    private UIElement Build()
    {
        var s = _app.Settings;
        _loading = true;
        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(new TextBlock { Text = "Glint", FontSize = 24, FontWeight = FontWeights.SemiBold });
        root.Children.Add(new TextBlock
        {
            Text = "输入中文拼音时，在候选栏旁显示译文。只读取输入法候选，不读取正文，不保存输入历史。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.DimGray,
            Margin = new Thickness(0, 4, 0, 12),
        });
        root.Children.Add(_status);

        _enabled.IsChecked = s.Enabled;
        _enabled.Click += (_, _) => Update(x => x.Enabled = _enabled.IsChecked == true);
        root.Children.Add(Section("通用", _enabled, LaunchAtLoginBox()));

        var language = new ComboBox { Width = 200 };
        foreach (var target in Enum.GetValues<TranslationTarget>())
        {
            language.Items.Add(new ComboBoxItem { Content = target.ChineseDisplayName(), Tag = target.Code() });
        }
        language.SelectedIndex = (int)s.Target;
        language.SelectionChanged += (_, _) =>
            Update(x => x.TargetLanguage = (string)((ComboBoxItem)language.SelectedItem).Tag);

        var mode = new ComboBox { Width = 200 };
        mode.Items.Add(new ComboBoxItem { Content = "词典优先", Tag = TranslationMode.DictionaryFirst });
        mode.Items.Add(new ComboBoxItem { Content = "智能融合", Tag = TranslationMode.SmartFusion });
        mode.Items.Add(new ComboBoxItem { Content = "模型优先", Tag = TranslationMode.ModelFirst });
        mode.SelectedIndex = s.Mode switch
        {
            TranslationMode.DictionaryFirst => 0,
            TranslationMode.SmartFusion => 1,
            _ => 2,
        };
        mode.SelectionChanged += (_, _) => Update(x => x.Mode = (TranslationMode)((ComboBoxItem)mode.SelectedItem).Tag);
        root.Children.Add(Section("语言与翻译", Row("目标语言", language), Row("翻译方式", mode), _languageNote));

        var maxOptions = new ComboBox { Width = 80 };
        for (var i = 1; i <= 9; i++) maxOptions.Items.Add(i);
        maxOptions.SelectedItem = s.MaxOptions;
        maxOptions.SelectionChanged += (_, _) => Update(x => x.MaxOptions = (int)maxOptions.SelectedItem);

        var pos = new CheckBox { Content = "显示词性（仅英语）", IsChecked = s.ShowPartsOfSpeech };
        pos.Click += (_, _) => Update(x => x.ShowPartsOfSpeech = pos.IsChecked == true);

        var position = new ComboBox { Width = 160 };
        position.Items.Add(new ComboBoxItem { Content = "自动", Tag = HudPositionPreference.Auto });
        position.Items.Add(new ComboBoxItem { Content = "候选栏上方", Tag = HudPositionPreference.Above });
        position.SelectedIndex = s.Position == HudPositionPreference.Auto ? 0 : 1;
        position.SelectionChanged += (_, _) =>
            Update(x => x.Position = (HudPositionPreference)((ComboBoxItem)position.SelectedItem).Tag);

        var fontSize = new Slider { Minimum = 11, Maximum = 24, Value = s.FontSize, Width = 200, TickFrequency = 1, IsSnapToTickEnabled = true };
        fontSize.ValueChanged += (_, _) => Update(x => x.FontSize = fontSize.Value);

        var dwell = new Slider { Minimum = 0, Maximum = 600, Value = s.DwellMilliseconds, Width = 200, TickFrequency = 50, IsSnapToTickEnabled = true };
        dwell.ValueChanged += (_, _) => Update(x => x.DwellMilliseconds = (int)dwell.Value);

        root.Children.Add(Section(
            "显示与触发",
            Row("最多显示释义", maxOptions),
            pos,
            Row("显示位置", position),
            Row("字号", fontSize),
            Row("停顿后翻译 (ms)", dwell)));

        var diagnose = new Button { Content = "导出候选窗口诊断信息…", Padding = new Thickness(12, 4, 12, 4), HorizontalAlignment = HorizontalAlignment.Left };
        diagnose.Click += async (_, _) => await _app.ExportDiagnosticsAsync();
        var openLog = new Button { Content = "打开日志文件夹", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0) };
        openLog.Click += (_, _) =>
        {
            Directory.CreateDirectory(AppSettings.Directory);
            Process.Start(new ProcessStartInfo("explorer.exe", AppSettings.Directory) { UseShellExecute = true });
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(diagnose);
        buttons.Children.Add(openLog);
        root.Children.Add(Section(
            "诊断",
            new TextBlock
            {
                Text = "若输入拼音时没有出现译文：点击按钮后 10 秒内切到输入框打拼音，然后每隔 1 秒按一次方向键切换候选，共 3～4 次，Glint 会记录候选窗口结构，用于适配你的输入法。",
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brushes.DimGray,
                FontSize = 12,
            },
            buttons));
        _loading = false;
        return new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 820 };
    }

    private CheckBox LaunchAtLoginBox()
    {
        var box = new CheckBox { Content = "登录 Windows 时启动", IsChecked = SafeLaunchAtLogin() };
        box.Click += (_, _) =>
        {
            try
            {
                LaunchAtLogin.Set(box.IsChecked == true);
            }
            catch (Exception error)
            {
                Log.Write($"launch at login failed: {error.GetType().Name}");
                box.IsChecked = SafeLaunchAtLogin();
            }
        };
        return box;
    }

    private static bool SafeLaunchAtLogin()
    {
        try
        {
            return LaunchAtLogin.IsEnabled;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void Update(Action<AppSettings> change)
    {
        if (_loading)
        {
            return;
        }
        _app.UpdateSettings(change);
        Refresh();
    }

    public void Refresh()
    {
        var s = _app.Settings;
        // The tray can pause/resume while this window exists; keep the checkbox in sync.
        _enabled.IsChecked = s.Enabled;
        _status.Text = _app.StatusText;
        _languageNote.Text = s.Target == TranslationTarget.English
            ? "英语使用内置 CC-CEDICT 与 ECDICT 词典，离线可用。短句翻译需要本地模型（后续版本）。"
            : $"{s.Target.ChineseDisplayName()}需要本地翻译模型，Windows 版尚未提供，选择后暂时不会显示译文。";
    }

    private static GroupBox Section(string title, params UIElement[] children)
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        foreach (var child in children)
        {
            if (child is FrameworkElement element)
            {
                element.Margin = new Thickness(element.Margin.Left, 4, element.Margin.Right, 4);
            }
            panel.Children.Add(child);
        }
        return new GroupBox { Header = title, Content = panel, Margin = new Thickness(0, 6, 0, 6) };
    }

    private static UIElement Row(string label, UIElement control)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(control, 1);
        grid.Children.Add(text);
        grid.Children.Add(control);
        return grid;
    }
}
