using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using Windows.Devices.Bluetooth.Advertisement;

namespace MyFi_Desktop.BluetoothConnectivity
{
    public sealed class NearbyDeviceEventArgs : EventArgs
    {
        public ulong BluetoothAddress { get; }
        public short SignalStrengthDbm { get; }
        public string DeviceName { get; }
        public DateTimeOffset Timestamp { get; }

        public NearbyDeviceEventArgs(ulong bluetoothAddress, short signalStrengthDbm, string deviceName, DateTimeOffset timestamp)
        {
            BluetoothAddress = bluetoothAddress;
            SignalStrengthDbm = signalStrengthDbm;
            DeviceName = deviceName;
            Timestamp = timestamp;
        }
    }

    public class BluetoothConnectionService
    {
        private static readonly Guid MyFiUuid = new Guid("b4250400-fb4b-4746-b2b0-93f0e61122c6");

        private BluetoothLEAdvertisementWatcher? _watcher;
        private readonly ConcurrentDictionary<ulong, string> _knownDevices = new();

        public event EventHandler<NearbyDeviceEventArgs>? DeviceDetected;

        public bool IsScanning { get; private set; }

        public void StartScanning()
        {
            if (IsScanning)
            {
                return;
            }

            _knownDevices.Clear();

            // Do not filter solely by ServiceUuid at the OS level, because the device name
            // arrives in a separate ScanResponse packet that does not repeat the ServiceUuid.
            _watcher = new BluetoothLEAdvertisementWatcher
            {
                ScanningMode = BluetoothLEScanningMode.Active
            };

            // Hook up the listener
            _watcher.Received += OnDeviceDetected;

            _watcher.Start();
            IsScanning = true;
            Debug.WriteLine("MyFi BLE Scanner started. Waiting for Android device...");
        }

        public void StopScanning()
        {
            if (_watcher != null)
            {
                _watcher.Stop();
                _watcher.Received -= OnDeviceDetected; // Clean up memory
                _watcher = null;
                _knownDevices.Clear();
                IsScanning = false;
                Debug.WriteLine("MyFi BLE Scanner stopped.");
            }
        }

        private void OnDeviceDetected(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            bool hasMyFiUuid = args.Advertisement.ServiceUuids.Contains(MyFiUuid);
            bool isKnownDevice = _knownDevices.ContainsKey(args.BluetoothAddress);

            if (!hasMyFiUuid && !isKnownDevice)
            {
                return;
            }

            string incomingName = args.Advertisement.LocalName;
            if (!string.IsNullOrWhiteSpace(incomingName))
            {
                _knownDevices[args.BluetoothAddress] = incomingName;
            }
            else if (hasMyFiUuid && !isKnownDevice)
            {
                _knownDevices.TryAdd(args.BluetoothAddress, "Samsung Galaxy S26 Ultra");
            }

            string name = _knownDevices.TryGetValue(args.BluetoothAddress, out string? cachedName)
                ? cachedName
                : "Samsung Galaxy S26 Ultra";

            Debug.WriteLine($"[MyFi] Device detected nearby! Name: {name}, Signal strength: {args.RawSignalStrengthInDBm} dBm");

            DeviceDetected?.Invoke(this, new NearbyDeviceEventArgs(
                args.BluetoothAddress,
                args.RawSignalStrengthInDBm,
                name,
                args.Timestamp));
        }
    }
}
