using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MyFi_Desktop.Models;

namespace MyFi_Desktop.Services
{
    public sealed class ShareClientService
    {
        private readonly HttpClient _httpClient = new()
        {
            Timeout = TimeSpan.FromMinutes(10)
        };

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
            string? peerName = null,
            CancellationToken cancellationToken = default)
        {
            string url = $"{serverUrl.TrimEnd('/')}/api/chat/message";
            string payload = JsonSerializer.Serialize(new
            {
                sender = "DESKTOP",
                peerName = string.IsNullOrWhiteSpace(peerName) ? Environment.MachineName : peerName,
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
                        // Skip buffered events from prior connections and only react to new events.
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
                        // Phone restarted its event channel and reset sequence numbers.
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
            IProgress<double>? progress = null,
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
            IProgress<double>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(destinationFolder);

            string safeFileName = Path.GetFileName(fileName);
            if (string.IsNullOrWhiteSpace(safeFileName))
            {
                safeFileName = "received_file";
            }

            string destinationPath = GetUniqueFilePath(destinationFolder, safeFileName);
            string normalizedPath = downloadPath.StartsWith('/') ? downloadPath : "/" + downloadPath;
            string url = $"{serverUrl.TrimEnd('/')}{normalizedPath}";

            using HttpResponseMessage response = await _httpClient.GetAsync(
                url,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();

            long totalBytes = response.Content.Headers.ContentLength ?? expectedSizeBytes;
            await using Stream sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using FileStream fileStream = new(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);

            byte[] buffer = new byte[81920];
            long totalRead = 0;
            int bytesRead;

            while ((bytesRead = await sourceStream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                totalRead += bytesRead;

                if (totalBytes > 0)
                {
                    progress?.Report(Math.Min(100.0, (double)totalRead * 100.0 / totalBytes));
                }
            }

            progress?.Report(100.0);
            return destinationPath;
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
    }
}
