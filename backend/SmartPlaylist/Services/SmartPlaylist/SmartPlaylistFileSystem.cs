using System;
using System.IO;
using System.Linq;
using MediaBrowser.Controller;

namespace SmartPlaylist.Services.SmartPlaylist
{
    public class SmartPlaylistFileSystem : ISmartPlaylistFileSystem
    {
        public SmartPlaylistFileSystem(IServerApplicationPaths serverApplicationPaths)
        {
            BasePath = Path.GetFullPath(Path.Combine(serverApplicationPaths.DataPath, "smartplaylists"));
        }

        public string BasePath { get; }

        public string GetOrCreateSmartPlaylistDir(Guid userId)
        {
            var path = EnsureWithinBase(Path.Combine(BasePath, userId.ToString("D")));

            if (!Directory.Exists(path)) Directory.CreateDirectory(path);

            return path;
        }

        public string GetSmartPlaylistFilePath(Guid smartPlaylistId)
        {
            if (!Directory.Exists(BasePath)) return null;
            return Directory.GetFiles(BasePath, $"{smartPlaylistId:D}.json", SearchOption.AllDirectories).FirstOrDefault();
        }

        public string[] GetSmartPlaylistFilePaths(Guid userId)
        {
            var smartPlaylistDir = GetOrCreateSmartPlaylistDir(userId);
            return Directory.GetFiles(smartPlaylistDir, "*.json");
        }

        public string[] GetAllSmartPlaylistFilePaths()
        {
            if (!Directory.Exists(BasePath)) return Array.Empty<string>();
            return Directory.GetFiles(BasePath, "*.json", SearchOption.AllDirectories);
        }

        public string GetSmartPlaylistPath(Guid userId, string playlistId)
        {
            var canonicalId = ParseCanonicalGuid(playlistId);
            var playlistsPath = GetOrCreateSmartPlaylistDir(userId);
            return EnsureWithinDir(playlistsPath, Path.Combine(playlistsPath, $"{canonicalId}.json"));
        }

        public string GetSmartPlaylistLog(Guid userId, string playlistId)
        {
            var canonicalId = ParseCanonicalGuid(playlistId);
            var playlistsPath = GetOrCreateSmartPlaylistDir(userId);
            return EnsureWithinDir(playlistsPath, Path.Combine(playlistsPath, $"{canonicalId}.log"));
        }

        public bool PlaylistFileExists(Guid userId, string playlistId)
        {
            if (!Guid.TryParse(playlistId, out _)) return false;
            return File.Exists(GetSmartPlaylistPath(userId, playlistId));
        }

        private static string ParseCanonicalGuid(string playlistId)
        {
            if (string.IsNullOrWhiteSpace(playlistId) || !Guid.TryParse(playlistId, out var parsed))
            {
                throw new ArgumentException("Invalid smart playlist identifier.", nameof(playlistId));
            }
            return parsed.ToString("D");
        }

        private string EnsureWithinBase(string candidate)
        {
            return EnsureWithinDir(BasePath, candidate);
        }

        private static string EnsureWithinDir(string rootDir, string candidate)
        {
            var fullRoot = Path.GetFullPath(rootDir);
            if (!fullRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
            {
                fullRoot += Path.DirectorySeparatorChar;
            }
            var fullCandidate = Path.GetFullPath(candidate);
            if (!fullCandidate.StartsWith(fullRoot, StringComparison.Ordinal))
            {
                throw new UnauthorizedAccessException("Resolved path escapes the allowed smart playlists directory.");
            }
            return fullCandidate;
        }
    }
}
