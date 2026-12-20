using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MyFi_Desktop.Models;

namespace MyFi_Desktop.Services
{
    public readonly record struct TransferProgressInfo(double Percentage, string SpeedText);

    public sealed class ShareClientService
    {
        private static readonly JsonSerializerOptions DeviceStatusJsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter(allowIntegerValues: true) }
        };

        private readonly HttpClient _httpClient = new()
        {
            Timeout = TimeSpan.FromMinutes(10)
        };

        public async Task<bool> ProbeServerAsync(
            string serverUrl,
            CancellationToken cancellationToken = default)
        {
            string url = $"{serverUrl.TrimEnd('/')}/api/chat/events?since=0&waitMs=0";
            using HttpResponseMessage response = await _httpClient.GetAsync(url, cancellationToken);
            return response.IsSuccessStatusCode;
        }

        public async Task<DeviceStatus?> GetDeviceStatusAsync(
            string serverUrl,
            CancellationToken cancellationToken = default)
        {
            string url = $"{serverUrl.TrimEnd('/')}/api/device/status";
            using HttpResponseMessage response = await _httpClient.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonSerializer.DeserializeAsync<DeviceStatus>(
                stream,
                DeviceStatusJsonOptions,
                cancellationToken);
        }

        public async Task<List<SharedFileItem>> GetFilesAsync(
            string serverUrl,
            CancellationToken cancellationToken = default)
        {
            string url = $"{serverUrl.TrimEnd('/')}/api/files";
            using HttpResponseMessage response = await _httpClient.GetAsync(url, cancellationToken);
            response.EnsureSuccessStatusCode();

            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            List<SharedFileItem>? files = await JsonSerializer.DeserializeAsync<List<SharedFileItem>>(
                stream,
                cancellationToken: cancellationToken);

            return files ?? new List<SharedFileItem>();
        }

        public async Task<ChatEventsResponse> GetChatEventsAsync(
            string serverUrl,
            long sinceSeq = 0,
            int waitMs = 15000,
            CancellationToken cancellationToken = default)
        {
            string url = $"{serverUrl.TrimEnd('/')}/api/chat/events?since={sinceSeq}&waitMs={waitMs}";
            using HttpResponseMessage response = await _httpClient.GetAsync(url, cancellationToken);
            response.EnsureSuccessStatusCode();

            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            ChatEventsResponse? batch = await JsonSerializer.DeserializeAsync<ChatEventsResponse>(
                stream,
                cancellationToken: cancellationToken);

            return batch ?? new ChatEventsResponse();
        }

        public async Task<ChatEventItem?> SendChatMessageAsync(
            string serverUrl,
            string text,
            string? senderName = null,
            string? peerName = null,
            CancellationToken cancellationToken = default)
        {
            string url = $"{serverUrl.TrimEnd('/')}/api/chat/message";
            string resolvedPeer = string.IsNullOrWhiteSpace(peerName)
                ? (string.IsNullOrWhiteSpace(senderName) ? Environment.MachineName : senderName)
                : peerName;

            string payload = JsonSerializer.Serialize(new
            {
                sender = "DESKTOP",
                peerName = resolvedPeer,
                text
            });

            using StringContent content = new(payload, Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await _httpClient.PostAsync(url, content, cancellationToken);
            response.EnsureSuccessStatusCode();

            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            ChatMessageResponse? result = await JsonSerializer.DeserializeAsync<ChatMessageResponse>(
                stream,
                cancellationToken: cancellationToken);

            return result?.Event;
        }

        public async Task UploadFileAsync(
            string serverUrl,
            string localFilePath,
            IProgress<TransferProgressInfo>? progress = null,
            CancellationToken cancellationToken = default,
            string? peerName = null,
            string? uploadId = null)
        {
            string fileName = Path.GetFileName(localFilePath);
            string url = $"{serverUrl.TrimEnd('/')}/upload";

            string boundary = $"myfi-upload-{Guid.NewGuid():N}";
            using MultipartFormDataContent multipart = new(boundary);
            using FileStream fileStream = new(
                localFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                81920,
                useAsync: true);

            using ProgressFileContent fileContent = new(fileStream, progress, cancellationToken);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            fileContent.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
            {
                Name = "\"files\"",
                FileName = $"\"{fileName.Replace("\"", "")}\""
            };
            multipart.Add(fileContent);

            // Force explicit Content-Length so Android FileUploadEndpoint accepts large uploads without buffering.
            _ = multipart.Headers.ContentLength;
            using HttpRequestMessage request = new(HttpMethod.Post, url)
            {
                Content = multipart
            };
            request.Headers.TransferEncodingChunked = false;
            string resolvedPeer = string.IsNullOrWhiteSpace(peerName) ? Environment.MachineName : peerName.Trim();
            request.Headers.TryAddWithoutValidation("X-MyFi-Peer", resolvedPeer);
            request.Headers.TryAddWithoutValidation("X-MyFi-File-Size", fileStream.Length.ToString());
            if (!string.IsNullOrWhiteSpace(uploadId))
            {
                request.Headers.TryAddWithoutValidation("X-MyFi-Upload-Id", uploadId.Trim());
            }

            using HttpResponseMessage response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();
        }

        public async Task CancelTransferAsync(
            string serverUrl,
            string transferId,
            string downloadPath,
            string fileName,
            string? peerName = null,
            CancellationToken cancellationToken = default)
        {
            string url = $"{serverUrl.TrimEnd('/')}/api/chat/cancel";
            string payload = JsonSerializer.Serialize(new
            {
                sender = "DESKTOP",
                peerName = string.IsNullOrWhiteSpace(peerName) ? Environment.MachineName : peerName.Trim(),
                transferId = transferId ?? string.Empty,
                downloadPath = downloadPath ?? string.Empty,
                fileName = fileName ?? string.Empty
            });

            using StringContent content = new(payload, Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await _httpClient.PostAsync(url, content, cancellationToken);
            response.EnsureSuccessStatusCode();
        }

        public async Task WatchChatEventsAsync(
            string serverUrl,
            Action<ChatEventItem> onEvent,
            Action<Exception>? onError = null,
            CancellationToken cancellationToken = default)
        {
            long sinceSeq = 0;
            bool initialized = false;

            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (!initialized)
                    {
                        ChatEventsResponse initial = await GetChatEventsAsync(
                            serverUrl,
                            sinceSeq: 0,
                            waitMs: 0,
                            cancellationToken: cancellationToken);
                        sinceSeq = initial.LatestSeq;
                        initialized = true;
                        continue;
                    }

                    ChatEventsResponse batch = await GetChatEventsAsync(
                        serverUrl,
                        sinceSeq,
                        waitMs: 15000,
                        cancellationToken: cancellationToken);

                    if (batch.LatestSeq < sinceSeq)
                    {
                        sinceSeq = batch.LatestSeq;
                    }
                    else if (batch.LatestSeq > sinceSeq)
                    {
                        sinceSeq = batch.LatestSeq;
                    }

                    foreach (ChatEventItem item in batch.Events)
                    {
                        if (item.Seq > sinceSeq)
                        {
                            sinceSeq = item.Seq;
                        }
                        onEvent(item);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    onError?.Invoke(ex);
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }

        public Task<string> DownloadFileAsync(
            string serverUrl,
            SharedFileItem file,
            string destinationFolder,
            IProgress<TransferProgressInfo>? progress = null,
            CancellationToken cancellationToken = default)
        {
            string fallbackName = string.IsNullOrWhiteSpace(file.Name) ? $"file_{file.Id}" : file.Name;
            return DownloadFromPathAsync(
                serverUrl,
                file.DownloadPath,
                fallbackName,
                file.SizeBytes,
                destinationFolder,
                progress,
                cancellationToken);
        }

        public async Task<string> DownloadFromPathAsync(
            string serverUrl,
            string downloadPath,
            string fileName,
            long expectedSizeBytes,
            string destinationFolder,
            IProgress<TransferProgressInfo>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(destinationFolder);

            string safeFileName = Path.GetFileName(fileName);
            if (string.IsNullOrWhiteSpace(safeFileName))
            {
                safeFileName = "received_file";
            }

            string destinationPath = GetUniqueFilePath(destinationFolder, safeFileName);
            string tempPartPath = destinationPath + ".part";
            string normalizedPath = downloadPath.StartsWith('/') ? downloadPath : "/" + downloadPath;
            string url = $"{serverUrl.TrimEnd('/')}{normalizedPath}";

            try
            {
                using HttpResponseMessage response = await _httpClient.GetAsync(
                    url,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken);
                response.EnsureSuccessStatusCode();

                long totalBytes = response.Content.Headers.ContentLength ?? expectedSizeBytes;
                await using (Stream sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken))
                await using (FileStream fileStream = new(tempPartPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                {
                    byte[] buffer = new byte[81920];
                    long totalRead = 0;
                    long lastReportedBytes = 0;
                    Stopwatch stopwatch = Stopwatch.StartNew();
                    long lastTicksMs = 0;
                    int bytesRead;

                    while ((bytesRead = await sourceStream.ReadAsync(buffer, cancellationToken)) > 0)
                    {
                        await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                        totalRead += bytesRead;

                        long nowMs = stopwatch.ElapsedMilliseconds;
                        if (totalBytes > 0 && (nowMs - lastTicksMs >= 250 || totalRead >= totalBytes))
                        {
                            double dtSec = Math.Max(0.05, (nowMs - lastTicksMs) / 1000.0);
                            double speedBytesPerSec = (totalRead - lastReportedBytes) / dtSec;
                            double percent = Math.Min(100.0, (double)totalRead * 100.0 / totalBytes);
                            progress?.Report(new TransferProgressInfo(percent, FormatSpeed(speedBytesPerSec)));
                            lastTicksMs = nowMs;
                            lastReportedBytes = totalRead;
                        }
                    }
                }

                File.Move(tempPartPath, destinationPath, overwrite: true);
                progress?.Report(new TransferProgressInfo(100.0, ""));
                return destinationPath;
            }
            catch
            {
                try
                {
                    if (File.Exists(tempPartPath))
                    {
                        File.Delete(tempPartPath);
                    }
                }
                catch
                {
                }
                throw;
            }
        }

        private static string FormatSpeed(double bytesPerSec)
        {
            if (bytesPerSec <= 0) return "";
            return $"{DesktopStorageService.FormatSize((long)bytesPerSec)}/s";
        }

        private static string GetUniqueFilePath(string folder, string fileName)
        {
            string candidate = Path.Combine(folder, fileName);
            if (!File.Exists(candidate))
            {
                return candidate;
            }

            string nameWithoutExt = Path.GetFileNameWithoutExtension(fileName);
            string ext = Path.GetExtension(fileName);
            int counter = 1;

            while (File.Exists(candidate))
            {
                candidate = Path.Combine(folder, $"{nameWithoutExt} ({counter}){ext}");
                counter++;
            }

            return candidate;
        }

        private sealed class ProgressFileContent : HttpContent
        {
            private readonly FileStream _stream;
            private readonly IProgress<TransferProgressInfo>? _progress;
            private readonly CancellationToken _cancellationToken;

            public ProgressFileContent(
                FileStream stream,
                IProgress<TransferProgressInfo>? progress,
                CancellationToken cancellationToken)
            {
                _stream = stream;
                _progress = progress;
                _cancellationToken = cancellationToken;
            }

            protected override async Task SerializeToStreamAsync(Stream target, TransportContext? context)
            {
                byte[] buffer = new byte[81920];
                long totalLength = _stream.Length;
                long totalSent = 0;
                long lastBytes = 0;
                Stopwatch sw = Stopwatch.StartNew();
                long lastMs = 0;
                int bytesRead;

                _stream.Position = 0;
                while ((bytesRead = await _stream.ReadAsync(buffer, _cancellationToken)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, bytesRead), _cancellationToken);
                    totalSent += bytesRead;

                    long nowMs = sw.ElapsedMilliseconds;
                    if (totalLength > 0 && (nowMs - lastMs >= 250 || totalSent >= totalLength))
                    {
                        double dtSec = Math.Max(0.05, (nowMs - lastMs) / 1000.0);
                        double speed = (totalSent - lastBytes) / dtSec;
                        double percent = Math.Min(100.0, (double)totalSent * 100.0 / totalLength);
                        _progress?.Report(new TransferProgressInfo(percent, FormatSpeed(speed)));
                        lastMs = nowMs;
                        lastBytes = totalSent;
                    }
                }
            }

            protected override bool TryComputeLength(out long length)
            {
                length = _stream.Length;
                return true;
            }
        }
    }
}
