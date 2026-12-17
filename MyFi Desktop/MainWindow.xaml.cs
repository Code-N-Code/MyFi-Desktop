using MyFi_Desktop.BluetoothConnectivity;
using MyFi_Desktop.Models;
using MyFi_Desktop.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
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
        private readonly ShareClientService _shareClient = new();
        private readonly DispatcherTimer _deviceTimeoutTimer;
        private readonly SemaphoreSlim _autoDownloadLock = new(1, 1);

        private NearbyDeviceEventArgs? _lastDetectedDevice;
        private DateTimeOffset _dismissedUntil = DateTimeOffset.MinValue;
        private bool _isConnecting;
        private bool _isConnected;
        private string? _connectedServerUrl;
        private CancellationTokenSource? _connectCts;
        private CancellationTokenSource? _chatPollCts;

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
            _connectCts?.Cancel();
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
            _connectCts?.Cancel();
            _connectCts = new CancellationTokenSource();
            ConnectButton.IsEnabled = false;
            ConnectButton.Content = "Connecting...";
            SignalStrengthText.Text = "Sending connection request...";

            NearbyDeviceEventArgs target = _lastDetectedDevice;
            Debug.WriteLine($"[MyFi] Connecting via GATT to {target.DeviceName} (0x{target.BluetoothAddress:X})");

            Progress<string> statusProgress = new(status => SignalStrengthText.Text = status);
            var (serverUrl, error) = await _bleService.ReadServerUrlAsync(
                target.BluetoothAddress,
                statusProgress,
                _connectCts.Token);
            _isConnecting = false;

            if (!string.IsNullOrWhiteSpace(serverUrl))
            {
                _isConnected = true;
                _connectedServerUrl = serverUrl;
                ConnectButton.Content = "Connected";
                SignalStrengthText.Text = $"Server URL: {serverUrl}";
                MainStatusTitle.Text = $"Connected to {target.DeviceName}";
                MainStatusSubtitle.Text = $"Server URL: {serverUrl}";
                Debug.WriteLine($"[MyFi] Connected! Server URL: {serverUrl}");

                NearbyDeviceOverlay.Visibility = Visibility.Collapsed;
                IdleStatusPanel.Visibility = Visibility.Collapsed;
                SharedFilesPanel.Visibility = Visibility.Visible;
                ConnectedDeviceTitle.Text = target.DeviceName;

                StartChatEventLoop(serverUrl);
                await LoadSharedFilesAsync();
                return;
            }

            string message = error ?? "Server URL is empty. Make sure ShareServer is running on the phone.";
            SignalStrengthText.Text = message;
            ConnectButton.IsEnabled = true;
            ConnectButton.Content = "Retry Connect";
            Debug.WriteLine($"[MyFi] Connection failed: {message}");
        }

        private async Task LoadSharedFilesAsync()
        {
            if (string.IsNullOrWhiteSpace(_connectedServerUrl))
            {
                return;
            }

            RefreshFilesButton.IsEnabled = false;
            ConnectedDeviceSubtitle.Text = $"Fetching files from {_connectedServerUrl}...";

            try
            {
                List<SharedFileItem> files = await _shareClient.GetFilesAsync(_connectedServerUrl);
                SharedFilesList.ItemsSource = files;
                EmptyFilesText.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                ConnectedDeviceSubtitle.Text = $"{files.Count} file(s) · {_connectedServerUrl}";
            }
            catch (Exception ex)
            {
                SharedFilesList.ItemsSource = null;
                EmptyFilesText.Visibility = Visibility.Visible;
                ConnectedDeviceSubtitle.Text = $"Failed to load files: {ex.Message}";
                Debug.WriteLine($"[MyFi] Failed to fetch /api/files: {ex.Message}");
            }
            finally
            {
                RefreshFilesButton.IsEnabled = true;
            }
        }

        private async void RefreshFilesButton_Click(object sender, RoutedEventArgs e)
        {
            await LoadSharedFilesAsync();
        }

        private async void DownloadFileButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_connectedServerUrl) ||
                sender is not Button button ||
                button.Tag is not SharedFileItem file)
            {
                return;
            }

            string downloadsFolder = GetDownloadsFolder();

            button.IsEnabled = false;
            button.Content = "Downloading...";
            DownloadProgressBar.Value = 0;
            DownloadProgressBar.Visibility = Visibility.Visible;
            DownloadStatusText.Text = $"Downloading {file.Name}...";

            Progress<double> progress = new(percent =>
            {
                DownloadProgressBar.Value = percent;
            });

            try
            {
                string savedPath = await _shareClient.DownloadFileAsync(
                    _connectedServerUrl,
                    file,
                    downloadsFolder,
                    progress);

                DownloadStatusText.Text = $"Saved: {savedPath}";
                button.Content = "Downloaded";
            }
            catch (Exception ex)
            {
                DownloadStatusText.Text = $"Download failed for {file.Name}: {ex.Message}";
                button.Content = "Retry";
                Debug.WriteLine($"[MyFi] Download failed: {ex.Message}");
            }
            finally
            {
                button.IsEnabled = true;
                DownloadProgressBar.Visibility = Visibility.Collapsed;
            }
        }

        private void DisconnectButton_Click(object sender, RoutedEventArgs e)
        {
            DisconnectCurrentDevice();
        }

        private void StartChatEventLoop(string serverUrl)
        {
            _chatPollCts?.Cancel();
            _chatPollCts?.Dispose();
            _chatPollCts = new CancellationTokenSource();
            CancellationToken token = _chatPollCts.Token;

            _ = Task.Run(async () =>
            {
                await _shareClient.WatchChatEventsAsync(
                    serverUrl,
                    chatEvent =>
                    {
                        Dispatcher.BeginInvoke(() => OnChatEventReceived(chatEvent));
                    },
                    ex => Debug.WriteLine($"[MyFi] Chat event poll error: {ex.Message}"),
                    token);
            }, token);
        }

        private static string GetDownloadsFolder() => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads",
            "MyFi");

        private void OnChatEventReceived(ChatEventItem chatEvent)
        {
            Debug.WriteLine($"[MyFi] Live event #{chatEvent.Seq} {chatEvent.Type} from {chatEvent.Sender}: {chatEvent.Text}");
            if (string.Equals(chatEvent.Type, "TEXT", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(chatEvent.Sender, "DESKTOP", StringComparison.OrdinalIgnoreCase))
            {
                DownloadStatusText.Text = $"Phone: {chatEvent.Text}";
                return;
            }

            if (string.Equals(chatEvent.Type, "FILE_OFFER", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(chatEvent.Sender, "DESKTOP", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(chatEvent.DownloadPath))
            {
                _ = AutoDownloadOfferedFileAsync(chatEvent);
            }
        }

        private async Task AutoDownloadOfferedFileAsync(ChatEventItem chatEvent)
        {
            string? serverUrl = _connectedServerUrl;
            CancellationToken token = _chatPollCts?.Token ?? CancellationToken.None;
            if (string.IsNullOrWhiteSpace(serverUrl) || token.IsCancellationRequested)
            {
                return;
            }

            try
            {
                await _autoDownloadLock.WaitAsync(token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                if (!_isConnected || !string.Equals(_connectedServerUrl, serverUrl, StringComparison.Ordinal))
                {
                    return;
                }

                DownloadProgressBar.Value = 0;
                DownloadProgressBar.Visibility = Visibility.Visible;
                DownloadStatusText.Text = $"Receiving {chatEvent.FileName}...";

                Progress<double> progress = new(percent => DownloadProgressBar.Value = percent);
                string savedPath = await _shareClient.DownloadFromPathAsync(
                    serverUrl,
                    chatEvent.DownloadPath,
                    chatEvent.FileName,
                    chatEvent.SizeBytes,
                    GetDownloadsFolder(),
                    progress,
                    token);

                DownloadStatusText.Text = $"Received: {savedPath}";
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                DownloadStatusText.Text = $"Receive failed for {chatEvent.FileName}: {ex.Message}";
                Debug.WriteLine($"[MyFi] Auto-download failed: {ex.Message}");
            }
            finally
            {
                DownloadProgressBar.Visibility = Visibility.Collapsed;
                _autoDownloadLock.Release();
            }
        }

        private void DisconnectCurrentDevice()
        {
            _chatPollCts?.Cancel();
            _chatPollCts?.Dispose();
            _chatPollCts = null;
            _isConnected = false;
            _connectedServerUrl = null;
            SharedFilesList.ItemsSource = null;
            EmptyFilesText.Visibility = Visibility.Collapsed;
            SharedFilesPanel.Visibility = Visibility.Collapsed;
            IdleStatusPanel.Visibility = Visibility.Visible;
            DownloadProgressBar.Visibility = Visibility.Collapsed;
            DownloadStatusText.Text = "Files save to Downloads\\MyFi";
            ResetConnectButton();

            if (_bleService.IsScanning)
            {
                MainStatusTitle.Text = "Scanning for nearby devices...";
                MainStatusSubtitle.Text = "Keep your Android phone with MyFi nearby. A connection popup will appear automatically.";
            }
        }

        private void ScanToggleButton_Click(object sender, RoutedEventArgs e)
        {
            if (_bleService.IsScanning)
            {
                _bleService.StopScanning();
                _deviceTimeoutTimer.Stop();
                _isConnecting = false;
                _lastDetectedDevice = null;
                NearbyDeviceOverlay.Visibility = Visibility.Collapsed;
                ReopenPopupButton.Visibility = Visibility.Collapsed;
                DisconnectCurrentDevice();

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
            _connectCts?.Cancel();
            _chatPollCts?.Cancel();
            _deviceTimeoutTimer.Stop();
            _bleService.DeviceDetected -= OnBleDeviceDetected;
            _bleService.StopScanning();
            base.OnClosed(e);
        }
    }
}
