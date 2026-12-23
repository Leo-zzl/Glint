using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Glint.Core;
using Glint.Inference;
using Glint.Platform;
using Microsoft.Win32;

namespace Glint.App;

/// <summary>Main window: status, language, display, general options and diagnostics.</summary>
public sealed class SettingsWindow : Window
{
    private readonly GlintApplication _app;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _languageNote = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, FontSize = 12 };
    private readonly CheckBox _enabled = new() { Content = "启用 Glint" };
    private readonly TextBlock _modelStatus = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly TextBlock _modelTest = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brushes.DimGray };
    private readonly ComboBox _provider = new() { Width = 340 };
    private readonly StackPanel _localPanel = new();
    private readonly StackPanel _remotePanel = new();
    private readonly TextBox _llamaServer = new() { Width = 260 };
    private readonly TextBox _llamaModel = new() { Width = 260 };
    private readonly TextBox _llamaPort = new() { Width = 80 };
    private readonly TextBox _llamaUrl = new() { Width = 260 };
    private readonly TextBox _llamaModelName = new() { Width = 260 };
    private readonly TextBox _baseUrl = new() { Width = 300 };
    private readonly TextBox _model = new() { Width = 300 };
    private readonly PasswordBox _apiKey = new() { Width = 300 };
    private readonly TextBlock _apiKeyNote = new() { FontSize = 12, Foreground = Brushes.DimGray };
    private readonly TextBlock _privacyNote = new()
    {
        TextWrapping = TextWrapping.Wrap,
        FontSize = 12,
        Foreground = Brushes.DarkOrange,
        Text = "使用在线 API 时，当前候选词会发送到该服务商的服务器（只发送候选词，不发送正文；密码框中不读取）。公司电脑请先确认是否符合公司规定。",
    };
    private Button? _testButton;
    private UIElement? _apiKeyRow;
    private UIElement? _fallbackRow;
    private readonly ComboBox _fallback = new() { Width = 340 };
    private readonly TextBlock _fallbackHint = Hint(
        "在线接口出错或 8 秒内没有响应时，改用本机 Ollama 翻译，并在 60 秒内直接使用本机模型；两者都不可用就不显示译文。"
        + "Ollama 地址和模型沿用“本地 Ollama 模型”里保存的设置，默认 127.0.0.1:11434、translategemma:4b。");
    private readonly TextBlock _ollamaHint = Hint(
        "先安装 Ollama（ollama.com），在命令行运行 ollama pull translategemma:4b 下载模型（约 3.3 GB）。"
        + "Glint 会用 TranslateGemma 专用的翻译提示词，候选词不出本机。模型名可以换成 translategemma:12b 等。");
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

        root.Children.Add(BuildModelSection(s));

        var maxOptions = new ComboBox { Width = 80 };
        for (var i = 1; i <= 9; i++) maxOptions.Items.Add(i);
        maxOptions.SelectedItem = s.MaxOptions;
        maxOptions.SelectionChanged += (_, _) => Update(x => x.MaxOptions = (int)maxOptions.SelectedItem);

        var pos = new CheckBox { Content = "显示词性（仅英语）", IsChecked = s.ShowPartsOfSpeech };
        pos.Click += (_, _) => Update(x => x.ShowPartsOfSpeech = pos.IsChecked == true);

        var clickToInsert = new CheckBox { Content = "点击浮窗里的译文直接上屏（替换正在输入的拼音）", IsChecked = s.ClickToInsert };
        clickToInsert.Click += (_, _) => Update(x => x.ClickToInsert = clickToInsert.IsChecked == true);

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
            clickToInsert,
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

    private GroupBox BuildModelSection(AppSettings s)
    {
        foreach (var provider in Enum.GetValues<TranslationProvider>())
        {
            _provider.Items.Add(new ComboBoxItem { Content = provider.DisplayName(), Tag = provider });
        }
        _provider.SelectedIndex = (int)s.Provider;
        _provider.SelectionChanged += (_, _) => LoadProviderFields(_app.Settings, SelectedProvider);

        _localPanel.Children.Add(Hint("下载 llama.cpp 的 Windows 版（llama-…-bin-win-cpu-x64.zip），再准备一个 GGUF 模型文件，例如 Qwen3-1.7B 或 Qwen3-4B 的 Q4_K_M 量化版。Glint 会在后台启动 llama-server，只监听本机。"));
        _localPanel.Children.Add(Row("llama-server.exe", FileRow(_llamaServer, "llama-server.exe|llama-server.exe|可执行文件 (*.exe)|*.exe")));
        _localPanel.Children.Add(Row("模型文件 (.gguf)", FileRow(_llamaModel, "GGUF 模型 (*.gguf)|*.gguf")));
        _localPanel.Children.Add(Row("端口", _llamaPort));
        _localPanel.Children.Add(Hint("用 Ollama 的话请直接在“翻译引擎”里选“本地 Ollama 模型”。已经自己运行了 llama-server 或 LM Studio？把上面的 llama-server.exe 留空，在下面填它的地址："));
        _localPanel.Children.Add(Row("已运行服务地址", _llamaUrl));
        _localPanel.Children.Add(Row("模型名称", _llamaModelName));
        _localPanel.Children.Add(Hint("LM Studio 需要填模型名称；Glint 启动的 llama-server 不需要。"));

        _remotePanel.Children.Add(_ollamaHint);
        _remotePanel.Children.Add(Row("服务地址", _baseUrl));
        _remotePanel.Children.Add(Row("模型", _model));
        _apiKeyRow = Row("API Key", _apiKey);
        _remotePanel.Children.Add(_apiKeyRow);
        _remotePanel.Children.Add(_apiKeyNote);
        _fallback.Items.Add(new ComboBoxItem { Content = "不使用（直接不显示译文）", Tag = TranslationProvider.None });
        _fallback.Items.Add(new ComboBoxItem { Content = "本地 Ollama（translategemma:4b）", Tag = TranslationProvider.Ollama });
        _fallbackRow = Row("在线不可用时改用", _fallback);
        _remotePanel.Children.Add(_fallbackRow);
        _remotePanel.Children.Add(_fallbackHint);
        _remotePanel.Children.Add(_privacyNote);

        var save = new Button { Content = "保存并应用", Padding = new Thickness(12, 4, 12, 4) };
        save.Click += (_, _) =>
        {
            var draft = Draft();
            _app.UpdateSettings(x => CopyModelSettings(draft, x), reloadModels: true);
            _apiKey.Clear();
            Refresh();
        };
        _testButton = new Button { Content = "测试连接", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0) };
        _testButton.Click += async (_, _) => await TestAsync();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(save);
        buttons.Children.Add(_testButton);

        LoadProviderFields(s, s.Provider);
        return Section(
            "长句翻译模型",
            Hint("词典只收录词和短语；长句和词典里没有的内容交给这里选择的模型翻译。"),
            Row("翻译引擎", _provider),
            _localPanel,
            _remotePanel,
            buttons,
            _modelTest,
            _modelStatus);
    }

    /// <summary>Shows next to each engine whether it is set up and has been seen working.</summary>
    private void RefreshProviderLabels(AppSettings s)
    {
        foreach (ComboBoxItem item in _provider.Items)
        {
            if (item.Tag is TranslationProvider provider)
            {
                item.Content = provider == TranslationProvider.None
                    ? provider.DisplayName()
                    : $"{provider.DisplayName()}　·　{s.State(provider).Label()}";
                item.Foreground = s.State(provider) switch
                {
                    ProviderState.Verified => Brushes.ForestGreen,
                    ProviderState.NotConfigured when provider != TranslationProvider.None => Brushes.Gray,
                    _ => Brushes.Black,
                };
            }
        }
        foreach (ComboBoxItem item in _fallback.Items)
        {
            if (item.Tag is TranslationProvider.Ollama)
            {
                item.Content = $"本地 Ollama（translategemma:4b）　·　{s.State(TranslationProvider.Ollama).Label()}";
            }
        }
    }

    private TranslationProvider SelectedProvider =>
        _provider.SelectedItem is ComboBoxItem { Tag: TranslationProvider provider } ? provider : TranslationProvider.None;

    private void LoadProviderFields(AppSettings s, TranslationProvider provider)
    {
        _localPanel.Visibility = provider == TranslationProvider.LocalLlama ? Visibility.Visible : Visibility.Collapsed;
        _remotePanel.Visibility = provider.UsesEndpointFields() ? Visibility.Visible : Visibility.Collapsed;
        var remote = provider.IsRemote() ? Visibility.Visible : Visibility.Collapsed;
        _apiKeyRow?.SetValue(VisibilityProperty, remote);
        _apiKeyNote.Visibility = remote;
        _privacyNote.Visibility = remote;
        _fallbackRow?.SetValue(VisibilityProperty, remote);
        _fallbackHint.Visibility = remote;
        _fallback.SelectedIndex = s.FallbackProvider == TranslationProvider.Ollama ? 1 : 0;
        _ollamaHint.Visibility = provider == TranslationProvider.Ollama ? Visibility.Visible : Visibility.Collapsed;
        _testButton?.SetValue(IsEnabledProperty, provider != TranslationProvider.None);
        _modelTest.Text = "";
        _llamaServer.Text = s.LlamaServerPath;
        _llamaModel.Text = s.LlamaModelPath;
        _llamaPort.Text = s.LlamaPort.ToString();
        _llamaUrl.Text = s.LlamaExternalUrl;
        var localModel = s.Endpoint(TranslationProvider.LocalLlama).Model;
        _llamaModelName.Text = localModel == TranslationProvider.LocalLlama.DefaultModel() ? "" : localModel;
        if (provider.UsesEndpointFields())
        {
            var endpoint = s.Endpoint(provider);
            _baseUrl.Text = endpoint.BaseUrl;
            _model.Text = endpoint.Model;
            _apiKey.Clear();
            _apiKeyNote.Text = endpoint.ProtectedApiKey.Length > 0
                ? "已保存 API Key（用 Windows 账户加密）。留空表示不修改。"
                : "请填写 API Key（仅本机服务可留空），保存时用 Windows 账户加密。";
        }
    }

    /// <summary>Current settings with the model fields from the form, not yet saved.</summary>
    private AppSettings Draft()
    {
        var draft = _app.Settings.Clone();
        var provider = SelectedProvider;
        draft.Provider = provider;
        draft.LlamaServerPath = _llamaServer.Text.Trim().Trim('"');
        draft.LlamaModelPath = _llamaModel.Text.Trim().Trim('"');
        draft.LlamaPort = int.TryParse(_llamaPort.Text, out var port) ? port : TranslationProviders.DefaultLlamaPort;
        draft.LlamaExternalUrl = _llamaUrl.Text.Trim();
        if (provider.IsRemote())
        {
            draft.FallbackProvider = _fallback.SelectedItem is ComboBoxItem { Tag: TranslationProvider fallback } ? fallback : TranslationProvider.None;
        }
        if (provider == TranslationProvider.LocalLlama)
        {
            draft.Endpoints[TranslationProvider.LocalLlama.ToString()] = new RemoteEndpoint
            {
                BaseUrl = "",
                Model = _llamaModelName.Text.Trim(),
            };
        }
        if (provider.UsesEndpointFields())
        {
            var saved = draft.Endpoint(provider);
            draft.Endpoints[provider.ToString()] = new RemoteEndpoint
            {
                BaseUrl = _baseUrl.Text.Trim(),
                Model = _model.Text.Trim(),
                ProtectedApiKey = !provider.IsRemote() ? ""
                    : _apiKey.Password.Length > 0 ? ProtectKey(_apiKey.Password.Trim()) : saved.ProtectedApiKey,
            };
        }
        return draft;
    }

    /// <summary>
    /// DPAPI ciphertext differs on every call, and the "verified" mark is tied to the stored
    /// ciphertext, so the same typed key must encrypt to the same value for the test and the save.
    /// Only a hash of the typed key is kept to recognise it.
    /// </summary>
    private string ProtectKey(string plain)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(plain)));
        if (_lastProtected is { } last && last.Hash == hash)
        {
            return last.Cipher;
        }
        var cipher = SecretProtector.Protect(plain);
        _lastProtected = (hash, cipher);
        return cipher;
    }

    private (string Hash, string Cipher)? _lastProtected;

    private static void CopyModelSettings(AppSettings from, AppSettings to)
    {
        to.Provider = from.Provider;
        to.FallbackProvider = from.FallbackProvider;
        to.LlamaServerPath = from.LlamaServerPath;
        to.LlamaModelPath = from.LlamaModelPath;
        to.LlamaPort = from.LlamaPort;
        to.LlamaExternalUrl = from.LlamaExternalUrl;
        to.Endpoints = from.Endpoints;
    }

    private async Task TestAsync()
    {
        if (_app.Models is not { } models || _testButton is null)
        {
            return;
        }
        var draft = Draft();
        if (draft.Provider == TranslationProvider.LocalLlama && draft.LlamaServerPath.Length > 0)
        {
            // Testing a Glint-managed server needs it running: save first.
            _app.UpdateSettings(x => CopyModelSettings(draft, x), reloadModels: true);
            _apiKey.Clear();
        }
        _testButton.IsEnabled = false;
        _modelTest.Text = "正在测试…";
        try
        {
            var report = await models.TestAsync(draft);
            _modelTest.Text = report.Text;
            _app.MarkProviders(draft, report.Outcomes);
        }
        finally
        {
            _testButton.IsEnabled = true;
        }
    }

    private static UIElement FileRow(TextBox box, string filter)
    {
        var browse = new Button { Content = "浏览…", Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(6, 0, 0, 0) };
        browse.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true };
            if (dialog.ShowDialog() == true)
            {
                box.Text = dialog.FileName;
            }
        };
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(box);
        panel.Children.Add(browse);
        return panel;
    }

    private static TextBlock Hint(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = Brushes.DimGray,
        FontSize = 12,
    };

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
        _modelStatus.Text = _app.ModelStatusText;
        RefreshProviderLabels(s);
        _languageNote.Text = s.Target == TranslationTarget.English
            ? "英语的词和短语使用内置 CC-CEDICT 与 ECDICT 词典，离线可用；长句由下面的翻译模型处理。"
            : $"{s.Target.ChineseDisplayName()}没有内置词典，全部由下面的翻译模型处理。";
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
