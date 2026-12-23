using System.IO;
using System.Windows;
using WpfApp1.Services;

namespace WpfApp1;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\QuickDock.SingleInstance";
    private const string ShowWindowEventName = @"Local\QuickDock.ShowWindow";

    private TrayIconService? _trayIconService;
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private RegisteredWaitHandle? _showWindowWait;
    private bool _ownsSingleInstanceMutex;

    public TrayIconService TrayIconService => _trayIconService
        ?? throw new InvalidOperationException("Tray icon service is not initialized.");

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Contains("--generate-icon"))
        {
            var projectRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
            AppIconHelper.SaveIconFile(Path.Combine(projectRoot, "Assets", "AppIcon.ico"));
            Shutdown();
            return;
        }

        if (StartupHelper.HandleStartupCommandLine(e.Args))
        {
            Shutdown();
            return;
        }

        if (!AcquireSingleInstance())
        {
            Shutdown();
            return;
        }

        _trayIconService = new TrayIconService();
        _trayIconService.ExitRequested += () => Shutdown();

        var mainWindow = new MainWindow();
        _trayIconService.SetMainWindow(mainWindow);
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _trayIconService?.Dispose();
        ReleaseSingleInstance();
        base.OnExit(e);
    }

    private bool AcquireSingleInstance()
    {
        try
        {
            _singleInstanceMutex = new Mutex(
                initiallyOwned: true,
                SingleInstanceMutexName,
                out var createdNew);
            _ownsSingleInstanceMutex = createdNew;
            _showWindowEvent = new EventWaitHandle(
                initialState: false,
                EventResetMode.AutoReset,
                ShowWindowEventName);

            if (!createdNew)
            {
                _showWindowEvent.Set();
                return false;
            }

            _showWindowWait = ThreadPool.RegisterWaitForSingleObject(
                _showWindowEvent,
                OnShowWindowSignal,
                state: null,
                Timeout.Infinite,
                executeOnlyOnce: false);
            return true;
        }
        catch
        {
            ReleaseSingleInstance();
            return true;
        }
    }

    private void OnShowWindowSignal(object? state, bool timedOut)
    {
        if (timedOut)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (MainWindow is MainWindow mainWindow)
            {
                mainWindow.RestoreFromTray();
            }
        });
    }

    private void ReleaseSingleInstance()
    {
        _showWindowWait?.Unregister(waitObject: null);
        _showWindowWait = null;
        _showWindowEvent?.Dispose();
        _showWindowEvent = null;

        if (_ownsSingleInstanceMutex)
        {
            try
            {
                _singleInstanceMutex?.ReleaseMutex();
            }
            catch
            {
                // The process is already exiting; the OS will release the mutex.
            }
        }

        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
        _ownsSingleInstanceMutex = false;
    }
}
