using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using SmartPlaylist.Domain;
using SmartPlaylist.Extensions;
using SmartPlaylist.Handlers.Commands;
using SmartPlaylist.Services.SmartPlaylist;

namespace SmartPlaylist.Services
{
    public abstract class IFolderRepository
    {

        internal readonly ILibraryManager _libraryManager;
        internal readonly IUserManager _userManager;
        internal readonly IFolderItemsUpdater _collectionItemUpdater;
        internal readonly IFolderItemsUpdater _playListItemsUpdater;
        internal readonly ISmartPlaylistStore _playlistStore;

        public IFolderRepository(IUserManager userManager, ILibraryManager libraryManager,
        IFolderItemsUpdater collectionItemUpdater, IFolderItemsUpdater playListItemsUpdater, ISmartPlaylistStore smartPlaylistStore)
        {
            _userManager = userManager;
            _libraryManager = libraryManager;
            _collectionItemUpdater = collectionItemUpdater;
            _playListItemsUpdater = playListItemsUpdater;
            _playlistStore = smartPlaylistStore;
        }

        public IFolderRepository() { }

        internal virtual User GetUser(Guid userId)
        {
            return _userManager?.GetUserById(userId);
        }

        public abstract UserFolder GetUserPlaylistOrCollectionFolder(Domain.SmartPlaylist smartPlaylist);
        public abstract UserFolder FindCollection(Domain.SmartPlaylist smartPlaylist);
        public abstract UserFolder FindCollection(Domain.SmartPlaylist smartPlaylist, string collectionName);
        public abstract Folder FindCollectionFolder(Domain.SmartPlaylist smartPlaylist, string collectionName);
        public abstract UserFolder FindPlaylist(Domain.SmartPlaylist smartPlaylist);
        public abstract UserFolder FindPlaylist(Domain.SmartPlaylist smartPlaylist, string playlistName);
        public abstract Playlist FindPlaylistFolder(Domain.SmartPlaylist smartPlaylist, string playlistName);
        public abstract void Remove(Domain.SmartPlaylist smartPlaylist);
        public abstract BaseItem[] GetAllPlaylists();
        public abstract BaseItem[] GetAllCollections();
        public virtual BaseItem[] GetAllPlaylists(User user) => GetAllPlaylists();
        public virtual BaseItem[] GetAllCollections(User user) => GetAllCollections();
        public abstract long[] GetItemsIdsForFolderId(Guid folderId, User user);
        public abstract BaseItem[] GetItemsForFolderId(Guid folderId, User user);
        public abstract BaseItem[] GetItemsForFolderId(Domain.SmartPlaylist smartPlaylist, User user);
        public abstract Folder GetFolder(Domain.SmartPlaylist smartPlaylist);

        public abstract Task<(UserFolder, BaseItem[])> GetBaseItemsForSmartPlayList(Domain.SmartPlaylist smartPlaylist, IUserItemsProvider userItemsProvider);
    }

    public class FolderRepository : IFolderRepository
    {

        public FolderRepository(IUserManager userManager, ILibraryManager libraryManager,
            IFolderItemsUpdater collectionItemUpdater, IFolderItemsUpdater playListItemsUpdater, ISmartPlaylistStore smartPlaylistStore)
        : base(userManager, libraryManager, collectionItemUpdater, playListItemsUpdater, smartPlaylistStore) { }

        public override UserFolder GetUserPlaylistOrCollectionFolder(Domain.SmartPlaylist smartPlaylist)
        {
            return smartPlaylist.SmartType == SmartType.Playlist
                ? FindPlaylist(smartPlaylist)
                : FindCollection(smartPlaylist);
        }

        public override UserFolder FindCollection(Domain.SmartPlaylist smartPlaylist)
        {
            return FindCollection(smartPlaylist, smartPlaylist.Name);
        }
        public override UserFolder FindCollection(Domain.SmartPlaylist smartPlaylist, string collectionName)
        {
            var user = _userManager.GetUserById(smartPlaylist.UserId);

            if (smartPlaylist.ForceCreate)
                return new UserFolder(user, smartPlaylist);

            Folder folder = null;
            if (smartPlaylist.InternalId > 0)
                folder = _libraryManager.GetItemById(smartPlaylist.InternalId) as Folder;

            if (folder == null)
                folder = FindCollectionFolder(smartPlaylist, collectionName);

            return folder != null
                ? new LibraryUserFolder<Folder>(user, folder, smartPlaylist)
                : new UserFolder(user, smartPlaylist);
        }

        public override Folder FindCollectionFolder(Domain.SmartPlaylist smartPlaylist, string collectionName)
        {
            var user = _userManager.GetUserById(smartPlaylist.UserId);

            return _libraryManager.GetItemsResult(new InternalItemsQuery
            {
                Name = collectionName,
                IncludeItemTypes = new[] { "collections", "Boxset" },
                User = user ////try using the user with policy.IsAdministrator for testing               
            }).Items.OfType<Folder>().FirstOrDefault();
        }

        public override UserFolder FindPlaylist(Domain.SmartPlaylist smartPlaylist)
        {
            return FindPlaylist(smartPlaylist, smartPlaylist.Name);
        }

        public override UserFolder FindPlaylist(Domain.SmartPlaylist smartPlaylist, string playlistName)
        {
            var user = _userManager.GetUserById(smartPlaylist.UserId);

            if (smartPlaylist.ForceCreate)
                return new UserFolder(user, smartPlaylist);

            Playlist folder = null;
            if (smartPlaylist.InternalId > 0)
                folder = _libraryManager.GetItemById(smartPlaylist.InternalId) as Playlist;

            if (folder == null)
                folder = FindPlaylistFolder(smartPlaylist, playlistName);

            return folder != null
                ? new LibraryUserFolder<Playlist>(user, folder, smartPlaylist)
                : new UserFolder(user, smartPlaylist);
        }

        public override Playlist FindPlaylistFolder(Domain.SmartPlaylist smartPlaylist, string playlistName)
        {
            var user = _userManager.GetUserById(smartPlaylist.UserId);

            return _libraryManager.GetItemsResult(new InternalItemsQuery(user)
            {
                IncludeItemTypes = new[] { typeof(Playlist).Name },
                Name = playlistName,
                Recursive = true
            }).Items.OfType<Playlist>().FirstOrDefault();
        }

        public override void Remove(Domain.SmartPlaylist smartPlaylist)
        {
            if (smartPlaylist.OriginalSmartType == SmartType.Collection)
                Remove<BoxSet>(smartPlaylist, _collectionItemUpdater, GetUser(smartPlaylist.UserId), () => { return FindCollectionFolder(smartPlaylist, smartPlaylist.Name); });
            else if (smartPlaylist.OriginalSmartType == SmartType.Playlist)
                Remove<Playlist>(smartPlaylist, _playListItemsUpdater, GetUser(smartPlaylist.UserId), () => { return FindPlaylistFolder(smartPlaylist, smartPlaylist.Name); });
        }

        private void Remove<T>(Domain.SmartPlaylist smartPlaylist, IFolderItemsUpdater folderItemsUpdater, User user, Func<Folder> action) where T : Folder
        {
            BaseItem baseFolder = smartPlaylist.InternalId > 0 ? _libraryManager.GetItemById(smartPlaylist.InternalId) : action();
            if (baseFolder is T typedFolder)
            {
                LibraryUserFolder<T> folder = new LibraryUserFolder<T>(user, typedFolder, smartPlaylist);
                folderItemsUpdater.RemoveItems(folder, folder.GetItems(), new BaseItem[] { });

                try
                {
                    _libraryManager.DeleteItem(typedFolder, new DeleteOptions()
                    {
                        DeleteFileLocation = true
                    });
                }
                catch (Exception)
                {
                    _libraryManager.DeleteItems(new long[] { typedFolder.InternalId });
                }
            }
        }

        public override BaseItem[] GetAllPlaylists()
        {
            return GetAllPlaylists(null);
        }

        public override BaseItem[] GetAllPlaylists(User user)
        {
            var query = user != null ? new InternalItemsQuery(user) : new InternalItemsQuery();
            query.IncludeItemTypes = new[] { typeof(Playlist).Name };
            query.Recursive = true;
            return _libraryManager.GetItemsResult(query).Items.ToArray();
        }

        public override BaseItem[] GetAllCollections()
        {
            return GetAllCollections(null);
        }

        public override BaseItem[] GetAllCollections(User user)
        {
            var query = user != null ? new InternalItemsQuery(user) : new InternalItemsQuery();
            query.IncludeItemTypes = new[] { "collections", "Boxset" };
            query.Recursive = true;
            return _libraryManager.GetItemsResult(query).Items.ToArray();
        }

        public override BaseItem[] GetItemsForFolderId(Guid folderId, User user)
        {
            HashSet<BaseItem> results = new HashSet<BaseItem>();

            var folder = _libraryManager.GetItemById(folderId);

            if (folder is Folder f)
            {
                f.GetChildren(new InternalItemsQuery(user)
                {
                    Recursive = false
                }).ForEach(b => RecurseToChildren(b, user, results));
            }

            return results.ToArray();
        }

        private const int MaxLinkedChainDepth = 8;
        private static readonly System.Threading.AsyncLocal<HashSet<Guid>> ActiveLinkedChain =
            new System.Threading.AsyncLocal<HashSet<Guid>>();

        public override long[] GetItemsIdsForFolderId(Guid folderId, User user)
        {
            return (_libraryManager.GetItemById(folderId) as Folder)?.GetChildrenIds(new InternalItemsQuery(user)
            {
                Recursive = false
            }) ?? Array.Empty<long>();
        }

        private HashSet<BaseItem> RecurseToChildren(BaseItem item, User user, HashSet<BaseItem> current)
        {
            if (item.IsFolder)
                GetItemsForFolderId(item.Id, user).ForEach(b => current.Add(b));
            else
                current.Add(item);
            return current;
        }

        public override BaseItem[] GetItemsForFolderId(Domain.SmartPlaylist smartPlaylist, User user)
        {
            Folder folder = GetFolder(smartPlaylist);
            return folder == null ? new BaseItem[] { } : GetItemsForFolderId(folder.Id, user);
        }

        public override async Task<(UserFolder, BaseItem[])> GetBaseItemsForSmartPlayList(Domain.SmartPlaylist smartPlaylist, IUserItemsProvider userItemsProvider)
        {
            var baseFolder = GetUserPlaylistOrCollectionFolder(smartPlaylist);

            if (string.Equals(smartPlaylist.SourceType, "Playlist", StringComparison.OrdinalIgnoreCase)
                || string.Equals(smartPlaylist.SourceType, "Collection", StringComparison.OrdinalIgnoreCase))
            {
                if (smartPlaylist.Source == null || !Guid.TryParse(smartPlaylist.Source.Id, out var sourceFolderId))
                {
                    throw new InvalidOperationException("Configured source playlist or collection identifier is missing or invalid.");
                }
                smartPlaylist.Log($"Source is {smartPlaylist.Source.Name} [{smartPlaylist.SourceType}] ");
                return (baseFolder, GetItemsForFolderId(sourceFolderId, baseFolder.User));
            }
            else if (string.Equals(smartPlaylist.SourceType, "Smart Playlist (Execute)", StringComparison.OrdinalIgnoreCase))
            {
                if (smartPlaylist.Source == null || !Guid.TryParse(smartPlaylist.Source.Id, out var linkedId))
                {
                    throw new InvalidOperationException("Linked Smart Playlist source is missing or invalid.");
                }

                var previousChain = ActiveLinkedChain.Value;
                var visited = previousChain != null ? new HashSet<Guid>(previousChain) : new HashSet<Guid>();
                visited.Add(smartPlaylist.Id);
                if (visited.Contains(linkedId))
                {
                    throw new InvalidOperationException($"Circular Smart Playlist chain detected referencing '{linkedId:D}'.");
                }
                if (visited.Count > MaxLinkedChainDepth)
                {
                    throw new InvalidOperationException($"Smart Playlist chain exceeded maximum depth ({MaxLinkedChainDepth}).");
                }

                var linkedPlaylistDto = await _playlistStore.GetSmartPlaylistAsync(linkedId).ConfigureAwait(false);
                if (linkedPlaylistDto == null)
                {
                    throw new InvalidOperationException("Base linked playlist was not found.");
                }
                if (linkedPlaylistDto.UserId != smartPlaylist.UserId && !(baseFolder.User?.Policy?.IsAdministrator ?? false))
                {
                    throw new UnauthorizedAccessException("Access denied to another user's linked smart playlist.");
                }

                smartPlaylist.Log($"Source is {smartPlaylist.Source.Name} [{smartPlaylist.SourceType}] ");
                smartPlaylist.Log($"Executing base linked playlist: {smartPlaylist.Source.Name}");
                try
                {
                    ActiveLinkedChain.Value = visited;
                    await Plugin.Instance.SmartPlaylistCommandHandler
                        .HandleAsync(new UpdateSmartPlaylistCommand(linkedId, ExecutionModes.LinkedAsSource))
                        .ConfigureAwait(false);
                }
                finally
                {
                    ActiveLinkedChain.Value = previousChain;
                }
                smartPlaylist.Log("Base linked playlist execution completed.");

                var refreshedDto = await _playlistStore.GetSmartPlaylistAsync(linkedId).ConfigureAwait(false) ?? linkedPlaylistDto;
                if (refreshedDto.InternalId == -1)
                {
                    return (baseFolder, Array.Empty<BaseItem>());
                }

                Domain.SmartPlaylist linkedSmartPlaylist = new Domain.SmartPlaylist(refreshedDto);
                return (baseFolder, GetItemsForFolderId(linkedSmartPlaylist, baseFolder.User));
            }
            else
            {
                bool isShuffleMonitorNotDue = smartPlaylist.IsShuffleUpdateType
                    && smartPlaylist.MonitorMode
                    && !smartPlaylist.IsShuffleDue();
                if ((isShuffleMonitorNotDue || (smartPlaylist.UpdateType == UpdateType.Live && userItemsProvider == null))
                    && smartPlaylist.InternalId > 0
                    && baseFolder is LibraryUserFolder<Playlist>)
                {
                    smartPlaylist.Log($"Source is {smartPlaylist.Name} {(smartPlaylist.IsShuffleUpdateType ? "[Shuffle:Monitor]" : "[Live]")}");
                    return (baseFolder, GetItemsForFolderId(smartPlaylist, baseFolder.User));
                }
                else
                {
                    smartPlaylist.Log($"Source is [{string.Join(", ", Const.SupportedItemTypeNames)}]");
                    return (baseFolder, userItemsProvider?.GetItems(baseFolder.User, Const.SupportedItemTypeNames).ToArray());
                }
            }
        }

        public override Folder GetFolder(Domain.SmartPlaylist smartPlaylist)
        {
            return smartPlaylist.SmartType == SmartType.Playlist ?
                FindPlaylistFolder(smartPlaylist, smartPlaylist.Name) :
                FindCollectionFolder(smartPlaylist, smartPlaylist.Name);
        }
    }
}