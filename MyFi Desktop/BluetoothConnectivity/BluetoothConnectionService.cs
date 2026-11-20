using System;
using System.Diagnostics;
using Windows.Devices.Bluetooth.Advertisement;

namespace MyFi_Desktop.BluetoothConnectivity
{
    public class BluetoothConnectionService
    {
        private BluetoothLEAdvertisementWatcher _watcher;

        public void StartScanning()
        {
            _watcher = new BluetoothLEAdvertisementWatcher();

            // The secret UUID broadcasted by your Android app
            Guid myFiUuid = new Guid("b4250400-fb4b-4746-b2b0-93f0e61122c6");

            // Instruct Windows to ONLY wake up our app when this specific UUID is found
            _watcher.AdvertisementFilter.Advertisement.ServiceUuids.Add(myFiUuid);

            // Hook up the listener
            _watcher.Received += OnDeviceDetected;

            _watcher.Start();
            Debug.WriteLine("MyFi BLE Scanner started. Waiting for Android device...");
        }

        public void StopScanning()
        {
            if (_watcher != null)
            {
                _watcher.Stop();
                _watcher.Received -= OnDeviceDetected; // Clean up memory
                Debug.WriteLine("MyFi BLE Scanner stopped.");
            }
        }

        private void OnDeviceDetected(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            // Because of the filter above, this method ONLY fires when YOUR app is found.
            // args.RawSignalStrengthInDBm tells you how close the phone is.
            Debug.WriteLine($"[MyFi] Device detected nearby! Signal strength: {args.RawSignalStrengthInDBm} dBm");
        }
    }
}
