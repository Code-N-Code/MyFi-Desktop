using System.Text.Json.Serialization;

namespace MyFi_Desktop.Models
{
    public sealed class SharedFileItem
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("size")]
        public string Size { get; set; } = string.Empty;

        [JsonPropertyName("sizeBytes")]
        public long SizeBytes { get; set; }

        [JsonPropertyName("mimeType")]
        public string MimeType { get; set; } = string.Empty;

        [JsonPropertyName("directory")]
        public bool Directory { get; set; }

        [JsonPropertyName("downloadPath")]
        public string DownloadPath { get; set; } = string.Empty;

        public string Icon => Directory ? "📁" : "📄";

        public string Subtitle => string.IsNullOrWhiteSpace(MimeType)
            ? Size
            : $"{Size} · {MimeType}";
    }
}
