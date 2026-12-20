using System;
using System.Text.Json.Serialization;
using MyFi_Desktop.Services;

namespace MyFi_Desktop.Models
{
    public enum DeviceKind
    {
        Mobile,
        Laptop
    }

    public enum DevicePlatform
    {
        Unknown,
        Android,
        Ios,
        Windows,
        Mac
    }

    public enum RingerMode
    {
        Unknown,
        Ring,
        Vibrate,
        Silent
    }

    /// <summary>
    /// Live telemetry snapshot for the connected peer device.
    /// Supports both Mobile and Laptop previews now, and carries Platform
    /// so Android / iPhone / Windows / macOS-specific frames can be added later.
    /// </summary>
    public sealed class DeviceStatus
    {
        [JsonPropertyName("deviceKind")]
        public DeviceKind DeviceKind { get; set; } = DeviceKind.Mobile;

        [JsonPropertyName("platform")]
        public DevicePlatform Platform { get; set; } = DevicePlatform.Android;

        [JsonPropertyName("deviceModel")]
        public string DeviceModel { get; set; } = string.Empty;

        [JsonPropertyName("batteryPercent")]
        public int? BatteryPercent { get; set; }

        [JsonPropertyName("isCharging")]
        public bool IsCharging { get; set; }

        [JsonPropertyName("freeStorageBytes")]
        public long FreeStorageBytes { get; set; }

        [JsonPropertyName("totalStorageBytes")]
        public long TotalStorageBytes { get; set; }

        [JsonPropertyName("ringerMode")]
        public RingerMode RingerMode { get; set; } = RingerMode.Unknown;

        [JsonPropertyName("wallpaperHash")]
        public string? WallpaperHash { get; set; }

        public bool IsMobile => DeviceKind == DeviceKind.Mobile;
        public bool IsLaptop => DeviceKind == DeviceKind.Laptop;
        public bool HasBattery => BatteryPercent.HasValue;
        public bool HasStorage => TotalStorageBytes > 0;
        public bool HasRinger => RingerMode != RingerMode.Unknown;

        public int ClampedBattery => Math.Clamp(BatteryPercent ?? 0, 0, 100);

        public string BatteryText => HasBattery
            ? (IsCharging ? $"⚡ {ClampedBattery}%" : $"{ClampedBattery}%")
            : "--";

        public string BatteryChipText => HasBattery
            ? (IsCharging ? $"⚡ {ClampedBattery}% Charging" : $"{ClampedBattery}%")
            : "Plugged in";

        public string StorageFreeShort => HasStorage
            ? $"{DesktopStorageService.FormatSize(Math.Max(0, FreeStorageBytes))} Free"
            : "Storage N/A";

        public string StorageSummary => HasStorage
            ? $"{DesktopStorageService.FormatSize(Math.Max(0, FreeStorageBytes))} free of {DesktopStorageService.FormatSize(TotalStorageBytes)}"
            : "Storage unavailable";

        public double StorageUsedPercent
        {
            get
            {
                if (TotalStorageBytes <= 0) return 0;
                double used = Math.Clamp(TotalStorageBytes - FreeStorageBytes, 0, TotalStorageBytes);
                return Math.Round((used / TotalStorageBytes) * 100.0, 1);
            }
        }

        public string RingerLabel => RingerMode switch
        {
            RingerMode.Ring => "Ring",
            RingerMode.Vibrate => "Vibrate",
            RingerMode.Silent => "Silent",
            _ => string.Empty
        };

        public string RingerIcon => RingerMode switch
        {
            RingerMode.Ring => "\uEA8F",
            RingerMode.Vibrate => "\uE877",
            RingerMode.Silent => "\uE74F",
            _ => string.Empty
        };

        public string PlatformLabel => Platform switch
        {
            DevicePlatform.Android => "Android",
            DevicePlatform.Ios => "iPhone",
            DevicePlatform.Windows => "Windows",
            DevicePlatform.Mac => "macOS",
            _ => DeviceKind == DeviceKind.Laptop ? "Laptop" : "Mobile"
        };

        public static DeviceStatus CreatePlaceholder(DeviceKind kind, string? peerName = null)
        {
            return new DeviceStatus
            {
                DeviceKind = kind,
                Platform = kind == DeviceKind.Laptop ? DevicePlatform.Windows : DevicePlatform.Android,
                DeviceModel = string.IsNullOrWhiteSpace(peerName)
                    ? (kind == DeviceKind.Laptop ? "Connected Laptop" : "Connected Phone")
                    : peerName,
                BatteryPercent = null,
                IsCharging = false,
                FreeStorageBytes = 0,
                TotalStorageBytes = 0,
                RingerMode = RingerMode.Unknown
            };
        }
    }
}
