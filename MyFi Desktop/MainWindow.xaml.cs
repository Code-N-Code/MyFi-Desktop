using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using MyFi_Desktop.BluetoothConnectivity;
using MyFi_Desktop.Models;
using MyFi_Desktop.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace MyFi_Desktop
{
    public partial class MainWindow : Window
    {
        private static readonly TimeSpan DeviceLostTimeout = TimeSpan.FromSeconds(8);
        private static readonly TimeSpan DismissCooldown = TimeSpan.FromSeconds(15);

        private enum WorkspaceScreen
        {
            Home,
            Chat,
            Settings
        }

        private readonly BluetoothConnectionService _bleService;
        private readonly ShareClientService _shareClient = new();
        private readonly DesktopStorageService _storage = new();
        private readonly DispatcherTimer _deviceTimeoutTimer;
        private readonly SemaphoreSlim _autoDownloadLock = new(1, 1);
        private readonly SemaphoreSlim _uploadLock = new(1, 1);

        private readonly ObservableCollection<PairedPhoneViewItem> _pairedPhones = new();
        private readonly ObservableCollection<ChatTimelineItem> _visibleChatItems = new();
        private readonly List<ChatTimelineItem> _activePeerItems = new();
        private readonly Dictionary<string, ActiveTransferEntry> _activeTransfers = new(StringComparer.Ordinal);

        private sealed class ActiveTransferEntry
        {
            public ChatTimelineItem Card { get; }
            public CancellationTokenSource Cts { get; }
            public bool CancelledLocally { get; set; }
            public bool CancelledByPhone { get; set; }

            public ActiveTransferEntry(ChatTimelineItem card, CancellationTokenSource cts)
            {
                Card = card;
                Cts = cts;
            }
        }

        private DesktopSettings _settings;
        private WorkspaceScreen _currentScreen = WorkspaceScreen.Home;
        private NearbyDeviceEventArgs? _lastDetectedDevice;
        private DateTimeOffset _dismissedUntil = DateTimeOffset.MinValue;
        private bool _isConnecting;
        private bool _isConnected;
        private string? _connectedPeerName;
        private string? _connectedServerUrl;
        private string? _chatPeerName;
        private DeviceStatus? _currentDeviceStatus;
        private string _activeFilter = "All";
        private CancellationTokenSource? _connectCts;
        private CancellationTokenSource? _chatPollCts;

        public MainWindow()
        {
            InitializeComponent();

            _settings = _storage.GetSettings();
            PairedPhonesList.ItemsSource = _pairedPhones;
            HomePairedDevicesList.ItemsSource = _pairedPhones;
            ChatTimelineList.ItemsSource = _visibleChatItems;

            _deviceTimeoutTimer = new DispatcherTimer { Interval = DeviceLostTimeout };
            _deviceTimeoutTimer.Tick += DeviceTimeoutTimer_Tick;

            _bleService = new BluetoothConnectionService();
            _bleService.DeviceDetected += OnBleDeviceDetected;
            _bleService.StartScanning();

            RefreshSettingsUi();
            RefreshPairedPhonesList();
            RefreshTodayAndStorageUi();
            ShowScreen(WorkspaceScreen.Home);
            Initialize3DViewer();
            TryApplyStartupPreviewArg();
        }

        private void TryApplyStartupPreviewArg()
        {
            string[] args = Environment.GetCommandLineArgs();
            if (args.Any(a => string.Equals(a, "--preview-mobile", StringComparison.OrdinalIgnoreCase)))
            {
                _isConnected = true;
                _connectedPeerName = "Waqar's S25 Ultra";
                _connectedServerUrl = "http://10.34.214.170:8080";
                _chatPeerName = _connectedPeerName;
                _currentDeviceStatus = new DeviceStatus
                {
                    DeviceKind = DeviceKind.Mobile,
                    Platform = DevicePlatform.Android,
                    DeviceModel = "Samsung Galaxy S25 Ultra",
                    BatteryPercent = 84,
                    IsCharging = true,
                    FreeStorageBytes = 64L * 1024 * 1024 * 1024,
                    TotalStorageBytes = 256L * 1024 * 1024 * 1024,
                    RingerMode = RingerMode.Vibrate
                };
                LoadPeerTimeline(_chatPeerName);
                ShowScreen(WorkspaceScreen.Chat);
            }
            else if (args.Any(a => string.Equals(a, "--preview-laptop", StringComparison.OrdinalIgnoreCase)))
            {
                _isConnected = true;
                _connectedPeerName = "Danis's Laptop";
                _connectedServerUrl = "http://192.168.1.42:8080";
                _chatPeerName = _connectedPeerName;
                _currentDeviceStatus = new DeviceStatus
                {
                    DeviceKind = DeviceKind.Laptop,
                    Platform = DevicePlatform.Windows,
                    DeviceModel = "Dell XPS 15",
                    BatteryPercent = 92,
                    IsCharging = true,
                    FreeStorageBytes = 182L * 1024 * 1024 * 1024,
                    TotalStorageBytes = 512L * 1024 * 1024 * 1024,
                    RingerMode = RingerMode.Unknown
                };
                LoadPeerTimeline(_chatPeerName);
                ShowScreen(WorkspaceScreen.Chat);
            }
        }

        private async void Initialize3DViewer()
        {
            try
            {
                await ModelWebView.EnsureCoreWebView2Async();
                string assetsFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets");
                ModelWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "app.assets",
                    assetsFolder,
                    CoreWebView2HostResourceAccessKind.Allow);
                ModelWebView.CoreWebView2.Navigate("https://app.assets/viewer.html");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[MyFi] WebView2 init failed: {ex.Message}");
                ModelWebView.Visibility = Visibility.Collapsed;
                ModelFallbackIcon.Visibility = Visibility.Visible;
            }
        }

        #region Navigation & Settings

        private void NavHomeButton_Click(object sender, RoutedEventArgs e)
        {
            ShowScreen(WorkspaceScreen.Home);
        }

        private void HomeOpenActiveChat_Click(object sender, RoutedEventArgs e)
        {
            if (_isConnected && !string.IsNullOrWhiteSpace(_connectedPeerName))
            {
                OpenChatForPeer(_connectedPeerName);
            }
        }

        private void NavSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            RefreshSettingsUi();
            SettingsSavedNotice.Visibility = Visibility.Collapsed;
            ShowScreen(WorkspaceScreen.Settings);
        }

        private void ShowScreen(WorkspaceScreen screen)
        {
            _currentScreen = screen;

            HomeView.Visibility = screen == WorkspaceScreen.Home ? Visibility.Visible : Visibility.Collapsed;
            ChatView.Visibility = screen == WorkspaceScreen.Chat ? Visibility.Visible : Visibility.Collapsed;
            SettingsView.Visibility = screen == WorkspaceScreen.Settings ? Visibility.Visible : Visibility.Collapsed;

            bool homeActive = screen == WorkspaceScreen.Home;
            NavHomeButton.Background = new SolidColorBrush(homeActive ? Color.FromRgb(0xF3, 0xF4, 0xF6) : Colors.Transparent);
            NavHomeIndicator.Visibility = homeActive ? Visibility.Visible : Visibility.Hidden;
            NavHomeText.Foreground = new SolidColorBrush(homeActive ? Color.FromRgb(0x11, 0x18, 0x27) : Color.FromRgb(0x4B, 0x55, 0x63));
            NavHomeText.FontWeight = homeActive ? FontWeights.SemiBold : FontWeights.Medium;

            bool settingsActive = screen == WorkspaceScreen.Settings;
            NavSettingsButton.Background = new SolidColorBrush(settingsActive ? Color.FromRgb(0xF3, 0xF4, 0xF6) : Colors.Transparent);
            NavSettingsIndicator.Visibility = settingsActive ? Visibility.Visible : Visibility.Hidden;
            NavSettingsText.Foreground = new SolidColorBrush(settingsActive ? Color.FromRgb(0x11, 0x18, 0x27) : Color.FromRgb(0x4B, 0x55, 0x63));
            NavSettingsText.FontWeight = settingsActive ? FontWeights.SemiBold : FontWeights.Medium;

            RefreshPairedPhonesList();
            UpdateUiState();
        }

        private void RefreshSettingsUi()
        {
            SettingsDesktopNameBox.Text = _settings.DesktopName;
            SettingsSaveFolderBox.Text = _settings.SaveFolder;
            SettingsAutoDownloadCheck.IsChecked = _settings.AutoDownloadOfferedFiles;
        }

        private void BrowseSettingsFolderButton_Click(object sender, RoutedEventArgs e)
        {
            string? picked = PickFolderPath(_settings.SaveFolder);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                SettingsSaveFolderBox.Text = picked;
            }
        }

        private void ChangeSaveFolderButton_Click(object sender, RoutedEventArgs e)
        {
            string? picked = PickFolderPath(_settings.SaveFolder);
            if (string.IsNullOrWhiteSpace(picked))
            {
                return;
            }

            _settings.SaveFolder = picked;
            _storage.SaveSettings(_settings);
            RefreshSettingsUi();
            RefreshTodayAndStorageUi();
        }

        private void SaveSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            _settings.DesktopName = string.IsNullOrWhiteSpace(SettingsDesktopNameBox.Text)
                ? Environment.MachineName
                : SettingsDesktopNameBox.Text.Trim();
            _settings.SaveFolder = string.IsNullOrWhiteSpace(SettingsSaveFolderBox.Text)
                ? new DesktopSettings().SaveFolder
                : SettingsSaveFolderBox.Text.Trim();
            _settings.AutoDownloadOfferedFiles = SettingsAutoDownloadCheck.IsChecked == true;

            _storage.SaveSettings(_settings);
            RefreshTodayAndStorageUi();
            SettingsSavedNotice.Visibility = Visibility.Visible;
        }

        private void ClearHistoryButton_Click(object sender, RoutedEventArgs e)
        {
            MessageBoxResult confirm = MessageBox.Show(
                "Clear all saved desktop chat messages and transfer records?",
                "Clear Chat History",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            _storage.ClearHistory();
            _activePeerItems.Clear();
            ApplyChatFilter();
            RefreshTodayAndStorageUi();
        }

        private static string? PickFolderPath(string initialDir)
        {
            OpenFolderDialog dialog = new()
            {
                Title = "Select Folder",
                InitialDirectory = Directory.Exists(initialDir)
                    ? initialDir
                    : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };
            return dialog.ShowDialog() == true ? dialog.FolderName : null;
        }

        #endregion

        #region BLE Discovery & Connection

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
            Progress<string> statusProgress = new(status => SignalStrengthText.Text = status);
            var (serverUrl, error) = await _bleService.ReadServerUrlAsync(
                target.BluetoothAddress,
                statusProgress,
                _connectCts.Token,
                _settings.DesktopName);
            _isConnecting = false;

            if (!string.IsNullOrWhiteSpace(serverUrl))
            {
                NearbyDeviceOverlay.Visibility = Visibility.Collapsed;
                EstablishConnection(target.DeviceName, serverUrl);
                return;
            }

            SignalStrengthText.Text = error ?? "Server URL is empty. Make sure MyFi is online on your phone.";
            ConnectButton.IsEnabled = true;
            ConnectButton.Content = "Retry Connect";
        }

        private async void ManualConnectButton_Click(object sender, RoutedEventArgs e)
        {
            await TryManualConnectAsync();
        }

        private async void ManualUrlBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                await TryManualConnectAsync();
            }
        }

        private void ManualUrlBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ManualUrlPlaceholder.Visibility = string.IsNullOrEmpty(ManualUrlBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private async Task TryManualConnectAsync()
        {
            string raw = ManualUrlBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            if (!raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                && !raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                raw = "http://" + raw;
            }

            if (!Uri.TryCreate(raw, UriKind.Absolute, out Uri? uri))
            {
                MainStatusSubtitle.Text = "Enter a valid URL like http://192.168.1.42:8080";
                return;
            }

            string normalizedUrl = uri.GetLeftPart(UriPartial.Authority);
            ManualConnectButton.IsEnabled = false;
            ManualConnectButton.Content = "Connecting...";

            try
            {
                bool ok = await _shareClient.ProbeServerAsync(normalizedUrl);
                if (!ok)
                {
                    MainStatusSubtitle.Text = $"Could not reach MyFi at {normalizedUrl}.";
                    return;
                }

                string peerName = $"Phone ({uri.Host})";
                EstablishConnection(peerName, normalizedUrl);
                ManualUrlBox.Text = string.Empty;
            }
            catch (Exception ex)
            {
                MainStatusSubtitle.Text = $"Connection failed: {ex.Message}";
            }
            finally
            {
                ManualConnectButton.IsEnabled = true;
                ManualConnectButton.Content = "Connect";
            }
        }

        private async void ReconnectButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_chatPeerName))
            {
                return;
            }

            PairedDeviceRecord? device = _storage.GetPairedDevices()
                .FirstOrDefault(d => string.Equals(d.Name, _chatPeerName, StringComparison.OrdinalIgnoreCase));
            if (device == null || string.IsNullOrWhiteSpace(device.LastServerUrl))
            {
                return;
            }

            ReconnectButton.IsEnabled = false;
            ReconnectButton.Content = "Connecting...";
            try
            {
                bool ok = await _shareClient.ProbeServerAsync(device.LastServerUrl);
                if (ok)
                {
                    EstablishConnection(device.Name, device.LastServerUrl);
                }
                else
                {
                    ActiveDeviceSubtitle.Text = $"Offline · Could not reach {device.LastServerUrl}";
                }
            }
            catch
            {
                ActiveDeviceSubtitle.Text = $"Offline · Could not reach {device.LastServerUrl}";
            }
            finally
            {
                ReconnectButton.IsEnabled = true;
                ReconnectButton.Content = "Reconnect";
            }
        }

        private void EstablishConnection(string deviceName, string serverUrl)
        {
            _isConnected = true;
            _connectedPeerName = deviceName;
            _connectedServerUrl = serverUrl.TrimEnd('/');

            _storage.UpsertPairedDevice(deviceName, _connectedServerUrl);
            OpenChatForPeer(deviceName);
            StartChatEventLoop(_connectedServerUrl);
        }

        private void DisconnectButton_Click(object sender, RoutedEventArgs e)
        {
            DisconnectCurrentDevice();
        }

        private void DisconnectCurrentDevice()
        {
            foreach (ActiveTransferEntry entry in _activeTransfers.Values)
            {
                entry.Cts.Cancel();
            }
            _activeTransfers.Clear();

            _chatPollCts?.Cancel();
            _chatPollCts?.Dispose();
            _chatPollCts = null;
            _isConnected = false;
            _connectedPeerName = null;
            _connectedServerUrl = null;
            _currentDeviceStatus = null;

            BrowsePhoneOverlay.Visibility = Visibility.Collapsed;
            ResetConnectButton();
            RefreshPairedPhonesList();
            UpdateUiState();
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

                ScanToggleButton.Background = new SolidColorBrush(Color.FromRgb(0xF3, 0xF4, 0xF6));
                ScanToggleButton.Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
                ScanStatusText.Text = "Paused";
                ScanSubStatusText.Text = "Click power to scan";
                MainStatusTitle.Text = "Scanner paused";
                MainStatusSubtitle.Text = "Click the power button on the bottom-left to scan for nearby phones, or connect by URL below.";
            }
            else
            {
                _dismissedUntil = DateTimeOffset.MinValue;
                _bleService.StartScanning();

                ScanToggleButton.Background = new SolidColorBrush(Color.FromRgb(0xDC, 0xFC, 0xE7));
                ScanToggleButton.Foreground = new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D));
                ScanStatusText.Text = "Scanning";
                ScanSubStatusText.Text = "BLE discovery on";
                MainStatusTitle.Text = "Scanning for nearby devices...";
                MainStatusSubtitle.Text = "Keep MyFi open on your Android phone for automatic pairing.";
            }
            UpdateUiState();
        }

        #endregion

        #region Paired Phones, Chat Feed & Live Events

        private void PairedPhoneButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.Tag is not PairedPhoneViewItem item)
            {
                return;
            }

            OpenChatForPeer(item.Name);
        }

        private void OpenChatForPeer(string peerName)
        {
            _chatPeerName = peerName;
            LoadPeerTimeline(peerName);
            ShowScreen(WorkspaceScreen.Chat);
        }

        private void RefreshPairedPhonesList()
        {
            List<PairedDeviceRecord> stored = _storage.GetPairedDevices();
            _pairedPhones.Clear();
            foreach (PairedDeviceRecord device in stored)
            {
                bool connected = _isConnected
                    && string.Equals(device.Name, _connectedPeerName, StringComparison.OrdinalIgnoreCase);
                bool selected = _currentScreen == WorkspaceScreen.Chat
                    && string.Equals(device.Name, _chatPeerName, StringComparison.OrdinalIgnoreCase);
                _pairedPhones.Add(new PairedPhoneViewItem
                {
                    Name = device.Name,
                    LastServerUrl = device.LastServerUrl,
                    IsConnected = connected,
                    IsSelected = selected
                });
            }

            bool empty = _pairedPhones.Count == 0;
            NoPairedPhonesText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            HomeNoDevicesText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        }

        private void LoadPeerTimeline(string peerName)
        {
            _activePeerItems.Clear();
            foreach (ChatTimelineRecord record in _storage.GetRecordsForPeer(peerName))
            {
                bool outgoing = string.Equals(record.Direction, "Sent", StringComparison.OrdinalIgnoreCase);
                bool isText = string.Equals(record.Kind, "Text", StringComparison.OrdinalIgnoreCase);
                _activePeerItems.Add(new ChatTimelineItem
                {
                    Id = record.Id,
                    PeerName = record.PeerName,
                    IsOutgoing = outgoing,
                    IsText = isText,
                    Title = record.Title,
                    SizeBytes = record.SizeBytes,
                    LocalPath = record.LocalPath,
                    StatusText = record.StatusText,
                    TimestampUtc = record.TimestampUtc,
                    DateSection = ChatTimelineItem.FormatSection(record.TimestampUtc),
                    IsInProgress = false,
                    Progress = 100
                });
            }

            ApplyChatFilter();
            ScrollChatToBottom();
        }

        private void SearchChatBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            SearchPlaceholderText.Visibility = string.IsNullOrEmpty(SearchChatBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
            ApplyChatFilter();
        }

        private void FilterChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.Tag is not string filter)
            {
                return;
            }

            _activeFilter = filter;
            UpdateFilterPillStyles();
            ApplyChatFilter();
        }

        private void UpdateFilterPillStyles()
        {
            SetFilterButtonStyle(FilterAllButton, _activeFilter == "All");
            SetFilterButtonStyle(FilterFilesButton, _activeFilter == "Files");
            SetFilterButtonStyle(FilterTextButton, _activeFilter == "Text");
        }

        private static void SetFilterButtonStyle(Button button, bool active)
        {
            button.Background = new SolidColorBrush(active ? Colors.White : Colors.Transparent);
            button.Foreground = new SolidColorBrush(active
                ? Color.FromRgb(0x11, 0x18, 0x27)
                : Color.FromRgb(0x6B, 0x72, 0x80));
            button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium;
        }

        private void ApplyChatFilter()
        {
            string query = SearchChatBox.Text?.Trim() ?? string.Empty;
            _visibleChatItems.Clear();

            string? lastSection = null;
            foreach (ChatTimelineItem item in _activePeerItems)
            {
                if (_activeFilter == "Files" && !item.IsFile) continue;
                if (_activeFilter == "Text" && !item.IsText) continue;
                if (!string.IsNullOrEmpty(query)
                    && !item.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                item.ShowDateHeader = !string.Equals(item.DateSection, lastSection, StringComparison.Ordinal);
                lastSection = item.DateSection;
                _visibleChatItems.Add(item);
            }

            bool showTimeline = _currentScreen == WorkspaceScreen.Chat && !string.IsNullOrWhiteSpace(_chatPeerName);
            EmptyChatHintText.Visibility = showTimeline && _visibleChatItems.Count == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void UpdateUiState()
        {
            HomeScanDot.Fill = new SolidColorBrush(_bleService.IsScanning
                ? Color.FromRgb(0x22, 0xC5, 0x5E)
                : Color.FromRgb(0x9C, 0xA3, 0xAF));
            HomeScanBadgeText.Text = _bleService.IsScanning ? "BLE Scanning Active" : "Scanner Paused";

            if (_isConnected && !string.IsNullOrWhiteSpace(_connectedPeerName))
            {
                HomeConnectedBanner.Visibility = Visibility.Visible;
                HomeConnectedTitle.Text = $"Connected to {_connectedPeerName}";
                HomeConnectedSubtitle.Text = $"{(_connectedServerUrl ?? "").Replace("http://", "")} · Wi-Fi";
            }
            else
            {
                HomeConnectedBanner.Visibility = Visibility.Collapsed;
            }

            bool viewingConnectedPeer = _isConnected
                && !string.IsNullOrWhiteSpace(_chatPeerName)
                && string.Equals(_chatPeerName, _connectedPeerName, StringComparison.OrdinalIgnoreCase);

            ChatComposerBar.Visibility = viewingConnectedPeer ? Visibility.Visible : Visibility.Collapsed;
            ChatOfflineBanner.Visibility = viewingConnectedPeer ? Visibility.Collapsed : Visibility.Visible;
            DropZoneCard.IsEnabled = viewingConnectedPeer;
            DropZoneCard.Opacity = viewingConnectedPeer ? 1.0 : 0.65;

            if (viewingConnectedPeer && !string.IsNullOrWhiteSpace(_chatPeerName))
            {
                ActiveDeviceTitle.Text = _chatPeerName;
                ActiveDeviceDot.Fill = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
                ActiveDeviceSubtitle.Text = "Connected · Wi-Fi";
                BrowsePhoneButton.Visibility = Visibility.Visible;
                ReconnectButton.Visibility = Visibility.Collapsed;
                DisconnectButton.Visibility = Visibility.Visible;

                UtilityConnectionStateText.Text = $"Connected to {_chatPeerName}";
                UtilityIpText.Text = (_connectedServerUrl ?? "").Replace("http://", "");

                ApplyDevicePreview(_currentDeviceStatus ?? DeviceStatus.CreatePlaceholder(DeviceKind.Mobile, _chatPeerName));
            }
            else if (!string.IsNullOrWhiteSpace(_chatPeerName))
            {
                PairedDeviceRecord? paired = _storage.GetPairedDevices()
                    .FirstOrDefault(d => string.Equals(d.Name, _chatPeerName, StringComparison.OrdinalIgnoreCase));
                bool hasSavedUrl = paired != null && !string.IsNullOrWhiteSpace(paired.LastServerUrl);

                ActiveDeviceTitle.Text = _chatPeerName;
                ActiveDeviceDot.Fill = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
                ActiveDeviceSubtitle.Text = "Offline · Saved History";
                BrowsePhoneButton.Visibility = Visibility.Collapsed;
                ReconnectButton.Visibility = !_isConnected && hasSavedUrl ? Visibility.Visible : Visibility.Collapsed;
                DisconnectButton.Visibility = Visibility.Collapsed;

                UtilityConnectionStateText.Text = $"{_chatPeerName} (Offline)";
                UtilityIpText.Text = "Not connected";

                ApplyDevicePreview(DeviceStatus.CreatePlaceholder(DeviceKind.Mobile, _chatPeerName));
            }
        }

        private void ApplyDevicePreview(DeviceStatus status)
        {
            bool showLaptop = status.IsLaptop;
            MobilePreviewContainer.Visibility = showLaptop ? Visibility.Collapsed : Visibility.Visible;
            LaptopPreviewContainer.Visibility = showLaptop ? Visibility.Visible : Visibility.Collapsed;

            string model = string.IsNullOrWhiteSpace(status.DeviceModel)
                ? (showLaptop ? "Connected Laptop" : "Connected Phone")
                : status.DeviceModel;

            if (showLaptop)
            {
                LaptopPreviewModelText.Text = model;
                LaptopPreviewPlatformText.Text = $"{status.PlatformLabel} · {(_isConnected ? "Connected" : "Offline")}";
                LaptopPreviewBatteryText.Text = status.BatteryChipText;
                LaptopPreviewStorageText.Text = status.HasStorage ? status.StorageSummary : "Waiting for device info";
                LaptopPreviewStorageBar.Value = status.StorageUsedPercent;
                LaptopBatteryChipText.Text = status.BatteryChipText;
                LaptopStorageChipText.Text = status.StorageFreeShort;
            }
            else
            {
                MobilePreviewTimeText.Text = DateTime.Now.ToString("h:mm");
                MobilePreviewBatteryText.Text = status.BatteryText;
                MobilePreviewModelText.Text = model;
                MobilePreviewPlatformText.Text = status.PlatformLabel;
                MobilePreviewStorageText.Text = status.HasStorage ? status.StorageSummary : "Waiting for device info";
                MobilePreviewStorageBar.Value = status.StorageUsedPercent;

                if (status.HasRinger)
                {
                    MobilePreviewRingerIcon.Text = status.RingerIcon;
                    MobilePreviewRingerText.Text = status.RingerLabel;
                    MobilePreviewRingerBadge.Visibility = Visibility.Visible;
                }
                else
                {
                    MobilePreviewRingerBadge.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void RefreshTodayAndStorageUi()
        {
            var (count, totalBytes) = _storage.GetTodayFileStats();
            string formattedStats = $"{count} files · {DesktopStorageService.FormatSize(totalBytes)}";
            TodayStatsText.Text = formattedStats;
            HomeTodayStatsText.Text = formattedStats;

            string folder = _settings.SaveFolder;
            string downloadsPrefix = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads");
            string displayPath = folder.StartsWith(downloadsPrefix, StringComparison.OrdinalIgnoreCase)
                ? folder.Substring(Path.GetDirectoryName(downloadsPrefix)!.Length).TrimStart(Path.DirectorySeparatorChar)
                : folder;
            UtilitySavePathText.Text = displayPath;
            HomeSavePathText.Text = displayPath;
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
                    chatEvent => Dispatcher.BeginInvoke(() => OnChatEventReceived(chatEvent)),
                    ex => Debug.WriteLine($"[MyFi] Chat event poll error: {ex.Message}"),
                    token);
            }, token);

            _ = Task.Run(() => PollDeviceStatusAsync(serverUrl, token), token);
        }

        private async Task PollDeviceStatusAsync(string serverUrl, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    DeviceStatus? status = await _shareClient.GetDeviceStatusAsync(serverUrl, token);
                    if (status != null && !token.IsCancellationRequested)
                    {
                        await Dispatcher.InvokeAsync(() =>
                        {
                            if (!token.IsCancellationRequested && _isConnected)
                            {
                                _currentDeviceStatus = status;
                                ApplyDevicePreview(status);
                            }
                        });
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[MyFi] Device status poll error: {ex.Message}");
                }

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(15), token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private void OnChatEventReceived(ChatEventItem chatEvent)
        {
            if (string.Equals(chatEvent.Sender, "DESKTOP", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string peer = _connectedPeerName ?? "Phone";
            if (string.Equals(chatEvent.Type, "TEXT", StringComparison.OrdinalIgnoreCase))
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                ChatTimelineItem item = new()
                {
                    PeerName = peer,
                    IsOutgoing = false,
                    IsText = true,
                    Title = chatEvent.Text,
                    StatusText = now.ToLocalTime().ToString("h:mm tt"),
                    TimestampUtc = now,
                    DateSection = ChatTimelineItem.FormatSection(now)
                };
                AppendAndPersistItem(item, "Received", "Text");
                return;
            }

            if (string.Equals(chatEvent.Type, "FILE_OFFER", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(chatEvent.DownloadPath)
                && _settings.AutoDownloadOfferedFiles)
            {
                _ = AutoDownloadOfferedFileAsync(peer, chatEvent);
                return;
            }

            if (string.Equals(chatEvent.Type, "TRANSFER_CANCELLED", StringComparison.OrdinalIgnoreCase))
            {
                HandleRemoteCancellation(chatEvent);
            }
        }

        private void HandleRemoteCancellation(ChatEventItem chatEvent)
        {
            ActiveTransferEntry? target = FindActiveTransfer(chatEvent.UploadId, chatEvent.DownloadPath);
            if (target == null)
            {
                return;
            }

            target.CancelledByPhone = true;
            target.Cts.Cancel();
            target.Card.IsInProgress = false;
            target.Card.StatusText = $"{DesktopStorageService.FormatSize(target.Card.SizeBytes)} · Cancelled";
        }

        private ActiveTransferEntry? FindActiveTransfer(string? transferId, string? downloadPath)
        {
            if (!string.IsNullOrWhiteSpace(transferId)
                && _activeTransfers.TryGetValue(transferId.Trim(), out ActiveTransferEntry? byId))
            {
                return byId;
            }
            if (!string.IsNullOrWhiteSpace(downloadPath))
            {
                string derived = DeriveOfferTransferId(downloadPath);
                if (!string.IsNullOrWhiteSpace(derived)
                    && _activeTransfers.TryGetValue(derived, out ActiveTransferEntry? byDerived))
                {
                    return byDerived;
                }
                if (_activeTransfers.TryGetValue(downloadPath.Trim(), out ActiveTransferEntry? byPath))
                {
                    return byPath;
                }
            }
            return null;
        }

        private static string DeriveOfferTransferId(string downloadPath)
        {
            int idx = downloadPath.IndexOf("id=", StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                return downloadPath;
            }
            string raw = downloadPath.Substring(idx + 3);
            int amp = raw.IndexOf('&');
            if (amp >= 0)
            {
                raw = raw.Substring(0, amp);
            }
            return int.TryParse(raw.Trim(), out int id) ? $"offer-{id}" : downloadPath;
        }

        private async void CancelTransferButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.Tag is not ChatTimelineItem card)
            {
                return;
            }

            string formattedSize = DesktopStorageService.FormatSize(card.SizeBytes);
            if (_activeTransfers.TryGetValue(card.TransferId, out ActiveTransferEntry? entry))
            {
                entry.CancelledLocally = true;
                entry.Cts.Cancel();
            }

            card.IsInProgress = false;
            card.StatusText = $"{formattedSize} · Cancelled";

            if (_isConnected && !string.IsNullOrWhiteSpace(_connectedServerUrl))
            {
                try
                {
                    await _shareClient.CancelTransferAsync(
                        _connectedServerUrl,
                        card.TransferId,
                        card.DownloadPath,
                        card.Title,
                        _settings.DesktopName);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[MyFi] Failed to notify cancel: {ex.Message}");
                }
            }
        }

        private async Task AutoDownloadOfferedFileAsync(string peer, ChatEventItem chatEvent)
        {
            string? serverUrl = _connectedServerUrl;
            CancellationToken pollToken = _chatPollCts?.Token ?? CancellationToken.None;
            if (string.IsNullOrWhiteSpace(serverUrl) || pollToken.IsCancellationRequested)
            {
                return;
            }

            string transferId = DeriveOfferTransferId(chatEvent.DownloadPath);
            CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(pollToken);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            string formattedSize = DesktopStorageService.FormatSize(chatEvent.SizeBytes);
            ChatTimelineItem card = new()
            {
                TransferId = transferId,
                DownloadPath = chatEvent.DownloadPath,
                PeerName = peer,
                IsOutgoing = false,
                IsText = false,
                Title = chatEvent.FileName,
                SizeBytes = chatEvent.SizeBytes,
                StatusText = $"{formattedSize} · Queued",
                TimestampUtc = now,
                DateSection = ChatTimelineItem.FormatSection(now),
                IsInProgress = true,
                Progress = 0
            };

            ActiveTransferEntry entry = new(card, linkedCts);
            _activeTransfers[transferId] = entry;

            if (string.Equals(_chatPeerName, peer, StringComparison.OrdinalIgnoreCase))
            {
                _activePeerItems.Add(card);
                ApplyChatFilter();
                ScrollChatToBottom();
            }

            try
            {
                await _autoDownloadLock.WaitAsync(linkedCts.Token);
            }
            catch (OperationCanceledException)
            {
                card.IsInProgress = false;
                if (!entry.CancelledByPhone && !entry.CancelledLocally)
                {
                    card.StatusText = $"{formattedSize} · Cancelled";
                }
                _activeTransfers.Remove(transferId);
                linkedCts.Dispose();
                return;
            }

            try
            {
                if (!_isConnected || !string.Equals(_connectedServerUrl, serverUrl, StringComparison.Ordinal))
                {
                    card.IsInProgress = false;
                    card.StatusText = $"{formattedSize} · Disconnected";
                    return;
                }

                card.StatusText = $"{formattedSize} · Downloading...";
                Progress<TransferProgressInfo> progress = new(info =>
                {
                    if (entry.CancelledByPhone || entry.CancelledLocally) return;
                    card.Progress = (int)Math.Round(info.Percentage);
                    card.StatusText = string.IsNullOrEmpty(info.SpeedText)
                        ? $"{formattedSize} · {card.Progress}%"
                        : $"{formattedSize} · {card.Progress}% · {info.SpeedText}";
                });

                string savedPath = await _shareClient.DownloadFromPathAsync(
                    serverUrl,
                    chatEvent.DownloadPath,
                    chatEvent.FileName,
                    chatEvent.SizeBytes,
                    _settings.SaveFolder,
                    progress,
                    linkedCts.Token);

                card.IsInProgress = false;
                card.Progress = 100;
                card.LocalPath = savedPath;
                card.StatusText = $"{formattedSize} · Saved · {card.TimeLabel}";
                PersistRecord(card, "Received", "File");
                RefreshTodayAndStorageUi();
            }
            catch (OperationCanceledException)
            {
                card.IsInProgress = false;
                if (!entry.CancelledByPhone && !entry.CancelledLocally)
                {
                    card.StatusText = $"{formattedSize} · Cancelled";
                }
            }
            catch (Exception ex)
            {
                card.IsInProgress = false;
                if (!entry.CancelledByPhone && !entry.CancelledLocally)
                {
                    card.StatusText = $"{formattedSize} · Failed: {ex.Message}";
                    Debug.WriteLine($"[MyFi] Auto-download failed: {ex.Message}");
                }
            }
            finally
            {
                _activeTransfers.Remove(transferId);
                linkedCts.Dispose();
                _autoDownloadLock.Release();
            }
        }

        private void AppendAndPersistItem(ChatTimelineItem item, string direction, string kind)
        {
            if (string.Equals(_chatPeerName, item.PeerName, StringComparison.OrdinalIgnoreCase))
            {
                _activePeerItems.Add(item);
                ApplyChatFilter();
                ScrollChatToBottom();
            }
            PersistRecord(item, direction, kind);
            if (kind == "File")
            {
                RefreshTodayAndStorageUi();
            }
        }

        private void PersistRecord(ChatTimelineItem item, string direction, string kind)
        {
            _storage.AddOrUpdateRecord(new ChatTimelineRecord
            {
                Id = item.Id,
                PeerName = item.PeerName,
                Direction = direction,
                Kind = kind,
                Title = item.Title,
                SizeBytes = item.SizeBytes,
                LocalPath = item.LocalPath,
                StatusText = item.StatusText,
                TimestampUtc = item.TimestampUtc
            });
        }

        private void ScrollChatToBottom()
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                ChatScrollViewer.ScrollToEnd();
            });
        }

        #endregion

        #region Outgoing Chat Messages, File Pickers & Drag-Drop

        private void ChatInputBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ChatInputPlaceholder.Visibility = string.IsNullOrEmpty(ChatInputBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private async void ChatInputBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                await SendCurrentTextAsync();
            }
        }

        private async void SendTextButton_Click(object sender, RoutedEventArgs e)
        {
            await SendCurrentTextAsync();
        }

        private async Task SendCurrentTextAsync()
        {
            if (!_isConnected || string.IsNullOrWhiteSpace(_connectedServerUrl) || string.IsNullOrWhiteSpace(_connectedPeerName))
            {
                return;
            }

            string text = ChatInputBox.Text.Trim();
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            ChatInputBox.Text = string.Empty;
            DateTimeOffset now = DateTimeOffset.UtcNow;
            ChatTimelineItem bubble = new()
            {
                PeerName = _connectedPeerName,
                IsOutgoing = true,
                IsText = true,
                Title = text,
                StatusText = $"{now.ToLocalTime():h:mm tt} · Sending...",
                TimestampUtc = now,
                DateSection = ChatTimelineItem.FormatSection(now)
            };

            if (string.Equals(_chatPeerName, _connectedPeerName, StringComparison.OrdinalIgnoreCase))
            {
                _activePeerItems.Add(bubble);
                ApplyChatFilter();
                ScrollChatToBottom();
            }

            try
            {
                await _shareClient.SendChatMessageAsync(
                    _connectedServerUrl,
                    text,
                    _settings.DesktopName,
                    _settings.DesktopName);
                bubble.StatusText = $"{now.ToLocalTime():h:mm tt} · Sent ✓✓";
                PersistRecord(bubble, "Sent", "Text");
            }
            catch (Exception ex)
            {
                bubble.StatusText = $"Failed: {ex.Message}";
            }
        }

        private void PickFilesButton_Click(object sender, RoutedEventArgs e)
        {
            OpenAndSendFiles();
        }

        private void DropZoneCard_Click(object sender, MouseButtonEventArgs e)
        {
            if (_isConnected)
            {
                OpenAndSendFiles();
            }
        }

        private void OpenAndSendFiles()
        {
            if (!_isConnected)
            {
                return;
            }

            OpenFileDialog dialog = new()
            {
                Title = "Select Files to Send",
                Multiselect = true
            };
            if (dialog.ShowDialog() == true && dialog.FileNames.Length > 0)
            {
                _ = SendLocalPathsAsync(dialog.FileNames);
            }
        }

        private void PickFolderButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_isConnected)
            {
                return;
            }

            string? folder = PickFolderPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            if (!string.IsNullOrWhiteSpace(folder))
            {
                _ = SendLocalPathsAsync(new[] { folder });
            }
        }

        private void DropTarget_DragOver(object sender, DragEventArgs e)
        {
            if (_isConnected && e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                DropOverlay.Visibility = Visibility.Visible;
            }
            else
            {
                e.Effects = DragDropEffects.None;
                DropOverlay.Visibility = Visibility.Collapsed;
            }
            e.Handled = true;
        }

        private void DropTarget_DragLeave(object sender, DragEventArgs e)
        {
            DropOverlay.Visibility = Visibility.Collapsed;
        }

        private void DropTarget_Drop(object sender, DragEventArgs e)
        {
            DropOverlay.Visibility = Visibility.Collapsed;
            if (!_isConnected || !e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                return;
            }

            if (e.Data.GetData(DataFormats.FileDrop) is string[] droppedPaths && droppedPaths.Length > 0)
            {
                _ = SendLocalPathsAsync(droppedPaths);
            }
        }

        private async Task SendLocalPathsAsync(IEnumerable<string> paths)
        {
            if (!_isConnected || string.IsNullOrWhiteSpace(_connectedServerUrl) || string.IsNullOrWhiteSpace(_connectedPeerName))
            {
                return;
            }

            List<string> filePaths = ExpandToFileList(paths);
            if (filePaths.Count == 0)
            {
                return;
            }

            string serverUrl = _connectedServerUrl;
            string peerName = _connectedPeerName;
            CancellationToken pollToken = _chatPollCts?.Token ?? CancellationToken.None;

            foreach (string path in filePaths)
            {
                FileInfo info = new(path);
                long sizeBytes = info.Exists ? info.Length : 0L;
                string formattedSize = DesktopStorageService.FormatSize(sizeBytes);
                DateTimeOffset now = DateTimeOffset.UtcNow;
                string uploadId = Guid.NewGuid().ToString("N");
                CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(pollToken);

                ChatTimelineItem card = new()
                {
                    TransferId = uploadId,
                    PeerName = peerName,
                    IsOutgoing = true,
                    IsText = false,
                    Title = info.Name,
                    SizeBytes = sizeBytes,
                    LocalPath = path,
                    StatusText = $"{formattedSize} · Queued",
                    TimestampUtc = now,
                    DateSection = ChatTimelineItem.FormatSection(now),
                    IsInProgress = true,
                    Progress = 0
                };

                ActiveTransferEntry entry = new(card, linkedCts);
                _activeTransfers[uploadId] = entry;

                _activePeerItems.Add(card);
                ApplyChatFilter();
                ScrollChatToBottom();

                _ = UploadQueuedFileAsync(serverUrl, path, uploadId, entry, formattedSize);
            }
        }

        private async Task UploadQueuedFileAsync(
            string serverUrl,
            string localPath,
            string uploadId,
            ActiveTransferEntry entry,
            string formattedSize)
        {
            ChatTimelineItem card = entry.Card;
            try
            {
                await _uploadLock.WaitAsync(entry.Cts.Token);
            }
            catch (OperationCanceledException)
            {
                card.IsInProgress = false;
                if (!entry.CancelledByPhone && !entry.CancelledLocally)
                {
                    card.StatusText = $"{formattedSize} · Cancelled";
                }
                _activeTransfers.Remove(uploadId);
                entry.Cts.Dispose();
                return;
            }

            try
            {
                if (!_isConnected || !string.Equals(_connectedServerUrl, serverUrl, StringComparison.Ordinal))
                {
                    card.IsInProgress = false;
                    card.StatusText = $"{formattedSize} · Disconnected";
                    return;
                }

                card.StatusText = $"{formattedSize} · Sending...";
                Progress<TransferProgressInfo> progress = new(info =>
                {
                    if (entry.CancelledByPhone || entry.CancelledLocally) return;
                    card.Progress = (int)Math.Round(info.Percentage);
                    card.StatusText = string.IsNullOrEmpty(info.SpeedText)
                        ? $"{formattedSize} · {card.Progress}%"
                        : $"{formattedSize} · {card.Progress}% · {info.SpeedText}";
                });

                await _shareClient.UploadFileAsync(
                    serverUrl,
                    localPath,
                    progress,
                    entry.Cts.Token,
                    _settings.DesktopName,
                    uploadId);

                card.IsInProgress = false;
                card.Progress = 100;
                card.StatusText = $"{formattedSize} · Sent ✓✓ · {card.TimeLabel}";
                PersistRecord(card, "Sent", "File");
                RefreshTodayAndStorageUi();
            }
            catch (OperationCanceledException)
            {
                card.IsInProgress = false;
                if (!entry.CancelledByPhone && !entry.CancelledLocally)
                {
                    card.StatusText = $"{formattedSize} · Cancelled";
                }
            }
            catch (Exception ex)
            {
                card.IsInProgress = false;
                if (!entry.CancelledByPhone && !entry.CancelledLocally)
                {
                    card.StatusText = $"{formattedSize} · Failed: {ex.Message}";
                    Debug.WriteLine($"[MyFi] Upload failed: {ex.Message}");
                }
            }
            finally
            {
                _activeTransfers.Remove(uploadId);
                entry.Cts.Dispose();
                _uploadLock.Release();
            }
        }

        private static List<string> ExpandToFileList(IEnumerable<string> paths)
        {
            List<string> results = new();
            foreach (string path in paths)
            {
                if (File.Exists(path))
                {
                    results.Add(path);
                }
                else if (Directory.Exists(path))
                {
                    try
                    {
                        results.AddRange(Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories));
                    }
                    catch
                    {
                    }
                }
            }
            return results;
        }

        private void OpenChatFileButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.Tag is not ChatTimelineItem item || !item.CanOpenLocal)
            {
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(item.LocalPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open file: {ex.Message}", "MyFi", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ShowInFolderButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.Tag is not ChatTimelineItem item || !item.CanOpenLocal)
            {
                return;
            }

            try
            {
                Process.Start("explorer.exe", $"/select,\"{item.LocalPath}\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open folder: {ex.Message}", "MyFi", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void CopyChatTextButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is ChatTimelineItem item)
            {
                Clipboard.SetText(item.Title);
                button.Content = "Copied";
            }
        }

        #endregion

        #region Browse Phone Shared Folder Modal

        private async void BrowsePhoneButton_Click(object sender, RoutedEventArgs e)
        {
            BrowsePhoneOverlay.Visibility = Visibility.Visible;
            await LoadSharedFilesAsync();
        }

        private void CloseBrowsePhoneButton_Click(object sender, RoutedEventArgs e)
        {
            BrowsePhoneOverlay.Visibility = Visibility.Collapsed;
        }

        private async void RefreshFilesButton_Click(object sender, RoutedEventArgs e)
        {
            await LoadSharedFilesAsync();
        }

        private async Task LoadSharedFilesAsync()
        {
            if (string.IsNullOrWhiteSpace(_connectedServerUrl))
            {
                return;
            }

            RefreshFilesButton.IsEnabled = false;
            BrowseFilesSubtitle.Text = $"Fetching files from {_connectedServerUrl}...";

            try
            {
                List<SharedFileItem> files = await _shareClient.GetFilesAsync(_connectedServerUrl);
                SharedFilesList.ItemsSource = files;
                EmptyFilesText.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                BrowseFilesSubtitle.Text = $"{files.Count} file(s) · {_connectedServerUrl}";
            }
            catch (Exception ex)
            {
                SharedFilesList.ItemsSource = null;
                EmptyFilesText.Visibility = Visibility.Visible;
                BrowseFilesSubtitle.Text = $"Failed to load files: {ex.Message}";
            }
            finally
            {
                RefreshFilesButton.IsEnabled = true;
            }
        }

        private async void DownloadFileButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_connectedServerUrl)
                || string.IsNullOrWhiteSpace(_connectedPeerName)
                || sender is not Button button
                || button.Tag is not SharedFileItem file)
            {
                return;
            }

            button.IsEnabled = false;
            button.Content = "Downloading...";

            try
            {
                string savedPath = await _shareClient.DownloadFileAsync(
                    _connectedServerUrl,
                    file,
                    _settings.SaveFolder);

                DateTimeOffset now = DateTimeOffset.UtcNow;
                string formattedSize = DesktopStorageService.FormatSize(file.SizeBytes);
                ChatTimelineItem card = new()
                {
                    PeerName = _connectedPeerName,
                    IsOutgoing = false,
                    IsText = false,
                    Title = file.Name,
                    SizeBytes = file.SizeBytes,
                    LocalPath = savedPath,
                    StatusText = $"{formattedSize} · Saved · {now.ToLocalTime():h:mm tt}",
                    TimestampUtc = now,
                    DateSection = ChatTimelineItem.FormatSection(now),
                    IsInProgress = false,
                    Progress = 100
                };
                AppendAndPersistItem(card, "Received", "File");
                button.Content = "Downloaded";
            }
            catch
            {
                button.Content = "Retry";
            }
            finally
            {
                button.IsEnabled = true;
            }
        }

        #endregion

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
