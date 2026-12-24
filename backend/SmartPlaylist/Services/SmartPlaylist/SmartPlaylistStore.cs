using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading.Tasks;
using MediaBrowser.Model.Serialization;
using SmartPlaylist.Contracts;

namespace SmartPlaylist.Services.SmartPlaylist
{
    public class SmartPlaylistStore : ISmartPlaylistStore
    {
        public const int MaxImportEntries = 200;
        public const int MaxImportEntryBytes = 1024 * 1024;
        public const long MaxImportTotalBytes = 10L * 1024 * 1024;

        private readonly ISmartPlaylistFileSystem _fileSystem;
        private readonly IJsonSerializer _jsonSerializer;
        private readonly object _writeLock = new object();

        public SmartPlaylistStore(IJsonSerializer jsonSerializer, ISmartPlaylistFileSystem fileSystem)
        {
            _jsonSerializer = jsonSerializer;
            _fileSystem = fileSystem;
        }

        public async Task<SmartPlaylistDto> GetSmartPlaylistAsync(Guid smartPlaylistId)
        {
            var fileName = _fileSystem.GetSmartPlaylistFilePath(smartPlaylistId);
            if (string.IsNullOrEmpty(fileName))
            {
                return null;
            }
            return await LoadPlaylistAsync(fileName).ConfigureAwait(false);
        }

        public async Task<SmartPlaylistDto[]> LoadPlaylistsAsync(Guid userId)
        {
            var deserializeTasks = _fileSystem.GetSmartPlaylistFilePaths(userId).Select(LoadPlaylistAsync).ToArray();

            await Task.WhenAll(deserializeTasks).ConfigureAwait(false);

            return deserializeTasks.Where(x => x.Result != null).Select(x => x.Result).OrderBy(x => x.Name).ToArray();
        }

        public async Task<SmartPlaylistDto[]> GetAllSmartPlaylistsAsync()
        {
            var deserializeTasks = _fileSystem.GetAllSmartPlaylistFilePaths().Select(LoadPlaylistAsync).ToArray();

            await Task.WhenAll(deserializeTasks).ConfigureAwait(false);

            return deserializeTasks.Where(x => x.Result != null).Select(x => x.Result).ToArray();
        }

        public void Save(SmartPlaylistDto smartPlaylist)
        {
            var filePath = _fileSystem.GetSmartPlaylistPath(smartPlaylist.UserId, smartPlaylist.Id);
            var tempPath = $"{filePath}.tmp.{Guid.NewGuid():N}";
            lock (_writeLock)
            {
                try
                {
                    _jsonSerializer.SerializeToFile(smartPlaylist, tempPath);
                    ReplaceFileAtomically(tempPath, filePath);
                }
                finally
                {
                    if (File.Exists(tempPath))
                    {
                        try { File.Delete(tempPath); } catch { }
                    }
                }
            }
        }

        private static void ReplaceFileAtomically(string tempPath, string targetPath)
        {
            if (File.Exists(targetPath))
            {
                try
                {
                    File.Replace(tempPath, targetPath, null);
                    return;
                }
                catch (PlatformNotSupportedException)
                {
                }
                catch (IOException)
                {
                }
                File.Delete(targetPath);
            }
            File.Move(tempPath, targetPath);
        }

        public void Delete(Guid userId, string smartPlaylistId)
        {
            lock (_writeLock)
            {
                var filePath = _fileSystem.GetSmartPlaylistPath(userId, smartPlaylistId);
                if (File.Exists(filePath))
                    File.Delete(filePath);
                var logPath = _fileSystem.GetSmartPlaylistLog(userId, smartPlaylistId);
                if (File.Exists(logPath))
                    File.Delete(logPath);
            }
        }

        private async Task<SmartPlaylistDto> LoadPlaylistAsync(string filePath)
        {
            try
            {
                using (var reader = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096,
                    FileOptions.Asynchronous))
                {
                    var res = await _jsonSerializer.DeserializeFromStreamAsync<SmartPlaylistDto>(reader)
                        .ConfigureAwait(false);
                    if (res == null)
                        throw new SerializationException("Deserialized playlist was null.");
                    return res;
                }
            }
            catch (IOException ex)
            {
                // Never quarantine valid playlists on transient filesystem or sharing errors.
                Logger.Instance?.LogError(new Exception($"Transient I/O error loading playlist {Path.GetFileName(filePath)}: {ex.Message}", ex));
                return null;
            }
            catch (UnauthorizedAccessException ex)
            {
                Logger.Instance?.LogError(new Exception($"Permission error loading playlist {Path.GetFileName(filePath)}: {ex.Message}", ex));
                return null;
            }
            catch (Exception ex)
            {
                MoveToFailed(filePath);
                Logger.Instance?.LogError(new Exception($"Failed to parse playlist {Path.GetFileName(filePath)}: {ex.Message}", ex));
                return null;
            }
        }

        private void MoveToFailed(string filePath)
        {
            try
            {
                if (!File.Exists(filePath)) return;
                FileInfo fileInfo = new FileInfo(filePath);
                var failed = Path.Combine(fileInfo.DirectoryName,
                    Path.GetFileNameWithoutExtension(filePath) + ".failed");
                if (File.Exists(failed))
                    File.Delete(failed);
                File.Move(filePath, failed);
            }
            catch (Exception ex)
            {
                Logger.Instance?.LogError(new Exception($"Failed to quarantine corrupt playlist {Path.GetFileName(filePath)}: {ex.Message}", ex));
            }
        }

        public bool Exists(Guid userId, string smartPlaylistId)
        {
            return _fileSystem.PlaylistFileExists(userId, smartPlaylistId);
        }

        public async Task WriteToLogAsync(Domain.SmartPlaylist smartPlaylist)
        {
            var filePath = _fileSystem.GetSmartPlaylistLog(smartPlaylist.UserId, smartPlaylist.Id.ToString("D"));
            var tempPath = $"{filePath}.tmp.{Guid.NewGuid():N}";
            try
            {
                using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
                using (var tw = new StreamWriter(fs))
                {
                    for (int i = 0; i < smartPlaylist.LogEntries.Count; i++)
                    {
                        await tw.WriteLineAsync(smartPlaylist.LogEntries[i]).ConfigureAwait(false);
                    }
                    await tw.FlushAsync().ConfigureAwait(false);
                }
                lock (_writeLock)
                {
                    ReplaceFileAtomically(tempPath, filePath);
                }
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { }
                }
            }
        }

        public Stream GetLogFileStream(Guid userId, string smartPlaylistId)
        {
            return new FileStream(GetLogFilePath(userId, smartPlaylistId), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }

        public string GetLogFilePath(Guid userId, string smartPlaylistId)
        {
            var filePath = _fileSystem.GetSmartPlaylistLog(userId, smartPlaylistId);
            if (!File.Exists(filePath))
                throw new FileNotFoundException("Log file does not exist.");
            return filePath;
        }

        public Task<string> ExportAsync(string[] smartPlaylistIds)
        {
            var allowedIds = new HashSet<string>(
                (smartPlaylistIds ?? Array.Empty<string>())
                    .Where(id => Guid.TryParse(id, out _))
                    .Select(id => Guid.Parse(id).ToString("D")),
                StringComparer.OrdinalIgnoreCase);

            var paths = _fileSystem.GetAllSmartPlaylistFilePaths()
                .Where(p => allowedIds.Contains(Path.GetFileNameWithoutExtension(p)))
                .Select(x => new FileInfo(x))
                .ToArray();

            return ExportFilesToTempZip(paths);
        }

        public Task<string> ExportAsync(IEnumerable<(Guid UserId, string Id)> entries)
        {
            var paths = new List<FileInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries ?? Array.Empty<(Guid UserId, string Id)>())
            {
                if (!Guid.TryParse(entry.Id, out var parsed)) continue;
                var fullPath = _fileSystem.GetSmartPlaylistPath(entry.UserId, parsed.ToString("D"));
                if (File.Exists(fullPath) && seen.Add(fullPath))
                {
                    paths.Add(new FileInfo(fullPath));
                }
            }
            return ExportFilesToTempZip(paths);
        }

        private static Task<string> ExportFilesToTempZip(IEnumerable<FileInfo> paths)
        {
            var tempPath = Path.Combine(Path.GetTempPath(), $"Export-{Guid.NewGuid():N}.zip");
            using (FileStream zipFile = File.Open(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(zipFile, ZipArchiveMode.Create, true))
            {
                var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in paths)
                {
                    if (usedNames.Add(path.Name))
                    {
                        archive.CreateEntryFromFile(path.FullName, path.Name);
                    }
                }
            }

            return Task.FromResult<string>(tempPath);
        }

        public void Delete(string path)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
                File.Delete(path);
        }

        public async Task<string> ImportAsync(byte[] fileData, Guid userId, bool allowCollections = true)
        {
            if (fileData == null || fileData.Length < 4)
            {
                throw new ArgumentException("Invalid zip archive.");
            }

            (int add, int update, int fail) stats = (0, 0, 0);
            var validator = new SmartPlaylistValidator();
            long totalDecompressedBytes = 0;

            using (var ms = new MemoryStream(fileData, writable: false))
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: true))
            {
                if (archive.Entries.Count > MaxImportEntries)
                {
                    throw new InvalidOperationException($"Zip archive contains too many entries (maximum {MaxImportEntries}).");
                }

                foreach (var entry in archive.Entries)
                {
                    // Skip directory entries safely.
                    if (string.IsNullOrEmpty(entry.Name) && entry.FullName.EndsWith("/", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    try
                    {
                        // Block Zip Slip and non-JSON payloads: require a flat .json filename without separators or traversal.
                        if (entry.FullName.Contains("..")
                            || entry.FullName.Contains("/")
                            || entry.FullName.Contains("\\")
                            || !entry.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                        {
                            stats.fail++;
                            continue;
                        }

                        byte[] entryBytes = await ReadBoundedEntryAsync(entry, MaxImportEntryBytes).ConfigureAwait(false);
                        totalDecompressedBytes += entryBytes.Length;
                        if (totalDecompressedBytes > MaxImportTotalBytes)
                        {
                            throw new InvalidOperationException("Zip archive exceeds maximum allowed uncompressed size.");
                        }

                        SmartPlaylistDto smartPlaylistDto;
                        using (var entryStream = new MemoryStream(entryBytes, writable: false))
                        {
                            smartPlaylistDto = await _jsonSerializer
                                .DeserializeFromStreamAsync<SmartPlaylistDto>(entryStream)
                                .ConfigureAwait(false);
                        }

                        if (smartPlaylistDto == null)
                        {
                            stats.fail++;
                            continue;
                        }

                        if (!allowCollections && string.Equals(smartPlaylistDto.SmartType, "collection", StringComparison.OrdinalIgnoreCase))
                        {
                            stats.fail++;
                            continue;
                        }

                        // Ensure imported Id is a canonical Guid and never collides with another user's playlist.
                        Guid targetId;
                        if (!Guid.TryParse(smartPlaylistDto.Id, out targetId))
                        {
                            targetId = Guid.NewGuid();
                        }

                        var existingGlobalPath = _fileSystem.GetSmartPlaylistFilePath(targetId);
                        var expectedUserPath = _fileSystem.GetSmartPlaylistPath(userId, targetId.ToString("D"));
                        if (!string.IsNullOrEmpty(existingGlobalPath)
                            && !string.Equals(Path.GetFullPath(existingGlobalPath), Path.GetFullPath(expectedUserPath), StringComparison.OrdinalIgnoreCase))
                        {
                            // Another user already owns this Id: assign a fresh Id to prevent cross-user cache collision.
                            targetId = Guid.NewGuid();
                            expectedUserPath = _fileSystem.GetSmartPlaylistPath(userId, targetId.ToString("D"));
                        }

                        smartPlaylistDto.Id = targetId.ToString("D");
                        smartPlaylistDto.UserId = userId;
                        smartPlaylistDto.ForceCreate = false;
                        smartPlaylistDto.OriginalSmartType = smartPlaylistDto.SmartType;

                        validator.Validate(smartPlaylistDto);

                        SmartPlaylistDto persistedPL = File.Exists(expectedUserPath)
                            ? await LoadPlaylistAsync(expectedUserPath).ConfigureAwait(false)
                            : null;

                        if (persistedPL != null)
                        {
                            smartPlaylistDto.InternalId = persistedPL.InternalId;
                            smartPlaylistDto.TemplateId = persistedPL.TemplateId ?? string.Empty;
                            stats.update++;
                        }
                        else
                        {
                            smartPlaylistDto.InternalId = -1;
                            smartPlaylistDto.TemplateId = string.Empty;
                            stats.add++;
                        }

                        Save(smartPlaylistDto);
                    }
                    catch (InvalidOperationException)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        stats.fail++;
                    }
                }
            }

            return $"Added: {stats.add}, Updated: {stats.update}, Failed: {stats.fail}";
        }

        private static async Task<byte[]> ReadBoundedEntryAsync(ZipArchiveEntry entry, int maxBytes)
        {
            using (var source = entry.Open())
            using (var buffer = new MemoryStream())
            {
                var chunk = new byte[8192];
                int read;
                int total = 0;
                while ((read = await source.ReadAsync(chunk, 0, chunk.Length).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > maxBytes)
                    {
                        throw new InvalidOperationException("Zip entry exceeds maximum allowed size.");
                    }
                    buffer.Write(chunk, 0, read);
                }
                return buffer.ToArray();
            }
        }
    }
}
