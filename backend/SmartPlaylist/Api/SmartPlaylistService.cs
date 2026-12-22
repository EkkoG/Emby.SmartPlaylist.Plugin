using System;
using System.Threading.Tasks;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using SmartPlaylist.Adapters;
using SmartPlaylist.Contracts;
using SmartPlaylist.Handlers.Commands;
using SmartPlaylist.Infrastructure.MessageBus;
using SmartPlaylist.Services;
using SmartPlaylist.Services.SmartPlaylist;

namespace SmartPlaylist.Api
{
    [Authenticated]
    public class SmartPlaylistService : IService, IRequiresRequest
    {
        private readonly MessageBus _messageBus;
        private readonly ISessionContext _sessionContext;
        private readonly ISmartPlaylistStore _smartPlaylistStore;
        private readonly SmartPlaylistValidator _smartPlaylistValidator;
        private readonly IFolderRepository _folderRepository;

        public SmartPlaylistService(ISessionContext sessionContext)
        {
            _sessionContext = sessionContext;

            _messageBus = Plugin.Instance.MessageBus;
            _smartPlaylistStore = Plugin.Instance.SmartPlaylistStore;
            _smartPlaylistValidator = Plugin.Instance.SmartPlaylistValidator;
            _folderRepository = Plugin.Instance.FolderRepository;
        }

        public IRequest Request { get; set; }

        public async Task<object> Post(SaveSortJobPlaylist request)
        {
            try
            {
                if (request == null)
                {
                    return ResponseDto<SmartPlaylistDto>.CreateError("Invalid playlist payload.");
                }

                var currentUser = GetUser();
                var isAdminOrApiKey = IsAdminOrApiKey(currentUser);

                if (!Guid.TryParse(request.Id, out var playlistId))
                {
                    return ResponseDto<SmartPlaylistDto>.CreateError("Invalid smart playlist identifier.");
                }

                var persistedPlaylist = await _smartPlaylistStore.GetSmartPlaylistAsync(playlistId).ConfigureAwait(false);
                if (persistedPlaylist != null)
                {
                    if (currentUser != null && !isAdminOrApiKey && persistedPlaylist.UserId != currentUser.Id)
                    {
                        throw new SecurityException("Access denied to another user's smart playlist.");
                    }
                    EnsureCollectionPrivilege(persistedPlaylist, currentUser);
                    request.UserId = persistedPlaylist.UserId;
                }
                else if (currentUser != null && !isAdminOrApiKey)
                {
                    request.UserId = currentUser.Id;
                }
                else if (request.UserId == Guid.Empty && currentUser != null)
                {
                    request.UserId = currentUser.Id;
                }

                if (currentUser != null && !isAdminOrApiKey)
                {
                    EnsureCollectionPrivilege(request, currentUser);
                    await EnsureLinkedSourceAccessAsync(request, currentUser).ConfigureAwait(false);
                }

                // Never trust client-supplied InternalId/ForceCreate; inherit from persisted state.
                if (persistedPlaylist != null)
                {
                    request.InternalId = persistedPlaylist.InternalId;
                    request.ForceCreate = !string.Equals(persistedPlaylist.SmartType, request.SmartType, StringComparison.OrdinalIgnoreCase);
                    request.OriginalSmartType = string.IsNullOrWhiteSpace(persistedPlaylist.OriginalSmartType)
                        ? persistedPlaylist.SmartType
                        : persistedPlaylist.OriginalSmartType;
                }
                else
                {
                    request.InternalId = 0;
                    request.ForceCreate = false;
                    request.OriginalSmartType = request.SmartType;
                }

                _smartPlaylistValidator.Validate(request);

                Domain.SmartPlaylist smartPlaylist = new Domain.SmartPlaylist(request);
                smartPlaylist.SortJob.LastUpdated = DateTime.Now;

                if (smartPlaylist.SortJob.Enabled && smartPlaylist.SortJob.NextUpdate == null)
                {
                    smartPlaylist.SortJob.UpdateNextUpdate();
                }

                SmartPlaylistDto dto = smartPlaylist.ToDto();
                _smartPlaylistStore.Save(dto);

                return ResponseDto<SmartPlaylistDto>.CreateSuccess(dto);
            }
            catch (SecurityException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Plugin.Instance.Logger.ErrorException("Error saving smart playlist sort configuration.", ex);
                return ResponseDto<SmartPlaylistDto>.CreateError(ex.Message);
            }
        }

        public async Task<object> Post(SaveSmartPlaylist request)
        {
            try
            {
                if (request == null)
                {
                    return ResponseDto<SmartPlaylistDto>.CreateError("Invalid playlist payload.");
                }

                var currentUser = GetUser();
                if (currentUser == null && request.UserId == Guid.Empty)
                {
                    throw new SecurityException("Authenticated user context is required.");
                }

                var isAdminOrApiKey = IsAdminOrApiKey(currentUser);
                if (!Guid.TryParse(request.Id, out var playlistId))
                {
                    return ResponseDto<SmartPlaylistDto>.CreateError("Invalid smart playlist identifier.");
                }

                var persistedPlaylist = await _smartPlaylistStore.GetSmartPlaylistAsync(playlistId).ConfigureAwait(false);
                if (persistedPlaylist != null)
                {
                    if (currentUser != null && !isAdminOrApiKey && persistedPlaylist.UserId != currentUser.Id)
                    {
                        throw new SecurityException("Access denied to another user's smart playlist.");
                    }
                    EnsureCollectionPrivilege(persistedPlaylist, currentUser);
                    request.UserId = persistedPlaylist.UserId;
                }
                else if (currentUser != null)
                {
                    request.UserId = currentUser.Id;
                }

                if (currentUser != null)
                {
                    EnsureCollectionPrivilege(request, currentUser);
                    if (!isAdminOrApiKey)
                    {
                        await EnsureLinkedSourceAccessAsync(request, currentUser).ConfigureAwait(false);
                    }
                }

                request.LastShuffleUpdate = DateTimeOffset.Now.Date;
                _smartPlaylistValidator.Validate(request);

                if (persistedPlaylist != null)
                {
                    request.InternalId = persistedPlaylist.InternalId;
                    request.ForceCreate = !string.Equals(persistedPlaylist.SmartType, request.SmartType, StringComparison.OrdinalIgnoreCase);
                    request.OriginalSmartType = string.IsNullOrWhiteSpace(persistedPlaylist.OriginalSmartType)
                        ? persistedPlaylist.SmartType
                        : persistedPlaylist.OriginalSmartType;
                }
                else
                {
                    request.InternalId = 0;
                    request.ForceCreate = false;
                    request.OriginalSmartType = request.SmartType;
                }

                request.LastUpdated = DateTime.Now;
                _smartPlaylistStore.Save(request);

                _messageBus.Publish(new UpdateSmartPlaylistCommand(playlistId, ExecutionModes.OnSave));

                return ResponseDto<SmartPlaylistDto>.CreateSuccess(request);
            }
            catch (SecurityException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Plugin.Instance.Logger.ErrorException("Error saving smart playlist.", ex);
                return ResponseDto<SmartPlaylistDto>.CreateError(ex.Message);
            }
        }

        public async Task Delete(DeleteSmartPlaylist request)
        {
            if (request == null || !Guid.TryParse(request.Id, out var playlistId))
            {
                throw new ArgumentException("Invalid smart playlist identifier.");
            }

            var currentUser = GetUser();
            var isAdminOrApiKey = IsAdminOrApiKey(currentUser);

            var playlist = await _smartPlaylistStore.GetSmartPlaylistAsync(playlistId).ConfigureAwait(false);
            if (playlist == null)
            {
                return;
            }

            if (currentUser != null && !isAdminOrApiKey && playlist.UserId != currentUser.Id)
            {
                throw new SecurityException("Access denied to another user's smart playlist.");
            }

            if (currentUser != null && !isAdminOrApiKey && string.Equals(playlist.SmartType, "collection", StringComparison.OrdinalIgnoreCase))
            {
                throw new SecurityException("Only administrators can delete global smart collections.");
            }

            try
            {
                if (!request.Keep)
                {
                    _folderRepository.Remove(SmartPlaylistAdapter.Adapt(playlist));
                }
                _smartPlaylistStore.Delete(playlist.UserId, playlistId.ToString("D"));
            }
            catch (Exception ex)
            {
                Plugin.Instance.Logger.ErrorException("Error deleting smart playlist.", ex);
                throw;
            }
        }

        public async Task<object> Get(GetAppData request)
        {
            var user = GetUser();
            if (user == null)
            {
                throw new SecurityException("Authenticated user session is required.");
            }

            var playlists = await _smartPlaylistStore.LoadPlaylistsAsync(user.Id).ConfigureAwait(false);

            return new AppDataResponse
            {
                Playlists = playlists,
                Sources = SourceDto.ForUser(user),
                Users = UserDto.ForUser(user)
            };
        }

        private static bool IsAdminOrApiKey(User user)
        {
            return user == null || (user.Policy?.IsAdministrator ?? false);
        }

        private static void EnsureCollectionPrivilege(SmartPlaylistDto dto, User user)
        {
            if (dto != null && user != null && !(user.Policy?.IsAdministrator ?? false)
                && string.Equals(dto.SmartType, "collection", StringComparison.OrdinalIgnoreCase))
            {
                throw new SecurityException("Only administrators can create or modify global smart collections.");
            }
        }

        private async Task EnsureLinkedSourceAccessAsync(SmartPlaylistDto dto, User currentUser)
        {
            if (dto == null || currentUser == null || (currentUser.Policy?.IsAdministrator ?? false))
            {
                return;
            }
            if (!string.Equals(dto.SourceType, "Smart Playlist (Execute)", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            if (dto.Source == null || !Guid.TryParse(dto.Source.Id, out var linkedId))
            {
                throw new ArgumentException("Linked Smart Playlist source is invalid.");
            }
            var linked = await _smartPlaylistStore.GetSmartPlaylistAsync(linkedId).ConfigureAwait(false);
            if (linked == null || linked.UserId != currentUser.Id)
            {
                throw new SecurityException("Access denied to another user's linked smart playlist.");
            }
        }

        private User GetUser()
        {
            return _sessionContext.GetUser(Request);
        }
    }
}
