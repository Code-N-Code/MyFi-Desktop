using MyFi_Desktop.BluetoothConnectivity;
using System.Diagnostics;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using System.IO;

namespace MyFi_Desktop
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        private BluetoothConnectionService _bleService;
        public MainWindow()
        {
            InitializeComponent();

            // Start scanning as soon as the desktop app opens
            _bleService = new BluetoothConnectionService();
            _bleService.StartScanning();

            // 2. Initialize the 3D model viewer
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

        private void CheckButtonClick(object sender, RoutedEventArgs e)
        {
            Debug.WriteLine("The check button was clicked!");
        }
    }
}