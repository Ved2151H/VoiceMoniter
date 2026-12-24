using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using SoundGuard.Audio;
using SoundGuard.Data;
using SoundGuard.Models;
using SoundGuard.Services;
using SoundGuard.ViewModels;

namespace SoundGuard;

public partial class App : Application, IAppShell
{
    private const string MutexName = @"Local\SoundGuard.SingleInstance";
    private const string ShowEventName = @"Local\SoundGuard.ShowEvent";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private Thread? _showThread;
    private readonly CancellationTokenSource _cts = new();
    private bool _shuttingDown;
    private bool _cleanedUp;

    private SettingsService? _settingsService;
    private DatabaseService? _database;
    private HistoryService? _history;
    private AudioDeviceManager? _deviceManager;
    private AudioCaptureService? _capture;
    private VolumeAnalyzer? _analyzer;
    private AlertService? _alerts;
    private MonitoringService? _monitoring;
    private OfflineProtectionService? _offline;
    private TrayService? _tray;
    private MainViewModel? _viewModel;
    private MainWindow? _window;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Single instance. A second launch signals the first window to show and then exits.
        _mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            try
            {
                using EventWaitHandle existing = EventWaitHandle.OpenExisting(ShowEventName);
                existing.Set();
            }
            catch
            {
                // The first instance is still starting; nothing else to do.
            }
            Shutdown();
            return;
        }

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _showThread = new Thread(ShowSignalLoop) { IsBackground = true, Name = "SoundGuard.ShowSignal" };
        _showThread.Start();

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        AppPaths.EnsureDataFolder();

        _settingsService = new SettingsService();
        _settingsService.Load();
        ThemeService.Apply(_settingsService.Settings.LightTheme);
        try
        {
            StartupService.SyncIfEnabled(_settingsService.Settings.LaunchAtStartup);
        }
        catch
        {
            // The startup entry is cosmetic; never block app start.
        }

        string activeDeviceKey = ApplicationSettings.DeviceKey(_settingsService.Settings.Microphone.DeviceId);
        _database = new DatabaseService(AppPaths.DataFolder);
        _database.Initialize(activeDeviceKey);
        _history = new HistoryService(_database);
        _history.Initialize(activeDeviceKey, DateTime.Now);

        _deviceManager = new AudioDeviceManager();
        _capture = new AudioCaptureService();
        _analyzer = new VolumeAnalyzer();
        _alerts = new AlertService(() => _settingsService.Settings);
        _monitoring = new MonitoringService(_settingsService, _history, _deviceManager, _capture, _analyzer, _alerts);
        _offline = new OfflineProtectionService();

        _viewModel = new MainViewModel(_settingsService, _monitoring, _history, _deviceManager, _alerts, _offline, this);
        _tray = new TrayService(
            ShowMainWindow,
            () => _viewModel?.ToggleMonitoring(),
            () => _viewModel?.PreviewAlert(),
            ExitApplication);

        _window = new MainWindow(_viewModel, _settingsService, this);
        MainWindow = _window;

        try
        {
            _monitoring.Initialize();
        }
        catch (Exception ex)
        {
            LogError(ex);
        }

        // Started by Windows (startup entry with --minimized): stay minimized.
        bool startMinimized = false;
        foreach (string arg in e.Args)
        {
            if (string.Equals(arg, StartupService.MinimizedArgument, StringComparison.OrdinalIgnoreCase))
            {
                startMinimized = true;
                break;
            }
        }

        bool startInTray = startMinimized && _settingsService.Settings.MinimizeToTray;
        if (startInTray) _window.Opacity = 0;
        _window.Show();
        if (startInTray)
        {
            // Show without paint, then hide to the tray right away.
            _window.Hide();
            _window.Opacity = 1;
        }
        else if (startMinimized)
        {
            _window.WindowState = WindowState.Minimized;
        }

        // Verify firewall protection once after the window is visible (does not block the UI).
        _ = _viewModel.CheckOfflineProtectionAsync();
    }

    private void ShowSignalLoop()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                EventWaitHandle? handle = _showEvent;
                if (handle == null) return;
                if (!handle.WaitOne(500)) continue;
                if (_cts.IsCancellationRequested) return;
                Dispatcher.BeginInvoke(new Action(ShowMainWindow));
            }
        }
        catch
        {
            // The handle is disposed during exit; stop the loop quietly.
        }
    }

    // ------------------------------------------------------------------ IAppShell

    public void ShowMainWindow()
    {
        if (_window == null) return;
        try
        {
            if (!_window.IsVisible) _window.Show();
            if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
            _window.Activate();
            _window.Topmost = true;
            _window.Topmost = false;
            _viewModel?.OnWindowShown();
        }
        catch (Exception ex)
        {
            LogError(ex);
        }
    }

    public void HideMainWindow()
    {
        try
        {
            _window?.Hide();
        }
        catch (Exception ex)
        {
            LogError(ex);
        }
    }

    public void SetTrayTooltip(string text) => _tray?.SetTooltip(text);

    public void SetTrayPaused(bool paused) => _tray?.SetPaused(paused);

    public void ExitApplication()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        Cleanup();
        Shutdown();
    }

    // ------------------------------------------------------------------ Shutdown

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        _shuttingDown = true;
        Cleanup();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!_cleanedUp) Cleanup();
        try { _cts.Cancel(); } catch { }
        try { _showEvent?.Dispose(); } catch { }
        try { _mutex?.ReleaseMutex(); } catch { }
        try { _mutex?.Dispose(); } catch { }
        base.OnExit(e);
    }

    private void Cleanup()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;

        try { _viewModel?.SaveSettingsNow(); } catch (Exception ex) { LogError(ex); }
        try { _monitoring?.Shutdown(); } catch (Exception ex) { LogError(ex); }
        try { _alerts?.Dispose(); } catch (Exception ex) { LogError(ex); }
        try { _tray?.Dispose(); } catch (Exception ex) { LogError(ex); }
        try { _history?.Dispose(); } catch (Exception ex) { LogError(ex); }
        try { _database?.Dispose(); } catch (Exception ex) { LogError(ex); }

        try { _cts.Cancel(); } catch { }
        try { _window?.Close(); } catch { }
    }

    // ------------------------------------------------------------------ Error log

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogError(e.Exception);
        e.Handled = true;
    }

    private static void LogError(Exception ex)
    {
        try
        {
            AppPaths.EnsureDataFolder();
            File.AppendAllText(AppPaths.ErrorLogPath, $"[{DateTime.Now:O}] {ex}\r\n");
        }
        catch
        {
            // Logging must never throw.
        }
    }
}
