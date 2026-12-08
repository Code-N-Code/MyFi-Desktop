using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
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

        public async Task<string> DownloadFileAsync(
            string serverUrl,
            SharedFileItem file,
            string destinationFolder,
            IProgress<double>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(destinationFolder);

            string safeFileName = Path.GetFileName(file.Name);
            if (string.IsNullOrWhiteSpace(safeFileName))
            {
                safeFileName = $"file_{file.Id}";
            }

            string destinationPath = GetUniqueFilePath(destinationFolder, safeFileName);
            string url = $"{serverUrl.TrimEnd('/')}{file.DownloadPath}";

            using HttpResponseMessage response = await _httpClient.GetAsync(
                url,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();

            long totalBytes = response.Content.Headers.ContentLength ?? file.SizeBytes;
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
