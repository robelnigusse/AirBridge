using System.IO;
using System.Windows;
using AirBridge.Backend.Models;

namespace AirBridge.Desktop;

public partial class ShareTargetDialog : Window
{
    private readonly List<SelectableDeviceOption> _options;
    private bool _suppressScopeToggle;

    public IReadOnlyList<ConnectedDeviceInfo>? SelectedDevices { get; private set; }

    public ShareTargetDialog(IReadOnlyList<string> filePaths, IReadOnlyList<ConnectedDeviceInfo> devices)
    {
        InitializeComponent();

        HeadingText.Text = filePaths.Count == 1
            ? "Share file with…"
            : $"Share {filePaths.Count} files with…";

        FileSummaryText.Text = filePaths.Count == 1
            ? Path.GetFileName(filePaths[0])
            : string.Join(", ", filePaths.Take(3).Select(Path.GetFileName)) +
              (filePaths.Count > 3 ? $" +{filePaths.Count - 3} more" : string.Empty);

        _options = devices.Select(device => new SelectableDeviceOption(device)).ToList();
        DeviceChoices.ItemsSource = _options;
        UpdateConfirmState();
    }

    private void ScopeRadio_Changed(object sender, RoutedEventArgs e)
    {
        if (ConfirmButton is null || _options is null) return;
        if (AllDevicesRadio.IsChecked == true)
        {
            _suppressScopeToggle = true;
            foreach (var option in _options)
            {
                option.IsSelected = false;
            }
            _suppressScopeToggle = false;
        }

        UpdateConfirmState();
    }

    private void DeviceCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressScopeToggle || _options is null) return;

        if (_options.Any(option => option.IsSelected))
        {
            SelectedDevicesRadio.IsChecked = true;
        }

        UpdateConfirmState();
    }

    private void UpdateConfirmState()
    {
        if (ConfirmButton is null) return;
        ConfirmButton.IsEnabled = AllDevicesRadio.IsChecked == true || _options.Any(option => option.IsSelected);
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (AllDevicesRadio.IsChecked == true)
        {
            SelectedDevices = null;
        }
        else
        {
            SelectedDevices = _options
                .Where(option => option.IsSelected)
                .Select(option => option.Device)
                .ToList();
        }

        DialogResult = true;
    }

    private sealed class SelectableDeviceOption : System.ComponentModel.INotifyPropertyChanged
    {
        private bool _isSelected;

        public SelectableDeviceOption(ConnectedDeviceInfo device)
        {
            Device = device;
            Name = device.Name;
            Subtitle = $"{device.IpAddress}  ·  {(device.IsOnline ? "Online" : ConnectedDeviceRowModel.FormatLastSeen(device.LastSeenUtc))}";
            StatusDotBrush = device.IsOnline ? ConnectedDeviceRowModel.OnlineBrush : ConnectedDeviceRowModel.IdleBrush;
        }

        public ConnectedDeviceInfo Device { get; }
        public string Name { get; }
        public string Subtitle { get; }
        public System.Windows.Media.Brush StatusDotBrush { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }
}
