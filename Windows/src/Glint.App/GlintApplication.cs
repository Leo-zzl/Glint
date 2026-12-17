using System.Diagnostics;
using System.IO;
using System.Windows;
using Glint.Core;
using Glint.Dictionary;
using Glint.Platform;
using Forms = System.Windows.Forms;

namespace Glint.App;

/// <summary>Composition root: settings, dictionaries, monitor, HUD, tray and main window.</summary>
public sealed class GlintApplication : Application
{
    private readonly bool _startInBackground;
    private readonly object _settingsLock = new();
    private AppSettings _settings = AppSettings.Load();
    private BundledDictionaries? _dictionaries;
    private SmartRouter? _router;
    private HudWindow? _hud;
    private CandidateMonitor? _monitor;
    private SettingsWindow? _window;
    private Forms.NotifyIcon? _tray;
    private Forms.ToolStripMenuItem? _toggleItem;
    private System.Drawing.Icon? _activeIcon;
    private System.Drawing.Icon? _pausedIcon;

    public GlintApplication(bool startInBackground)
    {
        _startInBackground = startInBackground;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    public AppSettings Settings
    {
        get
        {
            lock (_settingsLock)
            {
                return _settings;
            }
        }
    }

    public string StatusText
    {
        get
        {
            var dictionaries = _dictionaries is null ? "词典未加载" : "内置词典已加载";
            var state = Settings.Enabled ? "运行中" : "已暂停";
            return $"状态：{state} · {dictionaries}。推荐使用 Windows 11 自带的“微软拼音”输入法。";
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Log.Write($"start version={typeof(GlintApplication).Assembly.GetName().Version}");
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write($"ui exception: {args.Exception.GetType().Name}: {args.Exception.Message}");
            args.Handled = true;
        };

        var appDirectory = AppContext.BaseDirectory;
        _dictionaries = BundledDictionaries.Load(appDirectory);
        _router = new SmartRouter(_dictionaries.Router, UnavailableTranslationEngine.Instance, _dictionaries.PartOfSpeech);

        _hud = new HudWindow { Left = -32000, Top = -32000 };
        _hud.EnsureCreated();
        _monitor = new CandidateMonitor(Dispatcher, _hud, () => Settings, () => _router!);
        _monitor.Start();

        CreateTray();
        if (!_startInBackground || !Settings.FirstRunCompleted)
        {
            ShowMainWindow();
            UpdateSettings(s => s.FirstRunCompleted = true);
        }
    }

    public void UpdateSettings(Action<AppSettings> change)
    {
        lock (_settingsLock)
        {
            var copy = new AppSettings
            {
                Enabled = _settings.Enabled,
                TargetLanguage = _settings.TargetLanguage,
                Mode = _settings.Mode,
                MaxOptions = _settings.MaxOptions,
                ShowPartsOfSpeech = _settings.ShowPartsOfSpeech,
                Position = _settings.Position,
                DwellMilliseconds = _settings.DwellMilliseconds,
                FontSize = _settings.FontSize,
                FirstRunCompleted = _settings.FirstRunCompleted,
            };
            change(copy);
            _settings = copy;
            try
            {
                copy.Save();
            }
            catch (Exception error)
            {
                Log.Write($"settings save failed: {error.GetType().Name}");
            }
        }
        _monitor?.ClearCache();
        RefreshTray();
        _window?.Refresh();
    }

    public void ShowMainWindow()
    {
        _window ??= new SettingsWindow(this);
        _window.Refresh();
        _window.Show();
        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }
        _window.Activate();
    }

    public async Task ExportDiagnosticsAsync()
    {
        _tray?.ShowBalloonTip(4000, "Glint 诊断", "请在 10 秒内切到输入框打拼音，然后每隔 1 秒按一次方向键切换候选，共 3～4 次。", Forms.ToolTipIcon.Info);
        string report;
        try
        {
            // UIA client calls must not run on the UI thread; use a dedicated reader so the
            // monitor's own state is untouched.
            report = await Task.Factory.StartNew(
                () =>
                {
                    using var reader = new CandidateReader();
                    using var recording = Glint.Platform.Diagnostics.Start(reader);
                    for (var i = 0; i < 20; i++)
                    {
                        Thread.Sleep(500);
                        recording.Sample();
                    }
                    return recording.Finish();
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }
        catch (Exception error)
        {
            report = $"diagnostics failed: {error}";
        }
        Directory.CreateDirectory(AppSettings.Directory);
        var path = Path.Combine(AppSettings.Directory, $"glint-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        await File.WriteAllTextAsync(path, report);
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    private void CreateTray()
    {
        _activeIcon = LoadIcon("Glint.ico");
        _pausedIcon = LoadIcon("GlintPaused.ico") ?? _activeIcon;
        var menu = new Forms.ContextMenuStrip();
        _toggleItem = new Forms.ToolStripMenuItem("", null, (_, _) => UpdateSettings(s => s.Enabled = !s.Enabled));
        menu.Items.Add(_toggleItem);
        menu.Items.Add(new Forms.ToolStripMenuItem("打开 Glint…", null, (_, _) => ShowMainWindow()));
        menu.Items.Add(new Forms.ToolStripMenuItem("导出诊断信息…", null, async (_, _) => await ExportDiagnosticsAsync()));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem("退出 Glint", null, (_, _) => Quit()));
        _tray = new Forms.NotifyIcon
        {
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
            {
                ShowMainWindow();
            }
        };
        RefreshTray();
    }

    private void RefreshTray()
    {
        if (_tray is null || _toggleItem is null)
        {
            return;
        }
        var enabled = Settings.Enabled;
        _toggleItem.Text = enabled ? "暂停翻译" : "恢复翻译";
        _tray.Icon = enabled ? _activeIcon : _pausedIcon;
        _tray.Text = enabled ? "Glint：运行中" : "Glint：已暂停";
    }

    private static System.Drawing.Icon? LoadIcon(string name)
    {
        using var stream = typeof(GlintApplication).Assembly.GetManifestResourceStream(name);
        return stream is null ? null : new System.Drawing.Icon(stream);
    }

    private void Quit()
    {
        _monitor?.Dispose();
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        _dictionaries?.Dispose();
        Log.Write("quit");
        Shutdown();
    }
}
