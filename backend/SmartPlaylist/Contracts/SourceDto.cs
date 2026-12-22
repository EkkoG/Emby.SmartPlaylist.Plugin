using System;
using System.Linq;
using MediaBrowser.Controller.Entities;

namespace SmartPlaylist.Contracts
{
    [Serializable]
    public class SourceDto
    {
        public string Type { get; set; }
        public string Id { get; set; }
        public string Name { get; set; }

        public static SourceDto[] All => ForUser(null);

        public static SourceDto[] ForUser(User user)
        {
            var repo = Plugin.Instance?.FolderRepository;
            if (repo == null)
            {
                return Array.Empty<SourceDto>();
            }

            var playlists = repo.GetAllPlaylists(user).Select(x => new SourceDto
            {
                Type = "Playlist",
                Id = x.Id.ToString(),
                Name = x.Name
            });

            var collections = repo.GetAllCollections(user).Select(x => new SourceDto
            {
                Type = "Collection",
                Id = x.Id.ToString(),
                Name = x.Name
            });

            return playlists.Concat(collections).OrderBy(x => x.Name).ToArray();
        }
    }
}
