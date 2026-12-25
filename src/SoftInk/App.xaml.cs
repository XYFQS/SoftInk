using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using SoftInk.Models;
using SoftInk.Services;
using SoftInk.ViewModels;
using SoftInk.Views;
using Forms = System.Windows.Forms;

namespace SoftInk;

public partial class App : System.Windows.Application
{
    private SingleInstanceService? _singleInstance;
    private SettingsStore _settingsStore = null!;
    private AppSettings _settings = null!;
    private ThemeManager _themeManager = null!;
    private GlossaryStore _glossaryStore = null!;
    private LocalDictEngine _dictEngine = null!;
    private OfflineSpeechService _speechService = null!;
    private LlamaTranslationService _llamaService = null!;
    private SelectionCaptureService _selectionService = null!;

    private MainViewModel _mainVm = null!;
    private MainWindow _mainWindow = null!;
    private Forms.NotifyIcon? _trayIcon;

    protected override void OnStartup(StartupEventArgs e)
    {
        AttachCrashHandlers();
        base.OnStartup(e);

        _singleInstance = new SingleInstanceService();
        if (!_singleInstance.IsPrimaryInstance)
        {
            SingleInstanceService.SignalRunningInstance();
            _singleInstance.Dispose();
            Shutdown();
            return;
        }

        _settingsStore = new SettingsStore();
        _settings = _settingsStore.Load();

        // Sync Windows auto-start registry entry with current setting (default: false for open-source users)
        StartupManager.Apply(_settings.AutoStart);

        // Apply System / Light / Dark theme immediately
        _themeManager = new ThemeManager();
        _themeManager.ApplyTheme(_settings.ThemeMode);

        // Pre-load modular academic glossaries (auto-seeds %LocalAppData%\SoftInk\glossaries\ on first launch)
        _glossaryStore = new GlossaryStore();
        var glossarySource = _settingsStore.ResolveGlossarySourcePath(_settings);
        _glossaryStore.EnsureLoaded(glossarySource);

        _dictEngine = new LocalDictEngine(_glossaryStore);
        // Pre-warm mmap SQLite connection in background so even the 1st lookup is <1ms
        var dbPath = _settingsStore.ResolveDatabasePath(_settings);
        _ = Task.Run(() => _dictEngine.WarmUp(dbPath));

        _speechService = new OfflineSpeechService();
        _llamaService = new LlamaTranslationService(_settingsStore, _glossaryStore);
        _llamaService.StartIdleMonitor(() => _settings);

        _selectionService = new SelectionCaptureService();
        _selectionService.Initialize(_settings.LookupHotkey, _settings.ToggleWindowHotkey, _settings.EnableAutoMouseSelection);

        _mainVm = new MainViewModel(
            _settings,
            _settingsStore,
            _themeManager,
            _glossaryStore,
            _dictEngine,
            _speechService,
            _llamaService,
            _selectionService);

        _mainWindow = new MainWindow(_mainVm, _settings, _settingsStore, _themeManager);

        _singleInstance.WakeupRequested += () =>
        {
            _ = Dispatcher.BeginInvoke(() => _mainWindow.ShowAndFocus());
        };
        _singleInstance.StartListening();

        _selectionService.TextCaptured += (text, cursorPt) =>
        {
            _mainVm.HandleCapturedSelectionFast(text, () => _mainWindow.ShowNearCursor(cursorPt));
        };

        _selectionService.ToggleWindowRequested += () =>
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Send, () => _mainWindow.ToggleVisibility());
        };

        InitializeTrayIcon();

        // Pre-warm local GGUF sentence model in background when available & not configured for idle-unload
        if (_settings.EnableSentenceTranslation && !_settings.AutoUnloadOnIdle)
        {
            _ = _llamaService.WarmUpAsync(_settings);
        }
        else if (!_llamaService.HasLocalEngineAndModel(_settings))
        {
            _ = _llamaService.WarmUpAsync(_settings);
        }

        var isSilentBoot = e.Args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));
        if (!isSilentBoot)
        {
            _mainWindow.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            _mainWindow.ShowAndFocus();
        }
        else
        {
            _mainWindow.WarmUpHandleSilently();
        }
    }

    private void AttachCrashHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            CrashLogger.Log("DispatcherUnhandledException", args.Exception);
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                CrashLogger.Log("AppDomainUnhandledException", ex);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            CrashLogger.Log("UnobservedTaskException", args.Exception);
            args.SetObserved();
        };
    }

    private void InitializeTrayIcon()
    {
        Icon appIcon = LoadTrayIcon();

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("显示 / 隐藏窗口", null, (_, _) => Dispatcher.Invoke(() => _mainWindow.ToggleVisibility()));

        var autoSelectItem = new Forms.ToolStripMenuItem("自动鼠标划词监听")
        {
            Checked = _settings.EnableAutoMouseSelection,
            CheckOnClick = true
        };
        autoSelectItem.CheckedChanged += (_, _) =>
        {
            Dispatcher.Invoke(() => _mainVm.IsAutoMouseSelectionEnabled = autoSelectItem.Checked);
        };
        menu.Items.Add(autoSelectItem);

        menu.Items.Add("打开术语表目录", null, (_, _) => Dispatcher.Invoke(() => _mainVm.OpenGlossariesFolderCommand.Execute(null)));
        menu.Items.Add("偏好设置", null, (_, _) => Dispatcher.Invoke(() => _mainWindow.ShowAndFocus(openSettings: true)));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出 SoftInk", null, (_, _) => Dispatcher.Invoke(ExitApplication));

        menu.Opening += (_, _) =>
        {
            autoSelectItem.Checked = _settings.EnableAutoMouseSelection;
        };

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = appIcon,
            Text = "SoftInk · 离线学术词典与句译",
            Visible = true,
            ContextMenuStrip = menu
        };

        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
            {
                Dispatcher.Invoke(() => _mainWindow.ToggleVisibility());
            }
        };
    }

    private static Icon LoadTrayIcon()
    {
        try
        {
            var res = GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (res?.Stream is not null)
            {
                using var stream = res.Stream;
                return new Icon(stream);
            }
        }
        catch
        {
        }

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        return File.Exists(icoPath) ? new Icon(icoPath) : SystemIcons.Application;
    }

    private void ExitApplication()
    {
        _mainWindow.AllowShutdownClose();
        _mainWindow.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _selectionService?.Dispose();
        _dictEngine?.Dispose();
        _glossaryStore?.Dispose();
        _llamaService?.Dispose();
        _speechService?.Dispose();
        _themeManager?.Dispose();
        _singleInstance?.Dispose();

        base.OnExit(e);
    }
}
