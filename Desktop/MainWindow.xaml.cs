using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AirBridge.Backend.Services;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Clipboard = System.Windows.Clipboard;
using Color = System.Windows.Media.Color;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using MessageBox = System.Windows.MessageBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace AirBridge.Desktop;

public partial class MainWindow : Window
{
    private static readonly Brush OnlineDotBrush = Freeze(Color.FromRgb(0x1D, 0x7A, 0x55));
    private static readonly Brush OfflineDotBrush = Freeze(Color.FromRgb(0xC9, 0x40, 0x2A));

    private readonly int _port;
    private readonly NetworkService _networkService;
    private readonly QRCodeService _qrCodeService;
    private readonly FileStorageService _storage;
    private readonly AccessControlService _access;
    private readonly SharedFilesChangeNotifier _sharedNotifier;

    private readonly ObservableCollection<FileRowModel> _receivedItems = [];
    private readonly ObservableCollection<FileRowModel> _sharedItems = [];
    private readonly ObservableCollection<ConnectedDeviceRowModel> _deviceItems = [];
    private readonly HashSet<string> _removingIds = new(StringComparer.OrdinalIgnoreCase);

    private readonly DispatcherTimer _networkTimer;
    private readonly DispatcherTimer _copyResetTimer;
    private string _currentPairingUrl = string.Empty;
    private string _lastQrKey = string.Empty;

    public MainWindow(
        int port,
        NetworkService networkService,
        QRCodeService qrCodeService,
        FileStorageService storage,
        AccessControlService access,
        SharedFilesChangeNotifier sharedNotifier,
        ImageSource windowIcon)
    {
        _port = port;
        _networkService = networkService;
        _qrCodeService = qrCodeService;
        _storage = storage;
        _access = access;
        _sharedNotifier = sharedNotifier;

        InitializeComponent();

        Icon = windowIcon;
        PortText.Text = $"Port {_port}";
        ReceivedList.ItemsSource = _receivedItems;
        SharedList.ItemsSource = _sharedItems;
        DevicesList.ItemsSource = _deviceItems;

        ClampToWorkArea();

        _networkTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _networkTimer.Tick += (_, _) =>
        {
            RefreshConnectionState();
            RefreshReceivedList();
            RefreshSharedList();
            RefreshDevicesList();
        };

        _copyResetTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
        _copyResetTimer.Tick += (_, _) =>
        {
            _copyResetTimer.Stop();
            CopyLinkLabel.Text = "Copy pairing link";
        };

        _storage.UploadSaved += OnUploadSaved;
        _sharedNotifier.Changed += OnSharedFilesChanged;
        _access.CredentialsRotated += OnCredentialsRotated;
        _access.DevicesChanged += OnDevicesChanged;

        RefreshConnectionState();
        RefreshReceivedList();
        RefreshSharedList();
        RefreshDevicesList();
        _networkTimer.Start();
    }

    public void CleanupSubscriptions()
    {
        _networkTimer.Stop();
        _copyResetTimer.Stop();
        _storage.UploadSaved -= OnUploadSaved;
        _sharedNotifier.Changed -= OnSharedFilesChanged;
        _access.CredentialsRotated -= OnCredentialsRotated;
        _access.DevicesChanged -= OnDevicesChanged;
    }

    private void ClampToWorkArea()
    {
        var workArea = SystemParameters.WorkArea;
        var maxW = Math.Max(640, workArea.Width - 28);
        var maxH = Math.Max(480, workArea.Height - 28);

        if (Width > maxW)
        {
            MinWidth = Math.Min(MinWidth, maxW);
            Width = maxW;
        }

        if (Height > maxH)
        {
            MinHeight = Math.Min(MinHeight, maxH);
            Height = maxH;
        }
    }

    private void OnUploadSaved(Backend.Models.FileItem _)
    {
        Dispatcher.BeginInvoke(RefreshReceivedList);
    }

    private void OnSharedFilesChanged()
    {
        Dispatcher.BeginInvoke(RefreshSharedList);
    }

    private void OnCredentialsRotated()
    {
        Dispatcher.BeginInvoke(RefreshConnectionState);
    }

    private void OnDevicesChanged()
    {
        Dispatcher.BeginInvoke(RefreshDevicesList);
    }

    private void RefreshDevicesList()
    {
        var devices = _access.ListConnectedDevices();
        _deviceItems.Clear();

        foreach (var device in devices)
        {
            _deviceItems.Add(ConnectedDeviceRowModel.FromInfo(device));
        }

        DevicesCountText.Text = devices.Count.ToString();
        DevicesList.Visibility = devices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DevicesEmptyText.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshConnectionState()
    {
        var ip = _networkService.TryGetLocalIPAddress();
        var credentials = _access.GetCredentials();
        PinText.Text = FileRowModel.FormatPin(credentials.Pin);

        if (string.IsNullOrWhiteSpace(ip))
        {
            _currentPairingUrl = string.Empty;
            _lastQrKey = string.Empty;

            StatusDot.Fill = OfflineDotBrush;
            StatusLabel.Text = "No network";
            StatusDivider.Visibility = Visibility.Collapsed;
            StatusIpText.Visibility = Visibility.Collapsed;

            QrImage.Source = null;
            QrImage.Visibility = Visibility.Collapsed;
            NoNetworkPanel.Visibility = Visibility.Visible;
            AddressSection.Visibility = Visibility.Collapsed;
            return;
        }

        var baseUrl = _port == 80 ? $"http://{ip}" : $"http://{ip}:{_port}";
        _currentPairingUrl = $"{baseUrl}/?token={Uri.EscapeDataString(credentials.Token)}";

        StatusDot.Fill = OnlineDotBrush;
        StatusLabel.Text = "Online";
        StatusDivider.Visibility = Visibility.Visible;
        StatusIpText.Visibility = Visibility.Visible;
        StatusIpText.Text = ip;

        AddressTextBox.Text = baseUrl;
        AddressSection.Visibility = Visibility.Visible;
        NoNetworkPanel.Visibility = Visibility.Collapsed;
        QrImage.Visibility = Visibility.Visible;

        var qrKey = $"{_currentPairingUrl}";
        if (!string.Equals(qrKey, _lastQrKey, StringComparison.Ordinal))
        {
            _lastQrKey = qrKey;
            QrImage.Source = CreateQrBitmap(_currentPairingUrl);
        }
    }

    private BitmapImage CreateQrBitmap(string url)
    {
        var pngBytes = _qrCodeService.GenerateQRCode(url);
        using var stream = new MemoryStream(pngBytes);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void RefreshReceivedList()
    {
        var files = _storage.ListUploads();
        _receivedItems.Clear();

        long totalBytes = 0;
        foreach (var file in files)
        {
            totalBytes += file.Size;
            _receivedItems.Add(FileRowModel.ForReceived(file.Name, file.Size, file.LastWriteUtc, file.FullPath));
        }

        ReceivedEmptyState.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ReceivedList.Visibility = files.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ReceivedSummaryText.Text = files.Count == 0
            ? "Files sent from your phone appear here."
            : $"{files.Count} {(files.Count == 1 ? "file" : "files")}  ·  {FileRowModel.FormatBytes(totalBytes)}";
    }

    private void RefreshSharedList()
    {
        var files = _storage.ListDesktopSharedFiles();
        _sharedItems.Clear();

        long totalBytes = 0;
        var availableCount = 0;
        var missingCount = 0;

        foreach (var file in files)
        {
            if (file.IsMissing)
            {
                missingCount += 1;
            }
            else
            {
                availableCount += 1;
                totalBytes += file.Size;
            }

            _sharedItems.Add(FileRowModel.ForShared(
                file.Id,
                file.Name,
                file.Size,
                file.FullPath,
                file.IsLinked,
                file.IsMissing,
                file.IsTargeted,
                file.TargetLabel));
        }

        SharedEmptyState.Visibility = _sharedItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SharedList.Visibility = _sharedItems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_sharedItems.Count == 0)
        {
            SharedSummaryText.Text = "Drop files here — shared directly without copying.";
        }
        else if (missingCount > 0)
        {
            SharedSummaryText.Text = $"{availableCount} ready ({FileRowModel.FormatBytes(totalBytes)})  ·  {missingCount} missing";
        }
        else
        {
            SharedSummaryText.Text = $"{availableCount} {(availableCount == 1 ? "file" : "files")}  ·  {FileRowModel.FormatBytes(totalBytes)} ready for your phone";
        }
    }

    private void AddSharedPaths(string[] paths)
    {
        var filePaths = paths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (filePaths.Length == 0)
        {
            if (paths.Any(Directory.Exists))
            {
                ShowSharedError("Folders aren't supported yet — select individual files instead.");
            }
            return;
        }

        ClearSharedError();

        IReadOnlyList<Backend.Models.ConnectedDeviceInfo>? targetDevices = null;
        var connected = _access.ListConnectedDevices();
        if (connected.Count > 1)
        {
            var picker = new ShareTargetDialog(filePaths, connected) { Owner = this };
            if (picker.ShowDialog() != true)
            {
                return;
            }

            targetDevices = picker.SelectedDevices;
        }

        string? firstError = null;
        var addedAny = false;

        foreach (var path in filePaths)
        {
            try
            {
                _storage.AddSharedFileLink(path, targetDevices);
                addedAny = true;
            }
            catch (Exception ex)
            {
                firstError ??= $"Couldn't share {Path.GetFileName(path)}: {ex.Message}";
            }
        }

        if (addedAny)
        {
            // Notify all connected phones so any re-targeted file immediately updates visibility on every phone.
            _sharedNotifier.NotifyChanged();
        }
        else
        {
            RefreshSharedList();
        }

        if (firstError is not null)
        {
            ShowSharedError(firstError);
        }
    }

    private void OpenUploadsFolder_Click(object sender, RoutedEventArgs e)
    {
        OpenUploadsFolder();
    }

    public void OpenUploadsFolder()
    {
        try
        {
            Directory.CreateDirectory(_storage.UploadsDirectory);
            Process.Start(new ProcessStartInfo(_storage.UploadsDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowReceivedError($"Couldn't open uploads folder: {ex.Message}");
        }
    }

    private void RefreshNetwork_Click(object sender, RoutedEventArgs e)
    {
        RefreshConnectionState();
    }

    private void RefreshReceived_Click(object sender, RoutedEventArgs e)
    {
        ClearReceivedError();
        RefreshReceivedList();
    }

    private void CopyLink_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentPairingUrl)) return;

        try
        {
            Clipboard.SetText(_currentPairingUrl);
            CopyLinkLabel.Text = "Copied";
            _copyResetTimer.Stop();
            _copyResetTimer.Start();
        }
        catch
        {
            CopyLinkLabel.Text = "Copy failed";
            _copyResetTimer.Stop();
            _copyResetTimer.Start();
        }
    }

    private void ResetCode_Click(object sender, RoutedEventArgs e)
    {
        _access.RotateCredentials();
    }

    private void DisconnectDevice_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not ConnectedDeviceRowModel row) return;
        _access.RevokeDevice(row.DeviceId);
    }

    private void OpenReceivedFile_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not FileRowModel row) return;
        ClearReceivedError();

        if (!File.Exists(row.FullPath))
        {
            RefreshReceivedList();
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(row.FullPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowReceivedError($"Couldn't open {row.Name}: {ex.Message}");
        }
    }

    private void RevealFile_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not FileRowModel row) return;

        try
        {
            if (File.Exists(row.FullPath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{row.FullPath}\"")
                {
                    UseShellExecute = true,
                });
            }
            else
            {
                RefreshReceivedList();
                RefreshSharedList();
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"Failed to reveal file {row.FullPath}: {ex.Message}");
        }
    }

    private void DeleteReceivedFile_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not FileRowModel row) return;
        ClearReceivedError();

        var answer = MessageBox.Show(
            this,
            $"Delete \"{row.Name}\" from this PC?\n\nThis removes the file from your AirBridge uploads folder.",
            "Delete received file",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes) return;

        var result = _storage.DeleteUpload(row.Name);
        if (result == DeleteFileResult.InUse)
        {
            ShowReceivedError($"\"{row.Name}\" is currently open in another app. Close it and try again.");
            return;
        }

        RefreshReceivedList();
    }

    private void AddSharedFiles_Click(object sender, RoutedEventArgs e)
    {
        PromptAddSharedFiles();
    }

    private void SharedEmptyState_Click(object sender, MouseButtonEventArgs e)
    {
        PromptAddSharedFiles();
    }

    private void PromptAddSharedFiles()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Share files with your phone",
            Multiselect = true,
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(this) == true && dialog.FileNames.Length > 0)
        {
            AddSharedPaths(dialog.FileNames);
        }
    }

    private void RemoveSharedFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not FileRowModel row) return;
        if (!_removingIds.Add(row.Id)) return;

        ClearSharedError();
        button.IsEnabled = false;

        try
        {
            var result = _storage.DeleteSharedFile(row.Id);
            if (result == DeleteFileResult.InUse)
            {
                ShowSharedError($"\"{row.Name}\" is currently being downloaded. Try again in a moment.");
                return;
            }

            if (result == DeleteFileResult.Deleted)
            {
                _sharedNotifier.NotifyChanged();
            }
            else
            {
                RefreshSharedList();
            }
        }
        finally
        {
            _removingIds.Remove(row.Id);
            button.IsEnabled = true;
        }
    }

    private void SharedCard_PreviewDragEnter(object sender, DragEventArgs e)
    {
        if (!IsFileDrop(e)) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        DropOverlay.Visibility = Visibility.Visible;
    }

    private void SharedCard_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (!IsFileDrop(e)) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void SharedCard_PreviewDragLeave(object sender, DragEventArgs e)
    {
        var pos = e.GetPosition(SharedCard);
        var inside = pos.X > 0 && pos.Y > 0 && pos.X < SharedCard.ActualWidth && pos.Y < SharedCard.ActualHeight;
        if (!inside)
        {
            DropOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void SharedCard_PreviewDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (!IsFileDrop(e)) return;
        e.Handled = true;

        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            AddSharedPaths(paths);
        }
    }

    private static bool IsFileDrop(DragEventArgs e)
    {
        return e.Data.GetDataPresent(DataFormats.FileDrop);
    }

    private void ShowReceivedError(string message)
    {
        ReceivedErrorText.Text = message;
        ReceivedErrorText.Visibility = Visibility.Visible;
    }

    private void ClearReceivedError()
    {
        ReceivedErrorText.Text = string.Empty;
        ReceivedErrorText.Visibility = Visibility.Collapsed;
    }

    private void ShowSharedError(string message)
    {
        SharedErrorText.Text = message;
        SharedErrorText.Visibility = Visibility.Visible;
    }

    private void ClearSharedError()
    {
        SharedErrorText.Text = string.Empty;
        SharedErrorText.Visibility = Visibility.Collapsed;
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
