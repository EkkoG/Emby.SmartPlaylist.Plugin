using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Entities;
using SmartPlaylist.Comparers;
using SmartPlaylist.Handlers.Commands;
using SmartPlaylist.Infrastructure.MessageBus;
using SmartPlaylist.Infrastructure.Queue;

namespace SmartPlaylist
{
    public class EntryPoint : IServerEntryPoint
    {
        private readonly ILibraryManager _libraryManager;
        private readonly MessageBus _messageBus;
        private readonly AutoDequeueQueue<BaseItem> _updatedItemsQueue;
        private readonly IUserDataManager _userDataManager;

        public EntryPoint(IUserDataManager userDataManager,
            ILibraryManager libraryManager)
        {
            _userDataManager = userDataManager;
            _libraryManager = libraryManager;

            _messageBus = Plugin.Instance.MessageBus;
            _updatedItemsQueue = new AutoDequeueQueue<BaseItem>(OnDequeue, Const.UpdatedItemsQueueConfig);
        }

        public void Run()
        {
            _userDataManager.UserDataSaved += _userDataManager_UserDataSaved;
            _libraryManager.ItemAdded += libraryManager_ItemAdded;
            _libraryManager.ItemUpdated += libraryManager_ItemUpdated;
        }

        public void Dispose()
        {
            _userDataManager.UserDataSaved -= _userDataManager_UserDataSaved;
            _libraryManager.ItemAdded -= libraryManager_ItemAdded;
            _libraryManager.ItemUpdated -= libraryManager_ItemUpdated;
            _updatedItemsQueue.Dispose();
        }

        private void OnDequeue(IEnumerable<BaseItem> items)
        {
            var distinctItems = items?.Where(x => x != null).Distinct(new BaseItemEqualByInternalId()).ToArray();
            if (distinctItems == null || distinctItems.Length == 0)
            {
                return;
            }
            _messageBus.Publish(new UpdateAllSmartPlaylistsCommand(distinctItems));
        }

        private void libraryManager_ItemAdded(object sender, ItemChangeEventArgs e)
        {
            if (e?.Item != null && Const.ListenForChangeItemTypes.Contains(e.Item.GetType()) &&
                !_updatedItemsQueue.Items.Any(x => x.InternalId == e.Item.InternalId))
                _updatedItemsQueue.Enqueue(e.Item);
        }

        private void libraryManager_ItemUpdated(object sender, ItemChangeEventArgs e)
        {
            if (e?.Item != null && Const.ListenForChangeItemTypes.Contains(e.Item.GetType()) &&
                !_updatedItemsQueue.Items.Any(x => x.InternalId == e.Item.InternalId))
                _updatedItemsQueue.Enqueue(e.Item);
        }

        private void _userDataManager_UserDataSaved(object sender, UserDataSaveEventArgs e)
        {
            if (e?.Item == null)
            {
                return;
            }

            if (e.SaveReason == UserDataSaveReason.PlaybackFinished ||
                e.SaveReason == UserDataSaveReason.UpdateUserRating || e.SaveReason == UserDataSaveReason.TogglePlayed)
            {
                if (Const.ListenForChangeItemTypes.Contains(e.Item.GetType()))
                {
                    // Do not mutate shared BaseItem properties (CustomRating/IsFavorite/PlayCount);
                    // criteria evaluation reads per-user state from UserDataManager directly.
                    _updatedItemsQueue.Enqueue(e.Item);
                }
            }
        }
    }
}
