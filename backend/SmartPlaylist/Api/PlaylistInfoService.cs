using System;
using System.Linq;
using System.Threading.Tasks;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using SmartPlaylist.Contracts;
using SmartPlaylist.Handlers.Commands;
using SmartPlaylist.Services.SmartPlaylist;

namespace SmartPlaylist.Api
{
    [Authenticated]
    public class PlaylistInfoService : IService, IRequiresRequest
    {
        private readonly ISessionContext _sessionContext;

        public PlaylistInfoService(ISessionContext sessionContext)
        {
            _sessionContext = sessionContext;
        }

        public IRequest Request { get; set; }

        public async Task<object> Get(GetPlaylistItems request)
        {
            if (request == null || !Guid.TryParse(request.Id, out var playlistId))
            {
                throw new ArgumentException("Invalid smart playlist identifier.");
            }

            var persistedPlaylist = await Plugin.Instance.SmartPlaylistStore
                .GetSmartPlaylistAsync(playlistId)
                .ConfigureAwait(false);

            if (persistedPlaylist == null)
            {
                return "{}";
            }

            EnsureCanAccess(persistedPlaylist);
            return GetInfo(persistedPlaylist);
        }

        public ResponseDto<HierarchyStringDto> Post(ExplainPlaylistRules request)
        {
            try
            {
                if (request == null || !SmartPlaylistValidator.ValidateCriteriaEmpty(request))
                    throw new Exception("Criteria missing a value.");

                var currentUser = _sessionContext.GetUser(Request);
                if (currentUser != null)
                {
                    request.UserId = currentUser.Id;
                }

                Domain.SmartPlaylist smartPlaylist = new Domain.SmartPlaylist(request);
                return ResponseDto<HierarchyStringDto>.CreateSuccess(smartPlaylist.ExplainRules(UserDto.ForUser(currentUser)));
            }
            catch (Exception ex)
            {
                return ResponseDto<HierarchyStringDto>.CreateError($"Error translating: {ex.Message}");
            }
        }

        private SmartPlaylistInfoDto GetInfo(SmartPlaylistDto dto)
        {
            SmartPlaylistInfoDto smartPlaylistInfo = SmartPlaylistInfoDto.FromSmartPlaylist(dto);
            var folder = Plugin.Instance.FolderRepository.GetUserPlaylistOrCollectionFolder(new Domain.SmartPlaylist(dto));
            smartPlaylistInfo.Items = folder.GetItems().Select(x => x.Name).ToArray();
            return smartPlaylistInfo;
        }

        public async Task<object> Post(ExecutePlaylist request)
        {
            if (request == null || !Guid.TryParse(request.Id, out var playlistId))
            {
                throw new ArgumentException("Invalid smart playlist identifier.");
            }

            var smartPlaylist = await Plugin.Instance.SmartPlaylistStore
                .GetSmartPlaylistAsync(playlistId)
                .ConfigureAwait(false);

            if (smartPlaylist == null)
            {
                throw new ResourceNotFoundException("Smart playlist not found.");
            }

            EnsureCanAccess(smartPlaylist);

            // Publish through MessageBus instead of an unguarded async void thread so exceptions
            // cannot crash the Emby process and updates remain serialized.
            Plugin.Instance.MessageBus.Publish(new UpdateSmartPlaylistCommand(playlistId, ExecutionModes.Manual));

            return GetInfo(smartPlaylist);
        }

        private void EnsureCanAccess(SmartPlaylistDto playlist)
        {
            var currentUser = _sessionContext.GetUser(Request);
            if (currentUser != null && !(currentUser.Policy?.IsAdministrator ?? false) && playlist.UserId != currentUser.Id)
            {
                throw new SecurityException("Access denied to another user's smart playlist.");
            }
        }
    }
}
