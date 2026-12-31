using System.Windows;
using MessageBox = System.Windows.MessageBox;

namespace AirBridge.Desktop;

internal static class Program
{
    private const string InstanceMutexName = @"Local\AirBridge.Desktop";

    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(initiallyOwned: true, InstanceMutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            SignalRunningInstance();
            return;
        }

        var app = new System.Windows.Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
        };

        try
        {
            using var host = new TrayApplicationContext(app);
            app.Run();
        }
        catch (Exception ex)
        {
            AppLog.Write($"Fatal startup error: {ex}");
            MessageBox.Show(
                $"AirBridge could not start.\n\n{ex.Message}",
                "AirBridge",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private static void SignalRunningInstance()
    {
        AppLog.Write("Second instance launched; signaling the running instance.");

        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                using var showSignal = EventWaitHandle.OpenExisting(TrayApplicationContext.ShowSignalName);
                showSignal.Set();
                return;
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                Thread.Sleep(100);
            }
        }

        MessageBox.Show(
            "AirBridge is already running. Open it from the notification area.",
            "AirBridge",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }
}
