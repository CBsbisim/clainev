using System.Threading;
using System.Windows;
using Clainev.Services;

namespace Clainev;

public partial class App : Application
{
    private const string MutexName = "Clainev_SingleInstance";
    private const string WakeEventName = "Clainev_Wake";

    private Mutex? _mutex;
    private EventWaitHandle? _wakeEvent;
    private MainWindow? _window;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Single instance: if Clainev is already running (e.g. the user clicked the
        // bottom-right orb, which launches "Clainev.exe --wake"), just wake the running copy.
        _mutex = new Mutex(true, MutexName, out bool isFirst);
        _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
        if (!isFirst)
        {
            // we were launched by a click (the wake orb), so we may hand "come to the front" rights over
            Native.AllowSetForegroundWindow(Native.ASFW_ANY);
            _wakeEvent.Set();
            Shutdown();
            return;
        }

        var wakeThread = new Thread(() =>
        {
            while (true)
            {
                _wakeEvent.WaitOne();
                Dispatcher.Invoke(() => _window?.ShowPanel());
            }
        }) { IsBackground = true };
        wakeThread.Start();

        try
        {
            DesktopSetup.Run();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Couldn't set up your desktop:\n" + ex.Message, "CLAINEV", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        _window = new MainWindow();
        _window.ShowPanel();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mutex?.Dispose();
        _wakeEvent?.Dispose();
        base.OnExit(e);
    }
}
