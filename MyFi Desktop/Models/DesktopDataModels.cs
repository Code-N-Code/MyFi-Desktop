using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace MyFi_Desktop.Models
{
    public sealed class DesktopSettings
    {
        public string DesktopName { get; set; } = Environment.MachineName;

        public string SaveFolder { get; set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads",
            "MyFi");

        public bool AutoDownloadOfferedFiles { get; set; } = true;
    }

    public sealed class PairedDeviceRecord
    {
        public string Name { get; set; } = string.Empty;
        public string LastServerUrl { get; set; } = string.Empty;
        public DateTimeOffset LastConnectedUtc { get; set; } = DateTimeOffset.UtcNow;
    }

    public sealed class ChatTimelineRecord
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string PeerName { get; set; } = string.Empty;
        public string Direction { get; set; } = "Received"; // Sent | Received
        public string Kind { get; set; } = "File"; // File | Text
        public string Title { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public string LocalPath { get; set; } = string.Empty;
        public string StatusText { get; set; } = string.Empty;
        public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    }

    public sealed class DesktopAppData
    {
        public DesktopSettings Settings { get; set; } = new();
        public List<PairedDeviceRecord> PairedDevices { get; set; } = new();
        public List<ChatTimelineRecord> TimelineRecords { get; set; } = new();
    }

    public sealed class PairedPhoneViewItem : INotifyPropertyChanged
    {
        private bool _isConnected;
        private bool _isSelected;
        private string _lastServerUrl = string.Empty;

        public string Name { get; set; } = string.Empty;

        public string LastServerUrl
        {
            get => _lastServerUrl;
            set { _lastServerUrl = value; OnPropertyChanged(); }
        }

        public bool IsConnected
        {
            get => _isConnected;
            set
            {
                if (_isConnected == value) return;
                _isConnected = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusLabel));
                OnPropertyChanged(nameof(DotColor));
            }
        }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CardBackground));
                OnPropertyChanged(nameof(AccentVisibility));
            }
        }

        public string StatusLabel => IsConnected ? "Connected" : "Offline";
        public string DotColor => IsConnected ? "#22C55E" : "#9CA3AF";
        public string CardBackground => IsSelected ? "#F3F4F6" : "Transparent";
        public string AccentVisibility => IsSelected ? "Visible" : "Collapsed";

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed class ChatTimelineItem : INotifyPropertyChanged
    {
        private int _progress;
        private bool _isInProgress;
        private string _statusText = string.Empty;
        private string _localPath = string.Empty;
        private string _dateSection = string.Empty;
        private bool _showDateHeader;

        public string Id { get; init; } = Guid.NewGuid().ToString("N");
        public string TransferId { get; set; } = string.Empty;
        public string DownloadPath { get; set; } = string.Empty;
        public string PeerName { get; init; } = string.Empty;
        public bool IsOutgoing { get; init; }
        public bool IsText { get; init; }
        public bool IsFile => !IsText;
        public string Title { get; init; } = string.Empty;
        public long SizeBytes { get; init; }
        public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;

        public string DateSection
        {
            get => _dateSection;
            set { _dateSection = value; OnPropertyChanged(); }
        }

        public bool ShowDateHeader
        {
            get => _showDateHeader;
            set
            {
                if (_showDateHeader == value) return;
                _showDateHeader = value;
                OnPropertyChanged();
            }
        }

        public int Progress
        {
            get => _progress;
            set
            {
                if (_progress == value) return;
                _progress = value;
                OnPropertyChanged();
            }
        }

        public bool IsInProgress
        {
            get => _isInProgress;
            set
            {
                if (_isInProgress == value) return;
                _isInProgress = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowOpenActions));
            }
        }

        public string StatusText
        {
            get => _statusText;
            set
            {
                if (_statusText == value) return;
                _statusText = value;
                OnPropertyChanged();
            }
        }

        public string LocalPath
        {
            get => _localPath;
            set
            {
                if (_localPath == value) return;
                _localPath = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanOpenLocal));
                OnPropertyChanged(nameof(ShowOpenActions));
            }
        }

        public bool CanOpenLocal => !string.IsNullOrWhiteSpace(LocalPath) && File.Exists(LocalPath);
        public bool ShowOpenActions => IsFile && !IsInProgress && CanOpenLocal;
        public bool IsIncomingFile => IsFile && !IsOutgoing;
        public bool IsOutgoingFile => IsFile && IsOutgoing;
        public bool IsIncomingText => IsText && !IsOutgoing;
        public bool IsOutgoingText => IsText && IsOutgoing;

        public string FileIcon
        {
            get
            {
                string ext = Path.GetExtension(Title).ToLowerInvariant();
                return ext switch
                {
                    ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".bmp" => "🖼️",
                    ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" => "🎬",
                    ".mp3" or ".wav" or ".m4a" or ".flac" or ".aac" => "🎵",
                    ".pdf" => "📕",
                    ".zip" or ".rar" or ".7z" => "🗜️",
                    _ => "📄"
                };
            }
        }

        public string TimeLabel => TimestampUtc.ToLocalTime().ToString("h:mm tt");

        public static string FormatSection(DateTimeOffset timestampUtc)
        {
            DateTime localDate = timestampUtc.ToLocalTime().Date;
            DateTime today = DateTime.Now.Date;
            if (localDate == today) return "TODAY";
            if (localDate == today.AddDays(-1)) return "YESTERDAY";
            return localDate.ToString("MMM d, yyyy").ToUpperInvariant();
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
