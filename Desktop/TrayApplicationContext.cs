using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using AirBridge.Backend;
using AirBridge.Backend.Models;
using AirBridge.Backend.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using WinForms = System.Windows.Forms;

namespace AirBridge.Desktop;

internal sealed class TrayApplicationContext : IDisposable
{
    public const string ShowSignalName = @"Local\AirBridge.Show";

    private readonly System.Windows.Application _app;
    private readonly WebApplication _server;
    private readonly FileStorageService _storage;
    private readonly Icon _trayIcon;
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly MainWindow _window;
    private readonly EventWaitHandle _showSignal;
    private readonly ManualResetEvent _stopSignal;
    private readonly Thread _signalThread;
    private volatile bool _isExiting;
    private bool _shownTrayHint;
    private bool _serverStopped;
    private bool _disposed;

    public TrayApplicationContext(System.Windows.Application app)
    {
        _app = app;

        var appDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AirBridge");
        var storageRoot = Path.Combine(appDataRoot, "Storage");
        var uploadsRoot = Path.Combine(GetDownloadsFolder(), "AirBridge");
        Directory.CreateDirectory(storageRoot);
        Directory.CreateDirectory(uploadsRoot);

        AppLog.Write($"Starting server on http://0.0.0.0:0 (storage: {storageRoot}, uploads: {uploadsRoot}).");

        var embeddedWwwroot = EmbeddedWwwrootFileProvider.TryCreate(
            typeof(TrayApplicationContext).Assembly,
            "AirBridge.wwwroot.");

        _server = AirBridgeServer.Build(
            args: [],
            urls: ["http://0.0.0.0:0"],
            contentRoot: AppContext.BaseDirectory,
            storageRoot: storageRoot,
            uploadsRoot: uploadsRoot,
            webRootFileProvider: embeddedWwwroot);
        _server.StartAsync().GetAwaiter().GetResult();

        var port = GetBoundHttpPort(_server);
        AppLog.Write($"Server started on port {port}.");

        var services = _server.Services;
        var networkService = services.GetRequiredService<NetworkService>();
        var qrCodeService = services.GetRequiredService<QRCodeService>();
        _storage = services.GetRequiredService<FileStorageService>();
        var accessControl = services.GetRequiredService<AccessControlService>();
        var sharedNotifier = services.GetRequiredService<SharedFilesChangeNotifier>();

        _trayIcon = AppIcon.CreateTrayIcon();
        var windowIcon = AppIcon.CreateWindowIcon();

        _menu = new WinForms.ContextMenuStrip();
        var openItem = new WinForms.ToolStripMenuItem("Open AirBridge", null, (_, _) => ShowWindow())
        {
            Font = new Font(_menu.Font, System.Drawing.FontStyle.Bold),
        };
        _menu.Items.Add(openItem);
        _menu.Items.Add(new WinForms.ToolStripMenuItem("Open uploads folder", null, (_, _) => OpenUploadsFolder()));
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add(new WinForms.ToolStripMenuItem("Quit AirBridge", null, (_, _) => ExitApplication()));

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = "AirBridge — files across the room",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _notifyIcon.DoubleClick += (_, _) => ShowWindow();
        _notifyIcon.BalloonTipClicked += (_, _) => ShowWindow();

        _window = new MainWindow(
            port,
            networkService,
            qrCodeService,
            _storage,
            accessControl,
            sharedNotifier,
            windowIcon);
        _window.Closing += OnWindowClosing;

        _storage.UploadSaved += OnUploadSaved;
        _app.SessionEnding += OnSessionEnding;

        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName);
        _stopSignal = new ManualResetEvent(false);
        _signalThread = new Thread(ListenForShowSignal)
        {
            IsBackground = true,
            Name = "AirBridge show signal",
        };
        _signalThread.Start();

        ShowWindow();
    }

    private void OnUploadSaved(FileItem item)
    {
        if (_isExiting || _disposed) return;

        _app.Dispatcher.BeginInvoke(() =>
        {
            if (_isExiting || _disposed) return;

            var shouldNotify = !_window.IsVisible || !_window.IsActive || _window.WindowState == WindowState.Minimized;
            if (!shouldNotify) return;

            _notifyIcon.ShowBalloonTip(
                3500,
                "File received from phone",
                $"{item.Name} ({FileRowModel.FormatBytes(item.Size)})",
                WinForms.ToolTipIcon.Info);
        });
    }

    private void OnSessionEnding(object? sender, SessionEndingCancelEventArgs e)
    {
        AppLog.Write($"Windows session ending: {e.ReasonSessionEnding}.");
        _isExiting = true;
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        AppLog.Write($"Window closing: exiting={_isExiting}.");
        if (_isExiting) return;

        e.Cancel = true;
        _window.Hide();
        AppLog.Write("Window hidden to tray.");

        if (!_shownTrayHint)
        {
            _shownTrayHint = true;
            _notifyIcon.ShowBalloonTip(
                4000,
                "AirBridge is still running",
                "Your phone can keep sending files. Right-click the tray icon to quit.",
                WinForms.ToolTipIcon.Info);
        }
    }

    private void ShowWindow()
    {
        if (_isExiting || _disposed) return;

        _app.Dispatcher.Invoke(() =>
        {
            if (_window.WindowState == WindowState.Minimized)
            {
                _window.WindowState = WindowState.Normal;
            }

            if (!_window.IsVisible)
            {
                _window.Show();
            }

            _window.Activate();
        });
    }

    private void OpenUploadsFolder()
    {
        if (_isExiting || _disposed) return;
        _app.Dispatcher.Invoke(_window.OpenUploadsFolder);
    }

    private void ExitApplication()
    {
        if (_isExiting) return;

        AppLog.Write("Exit requested from tray menu.");
        _isExiting = true;
        _app.Dispatcher.BeginInvoke(() =>
        {
            _window.CleanupSubscriptions();
            _window.Close();
            _app.Shutdown();
        });
    }

    private void ListenForShowSignal()
    {
        var handles = new WaitHandle[] { _stopSignal, _showSignal };
        while (!_isExiting)
        {
            int index;
            try
            {
                index = WaitHandle.WaitAny(handles);
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            if (index == 0 || _isExiting) return;

            AppLog.Write("Show signal received.");
            try
            {
                _app.Dispatcher.BeginInvoke(ShowWindow);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                return;
            }
        }
    }

    private void StopServer()
    {
        if (_serverStopped) return;
        _serverStopped = true;
        AppLog.Write("Stopping server.");

        try
        {
            Task.Run(async () =>
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await _server.StopAsync(timeout.Token).ConfigureAwait(false);
                }
                catch
                {
                    // Shutdown is best effort.
                }

                try
                {
                    await _server.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                    // Shutdown is best effort.
                }
            }).Wait(TimeSpan.FromSeconds(5));
        }
        catch
        {
            // Shutdown is best effort.
        }

        AppLog.Write("Server stopped.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _isExiting = true;
        AppLog.Write("Disposing application context.");

        _storage.UploadSaved -= OnUploadSaved;
        _app.SessionEnding -= OnSessionEnding;
        _window.CleanupSubscriptions();

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _stopSignal.Set();
        _signalThread.Join(TimeSpan.FromSeconds(1));
        _showSignal.Dispose();
        _stopSignal.Dispose();

        StopServer();
        _trayIcon.Dispose();
        AppLog.Write("Application context disposed.");
    }

    private static int GetBoundHttpPort(WebApplication server)
    {
        var addresses = server.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()?.Addresses;

        if (addresses is not null)
        {
            foreach (var address in addresses)
            {
                var normalized = address
                    .Replace("://+:", "://localhost:", StringComparison.Ordinal)
                    .Replace("://*:", "://localhost:", StringComparison.Ordinal);

                if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri) &&
                    uri.Scheme == Uri.UriSchemeHttp &&
                    uri.Port > 0)
                {
                    return uri.Port;
                }
            }
        }

        throw new InvalidOperationException("AirBridge could not determine the local server port.");
    }

    private static string GetDownloadsFolder()
    {
        var downloadsGuid = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        var hr = SHGetKnownFolderPath(ref downloadsGuid, 0, IntPtr.Zero, out var pathPtr);
        try
        {
            if (hr == 0 && pathPtr != IntPtr.Zero)
            {
                var path = Marshal.PtrToStringUni(pathPtr);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    return path;
                }
            }
        }
        finally
        {
            if (pathPtr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(pathPtr);
            }
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads");
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(
        ref Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr ppszPath);
}
