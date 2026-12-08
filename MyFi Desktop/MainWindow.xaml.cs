using MyFi_Desktop.BluetoothConnectivity;
using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace MyFi_Desktop
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        private static readonly TimeSpan DeviceLostTimeout = TimeSpan.FromSeconds(8);
        private static readonly TimeSpan DismissCooldown = TimeSpan.FromSeconds(15);

        private readonly BluetoothConnectionService _bleService;
        private readonly DispatcherTimer _deviceTimeoutTimer;

        private NearbyDeviceEventArgs? _lastDetectedDevice;
        private DateTimeOffset _dismissedUntil = DateTimeOffset.MinValue;
        private bool _isConnecting;
        private bool _isConnected;

        public MainWindow()
        {
            InitializeComponent();

            _deviceTimeoutTimer = new DispatcherTimer
            {
                Interval = DeviceLostTimeout
            };
            _deviceTimeoutTimer.Tick += DeviceTimeoutTimer_Tick;

            // Start scanning as soon as the desktop app opens
            _bleService = new BluetoothConnectionService();
            _bleService.DeviceDetected += OnBleDeviceDetected;
            _bleService.StartScanning();

            // Initialize the 3D model viewer inside the popup
            Initialize3DViewer();
        }

        private async void Initialize3DViewer()
        {
            // Wait for the WebView2 browser core to initialize
            await ModelWebView.EnsureCoreWebView2Async();
            // Locate the 'Assets' folder in the application output directory
            string assetsFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets");
            // Map "https://app.assets/" to the local Assets folder (bypasses CORS restrictions)
            ModelWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "app.assets",
                assetsFolder,
                CoreWebView2HostResourceAccessKind.Allow
            );
            // Load the viewer page
            ModelWebView.CoreWebView2.Navigate("https://app.assets/viewer.html");
        }

        private void OnBleDeviceDetected(object? sender, NearbyDeviceEventArgs e)
        {
            Dispatcher.InvokeAsync(() =>
            {
                _lastDetectedDevice = e;

                if (_isConnecting || _isConnected)
                {
                    return;
                }

                DeviceNameText.Text = e.DeviceName;
                SignalStrengthText.Text = $"Signal: {e.SignalStrengthDbm} dBm · {DescribeSignal(e.SignalStrengthDbm)}";

                _deviceTimeoutTimer.Stop();
                _deviceTimeoutTimer.Start();

                if (NearbyDeviceOverlay.Visibility != Visibility.Visible)
                {
                    if (DateTimeOffset.UtcNow >= _dismissedUntil)
                    {
                        ShowNearbyPopup();
                    }
                    else
                    {
                        ReopenPopupButton.Visibility = Visibility.Visible;
                    }
                }
            });
        }

        private void DeviceTimeoutTimer_Tick(object? sender, EventArgs e)
        {
            if (_isConnecting || _isConnected)
            {
                _deviceTimeoutTimer.Stop();
                return;
            }

            _deviceTimeoutTimer.Stop();
            _lastDetectedDevice = null;
            NearbyDeviceOverlay.Visibility = Visibility.Collapsed;
            ReopenPopupButton.Visibility = Visibility.Collapsed;
            ResetConnectButton();
        }

        private void ShowNearbyPopup()
        {
            if (!_isConnected)
            {
                ResetConnectButton();
            }
            ReopenPopupButton.Visibility = Visibility.Collapsed;
            NearbyDeviceOverlay.Visibility = Visibility.Visible;
        }

        private void ResetConnectButton()
        {
            _isConnected = false;
            ConnectButton.IsEnabled = true;
            ConnectButton.Content = "Connect Device";
        }

        private static string DescribeSignal(short rssi)
        {
            if (rssi >= -60) return "Very close";
            if (rssi >= -75) return "Nearby";
            return "Weak signal";
        }

        private void DismissButton_Click(object sender, RoutedEventArgs e)
        {
            NearbyDeviceOverlay.Visibility = Visibility.Collapsed;
            _dismissedUntil = DateTimeOffset.UtcNow.Add(DismissCooldown);

            if (_lastDetectedDevice != null)
            {
                ReopenPopupButton.Visibility = Visibility.Visible;
            }
        }

        private void ReopenPopupButton_Click(object sender, RoutedEventArgs e)
        {
            if (_lastDetectedDevice != null)
            {
                ShowNearbyPopup();
            }
        }

        private async void ConnectButton_Click(object sender, RoutedEventArgs e)
        {
            if (_lastDetectedDevice == null || _isConnecting)
            {
                return;
            }

            _isConnecting = true;
            _deviceTimeoutTimer.Stop();
            ConnectButton.IsEnabled = false;
            ConnectButton.Content = "Connecting...";
            SignalStrengthText.Text = "Reading ShareServer URL via BLE GATT...";

            NearbyDeviceEventArgs target = _lastDetectedDevice;
            Debug.WriteLine($"[MyFi] Connecting via GATT to {target.DeviceName} (0x{target.BluetoothAddress:X})");

            var (serverUrl, error) = await _bleService.ReadServerUrlAsync(target.BluetoothAddress);
            _isConnecting = false;

            if (!string.IsNullOrWhiteSpace(serverUrl))
            {
                _isConnected = true;
                ConnectButton.Content = "Connected";
                SignalStrengthText.Text = $"Server URL: {serverUrl}";
                MainStatusTitle.Text = $"Connected to {target.DeviceName}";
                MainStatusSubtitle.Text = $"Server URL: {serverUrl}";
                Debug.WriteLine($"[MyFi] Connected! Server URL: {serverUrl}");
                return;
            }

            string message = error ?? "Server URL is empty. Make sure ShareServer is running on the phone.";
            SignalStrengthText.Text = message;
            ConnectButton.IsEnabled = true;
            ConnectButton.Content = "Retry Connect";
            Debug.WriteLine($"[MyFi] Connection failed: {message}");
        }

        private void ScanToggleButton_Click(object sender, RoutedEventArgs e)
        {
            if (_bleService.IsScanning)
            {
                _bleService.StopScanning();
                _deviceTimeoutTimer.Stop();
                _isConnecting = false;
                _isConnected = false;
                _lastDetectedDevice = null;
                NearbyDeviceOverlay.Visibility = Visibility.Collapsed;
                ReopenPopupButton.Visibility = Visibility.Collapsed;

                ScanStatusText.Text = "Paused";
                ScanStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
                ScanToggleButton.Background = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
                MainStatusTitle.Text = "Scanner paused";
                MainStatusSubtitle.Text = "Click the power button on the bottom-left to resume scanning for nearby devices.";
            }
            else
            {
                _dismissedUntil = DateTimeOffset.MinValue;
                _bleService.StartScanning();

                ScanStatusText.Text = "Scanning";
                ScanStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50));
                ScanToggleButton.Background = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50));
                MainStatusTitle.Text = "Scanning for nearby devices...";
                MainStatusSubtitle.Text = "Keep your Android phone with MyFi nearby. A connection popup will appear automatically.";
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            _deviceTimeoutTimer.Stop();
            _bleService.DeviceDetected -= OnBleDeviceDetected;
            _bleService.StopScanning();
            base.OnClosed(e);
        }
    }
}
