using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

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
        private static readonly Guid ConnectionInfoCharUuid = new Guid("b4250401-fb4b-4746-b2b0-93f0e61122c6");
        private static readonly Guid ConnectionRequestCharUuid = new Guid("b4250402-fb4b-4746-b2b0-93f0e61122c6");
        private const string PrefixApproved = "APPROVED|";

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

        public async Task<(string? ServerUrl, string? Error)> ReadServerUrlAsync(
            ulong bluetoothAddress,
            IProgress<string>? statusProgress = null,
            CancellationToken cancellationToken = default,
            string? clientName = null)
        {
            try
            {
                using BluetoothLEDevice? device = await BluetoothLEDevice.FromBluetoothAddressAsync(bluetoothAddress);
                if (device == null)
                {
                    return (null, "Could not open Bluetooth LE device.");
                }

                GattDeviceServicesResult servicesResult = await device.GetGattServicesForUuidAsync(
                    MyFiUuid,
                    BluetoothCacheMode.Uncached);

                if (servicesResult.Status != GattCommunicationStatus.Success || servicesResult.Services.Count == 0)
                {
                    return (null, $"MyFi GATT service not found ({servicesResult.Status}).");
                }

                using GattDeviceService service = servicesResult.Services[0];

                // Send PC name so Android can prompt the user with our display name
                statusProgress?.Report("Sending connection request...");
                await SendConnectionRequestAsync(service, clientName);

                GattCharacteristicsResult charsResult = await service.GetCharacteristicsForUuidAsync(
                    ConnectionInfoCharUuid,
                    BluetoothCacheMode.Uncached);

                if (charsResult.Status != GattCommunicationStatus.Success || charsResult.Characteristics.Count == 0)
                {
                    return (null, $"Connection info characteristic not found ({charsResult.Status}).");
                }

                GattCharacteristic infoCharacteristic = charsResult.Characteristics[0];
                const int maxAttempts = 60; // 30 seconds total

                for (int attempt = 0; attempt < maxAttempts; attempt++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    GattReadResult readResult = await infoCharacteristic.ReadValueAsync(BluetoothCacheMode.Uncached);
                    if (readResult.Status != GattCommunicationStatus.Success)
                    {
                        return (null, $"Failed to read server URL ({readResult.Status}).");
                    }

                    byte[] bytes = new byte[readResult.Value.Length];
                    DataReader.FromBuffer(readResult.Value).ReadBytes(bytes);
                    string payload = Encoding.UTF8.GetString(bytes).Trim();

                    if (payload == "PENDING")
                    {
                        statusProgress?.Report("Waiting for approval on phone...");
                        await Task.Delay(500, cancellationToken);
                        continue;
                    }

                    if (payload == "DECLINED")
                    {
                        return (null, "Connection declined on phone.");
                    }

                    string serverUrl = payload.StartsWith(PrefixApproved, StringComparison.Ordinal)
                        ? payload.Substring(PrefixApproved.Length).Trim()
                        : payload;

                    Debug.WriteLine($"[MyFi] Read server URL from GATT: {serverUrl}");
                    return (serverUrl, null);
                }

                return (null, "Approval timed out on phone.");
            }
            catch (OperationCanceledException)
            {
                return (null, "Connection cancelled.");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[MyFi] GATT read failed: {ex.Message}");
                return (null, ex.Message);
            }
        }

        private static async Task SendConnectionRequestAsync(GattDeviceService service, string? clientName)
        {
            GattCharacteristicsResult reqChars = await service.GetCharacteristicsForUuidAsync(
                ConnectionRequestCharUuid,
                BluetoothCacheMode.Uncached);

            if (reqChars.Status != GattCommunicationStatus.Success || reqChars.Characteristics.Count == 0)
            {
                return;
            }

            string resolvedName = string.IsNullOrWhiteSpace(clientName) ? Environment.MachineName : clientName.Trim();
            GattCharacteristic requestChar = reqChars.Characteristics[0];
            DataWriter writer = new DataWriter();
            writer.WriteBytes(Encoding.UTF8.GetBytes(resolvedName));
            await requestChar.WriteValueWithResultAsync(writer.DetachBuffer());
        }
    }
}
