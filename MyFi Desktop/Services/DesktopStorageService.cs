using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MyFi_Desktop.Models;

namespace MyFi_Desktop.Services
{
    public sealed class DesktopStorageService
    {
        private const int MaxStoredRecords = 500;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        private readonly string _dataFilePath;
        private readonly object _gate = new();
        private DesktopAppData _data;

        public DesktopStorageService()
        {
            string appDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MyFi Desktop");
            Directory.CreateDirectory(appDataFolder);
            _dataFilePath = Path.Combine(appDataFolder, "myfi_desktop_data.json");
            _data = LoadLocked();
        }

        public DesktopSettings GetSettings()
        {
            lock (_gate)
            {
                return new DesktopSettings
                {
                    DesktopName = _data.Settings.DesktopName,
                    SaveFolder = _data.Settings.SaveFolder,
                    AutoDownloadOfferedFiles = _data.Settings.AutoDownloadOfferedFiles
                };
            }
        }

        public void SaveSettings(DesktopSettings settings)
        {
            lock (_gate)
            {
                _data.Settings = new DesktopSettings
                {
                    DesktopName = string.IsNullOrWhiteSpace(settings.DesktopName)
                        ? Environment.MachineName
                        : settings.DesktopName.Trim(),
                    SaveFolder = string.IsNullOrWhiteSpace(settings.SaveFolder)
                        ? new DesktopSettings().SaveFolder
                        : settings.SaveFolder.Trim(),
                    AutoDownloadOfferedFiles = settings.AutoDownloadOfferedFiles
                };
                SaveLocked();
            }
        }

        public List<PairedDeviceRecord> GetPairedDevices()
        {
            lock (_gate)
            {
                return _data.PairedDevices
                    .OrderByDescending(d => d.LastConnectedUtc)
                    .Select(d => new PairedDeviceRecord
                    {
                        Name = d.Name,
                        LastServerUrl = d.LastServerUrl,
                        LastConnectedUtc = d.LastConnectedUtc
                    })
                    .ToList();
            }
        }

        public void UpsertPairedDevice(string name, string serverUrl)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            lock (_gate)
            {
                string trimmed = name.Trim();
                PairedDeviceRecord? existing = _data.PairedDevices.FirstOrDefault(
                    d => string.Equals(d.Name, trimmed, StringComparison.OrdinalIgnoreCase));

                if (existing == null)
                {
                    existing = new PairedDeviceRecord { Name = trimmed };
                    _data.PairedDevices.Add(existing);
                }

                if (!string.IsNullOrWhiteSpace(serverUrl))
                {
                    existing.LastServerUrl = serverUrl.Trim();
                }
                existing.LastConnectedUtc = DateTimeOffset.UtcNow;
                SaveLocked();
            }
        }

        public List<ChatTimelineRecord> GetRecordsForPeer(string peerName)
        {
            lock (_gate)
            {
                return _data.TimelineRecords
                    .Where(r => string.Equals(r.PeerName, peerName, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(r => r.TimestampUtc)
                    .ToList();
            }
        }

        public void AddOrUpdateRecord(ChatTimelineRecord record)
        {
            lock (_gate)
            {
                int existingIndex = _data.TimelineRecords.FindIndex(
                    r => string.Equals(r.Id, record.Id, StringComparison.Ordinal));
                if (existingIndex >= 0)
                {
                    _data.TimelineRecords[existingIndex] = record;
                }
                else
                {
                    _data.TimelineRecords.Add(record);
                    while (_data.TimelineRecords.Count > MaxStoredRecords)
                    {
                        _data.TimelineRecords.RemoveAt(0);
                    }
                }
                SaveLocked();
            }
        }

        public (int Count, long TotalBytes) GetTodayFileStats()
        {
            DateTime todayLocal = DateTime.Now.Date;
            lock (_gate)
            {
                int count = 0;
                long totalBytes = 0;
                foreach (ChatTimelineRecord record in _data.TimelineRecords)
                {
                    if (string.Equals(record.Kind, "File", StringComparison.OrdinalIgnoreCase)
                        && record.TimestampUtc.ToLocalTime().Date == todayLocal)
                    {
                        count++;
                        totalBytes += Math.Max(0L, record.SizeBytes);
                    }
                }
                return (count, totalBytes);
            }
        }

        public void ClearHistory()
        {
            lock (_gate)
            {
                _data.TimelineRecords.Clear();
                SaveLocked();
            }
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            double kb = bytes / 1024.0;
            if (kb < 1024) return $"{kb:0.##} KB";
            double mb = kb / 1024.0;
            if (mb < 1024) return $"{mb:0.##} MB";
            double gb = mb / 1024.0;
            return $"{gb:0.##} GB";
        }

        private DesktopAppData LoadLocked()
        {
            try
            {
                if (File.Exists(_dataFilePath))
                {
                    string json = File.ReadAllText(_dataFilePath);
                    DesktopAppData? loaded = JsonSerializer.Deserialize<DesktopAppData>(json);
                    if (loaded != null)
                    {
                        loaded.Settings ??= new DesktopSettings();
                        loaded.PairedDevices ??= new List<PairedDeviceRecord>();
                        loaded.TimelineRecords ??= new List<ChatTimelineRecord>();
                        return loaded;
                    }
                }
            }
            catch
            {
            }

            return new DesktopAppData();
        }

        private void SaveLocked()
        {
            try
            {
                string json = JsonSerializer.Serialize(_data, JsonOptions);
                File.WriteAllText(_dataFilePath, json);
            }
            catch
            {
            }
        }
    }
}
