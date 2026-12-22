using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SmartPlaylist.Contracts;
using SmartPlaylist.Infrastructure;

namespace SmartPlaylist.Services.SmartPlaylist
{
    public class CacheableSmartPlaylistStore : ISmartPlaylistStore
    {
        private readonly ISmartPlaylistStore _decorated;
        private readonly MemCache _memCache;

        public CacheableSmartPlaylistStore(ISmartPlaylistStore decorated)
        {
            _decorated = decorated;
            _memCache = new MemCache();
        }

        public async Task<SmartPlaylistDto> GetSmartPlaylistAsync(Guid smartPlaylistId)
        {
            var idStr = smartPlaylistId.ToString("D");
            return (await GetAllCachedSmartPlaylistAsync().ConfigureAwait(false))
                .FirstOrDefault(x => string.Equals(x.Id, idStr, StringComparison.OrdinalIgnoreCase));
        }

        public async Task<SmartPlaylistDto[]> LoadPlaylistsAsync(Guid userId)
        {
            return (await GetAllCachedSmartPlaylistAsync().ConfigureAwait(false))
                .Where(x => x.UserId == userId)
                .OrderBy(x => x.Name)
                .ToArray();
        }

        public async Task<SmartPlaylistDto[]> GetAllSmartPlaylistsAsync()
        {
            return await GetAllCachedSmartPlaylistAsync().ConfigureAwait(false);
        }

        public void Save(SmartPlaylistDto smartPlaylist)
        {
            _decorated.Save(smartPlaylist);
            _memCache.Set(CacheKey(smartPlaylist.Id), smartPlaylist);
        }

        public void Delete(Guid userId, string smartPlaylistId)
        {
            _decorated.Delete(userId, smartPlaylistId);
            _memCache.Remove(CacheKey(smartPlaylistId));
        }

        private async Task<SmartPlaylistDto[]> GetAllCachedSmartPlaylistAsync()
        {
            return (await _memCache.GetOrCreateManyAsync(async () =>
                {
                    var all = await _decorated.GetAllSmartPlaylistsAsync().ConfigureAwait(false);
                    var map = new Dictionary<object, object>();
                    foreach (var dto in all)
                    {
                        if (dto == null || string.IsNullOrWhiteSpace(dto.Id))
                        {
                            continue;
                        }
                        var key = CacheKey(dto.Id);
                        if (map.ContainsKey(key))
                        {
                            Plugin.Instance?.Logger?.Warn(
                                "Duplicate SmartPlaylist Id '{0}' found across users; keeping first entry to prevent cache failure.",
                                dto.Id);
                            continue;
                        }
                        map[key] = dto;
                    }
                    return map;
                }, Const.GetAllSmartPlaylistsCacheExpiration).ConfigureAwait(false))
                .OfType<SmartPlaylistDto>()
                .ToArray();
        }

        private static string CacheKey(string id)
        {
            return Guid.TryParse(id, out var parsed) ? parsed.ToString("D") : (id ?? string.Empty).ToLowerInvariant();
        }

        public bool Exists(Guid userId, string smartPlaylistId)
        {
            return _decorated.Exists(userId, smartPlaylistId);
        }

        public async Task WriteToLogAsync(Domain.SmartPlaylist smartPlaylist)
        {
            await _decorated.WriteToLogAsync(smartPlaylist).ConfigureAwait(false);
        }

        public Stream GetLogFileStream(Guid userId, string smartPlaylistId)
        {
            return _decorated.GetLogFileStream(userId, smartPlaylistId);
        }

        public string GetLogFilePath(Guid userId, string smartPlaylistId)
        {
            return _decorated.GetLogFilePath(userId, smartPlaylistId);
        }

        public async Task<string> ExportAsync(string[] smartPlaylistIds)
        {
            return await _decorated.ExportAsync(smartPlaylistIds).ConfigureAwait(false);
        }

        public async Task<string> ExportAsync(IEnumerable<(Guid UserId, string Id)> entries)
        {
            return await _decorated.ExportAsync(entries).ConfigureAwait(false);
        }

        public void Delete(string path)
        {
            _decorated.Delete(path);
        }

        public async Task<string> ImportAsync(byte[] fileData, Guid userId, bool allowCollections = true)
        {
            try
            {
                return await _decorated.ImportAsync(fileData, userId, allowCollections).ConfigureAwait(false);
            }
            finally
            {
                // Invalidate after disk writes complete so concurrent readers do not cache partial state.
                _memCache.Invalidate();
            }
        }
    }
}
