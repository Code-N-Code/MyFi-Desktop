using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace MyFi_Desktop.Models
{
    public sealed class ChatEventItem
    {
        [JsonPropertyName("seq")]
        public long Seq { get; set; }

        [JsonPropertyName("type")]
        public string Type { get; set; } = string.Empty;

        [JsonPropertyName("sender")]
        public string Sender { get; set; } = string.Empty;

        [JsonPropertyName("peerName")]
        public string PeerName { get; set; } = string.Empty;

        [JsonPropertyName("text")]
        public string Text { get; set; } = string.Empty;

        [JsonPropertyName("fileName")]
        public string FileName { get; set; } = string.Empty;

        [JsonPropertyName("sizeBytes")]
        public long SizeBytes { get; set; }

        [JsonPropertyName("mimeType")]
        public string MimeType { get; set; } = string.Empty;

        [JsonPropertyName("downloadPath")]
        public string DownloadPath { get; set; } = string.Empty;

        [JsonPropertyName("uploadId")]
        public string UploadId { get; set; } = string.Empty;

        [JsonPropertyName("timestamp")]
        public long Timestamp { get; set; }
    }

    public sealed class ChatEventsResponse
    {
        [JsonPropertyName("latestSeq")]
        public long LatestSeq { get; set; }

        [JsonPropertyName("events")]
        public List<ChatEventItem> Events { get; set; } = new();
    }

    public sealed class ChatMessageResponse
    {
        [JsonPropertyName("event")]
        public ChatEventItem? Event { get; set; }
    }
}
