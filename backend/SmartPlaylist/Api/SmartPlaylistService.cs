using System;
using System.Linq;
using System.Threading.Tasks;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using SmartPlaylist.Adapters;
using SmartPlaylist.Contracts;
using SmartPlaylist.Domain.CriteriaDefinition;
using SmartPlaylist.Domain.Rule;
using SmartPlaylist.Domain.Values;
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

                // Never trust client-supplied InternalId/ForceCreate/TemplateId; inherit from persisted state.
                if (persistedPlaylist != null)
                {
                    request.InternalId = persistedPlaylist.InternalId;
                    request.ForceCreate = !string.Equals(persistedPlaylist.SmartType, request.SmartType, StringComparison.OrdinalIgnoreCase);
                    request.OriginalSmartType = string.IsNullOrWhiteSpace(persistedPlaylist.OriginalSmartType)
                        ? persistedPlaylist.SmartType
                        : persistedPlaylist.OriginalSmartType;
                    request.TemplateId = persistedPlaylist.TemplateId ?? string.Empty;
                }
                else
                {
                    request.InternalId = 0;
                    request.ForceCreate = false;
                    request.OriginalSmartType = request.SmartType;
                    request.TemplateId = string.Empty;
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
                    request.TemplateId = persistedPlaylist.TemplateId ?? string.Empty;
                }
                else
                {
                    request.InternalId = 0;
                    request.ForceCreate = false;
                    request.OriginalSmartType = request.SmartType;
                    request.TemplateId = string.Empty;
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
                RulesCriteriaDefinitions = BuildUserScopedCriteriaDefinitions(user),
                Sources = SourceDto.ForUser(user),
                Users = UserDto.ForUser(user),
                IsAdmin = user.Policy?.IsAdministrator ?? false
            };
        }

        public async Task<object> Post(PreviewSmartPlaylist request)
        {
            try
            {
                if (request == null)
                {
                    return ResponseDto<SmartPlaylistPreviewDto>.CreateError("Invalid playlist payload.");
                }

                var currentUser = GetUser();
                if (currentUser == null && request.UserId == Guid.Empty)
                {
                    throw new SecurityException("Authenticated user context is required.");
                }

                var isAdminOrApiKey = IsAdminOrApiKey(currentUser);
                if (currentUser != null && !isAdminOrApiKey)
                {
                    EnsureCollectionPrivilege(request, currentUser);
                    await EnsureLinkedSourceAccessAsync(request, currentUser).ConfigureAwait(false);
                }

                var previewService = new SmartPlaylistPreviewService(
                    _folderRepository,
                    Plugin.Instance.UserItemsProvider,
                    _smartPlaylistStore,
                    _smartPlaylistValidator);

                var preview = await previewService.PreviewAsync(request, currentUser, isAdminOrApiKey).ConfigureAwait(false);
                return ResponseDto<SmartPlaylistPreviewDto>.CreateSuccess(preview);
            }
            catch (SecurityException)
            {
                throw;
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new SecurityException(ex.Message);
            }
            catch (Exception ex)
            {
                Plugin.Instance.Logger.ErrorException("Error previewing smart playlist.", ex);
                return ResponseDto<SmartPlaylistPreviewDto>.CreateError(ex.Message);
            }
        }

        public async Task<object> Post(DistributeSmartPlaylist request)
        {
            try
            {
                var currentUser = GetUser();
                if (currentUser != null && !(currentUser.Policy?.IsAdministrator ?? false))
                {
                    throw new SecurityException("Only administrators can distribute smart playlists to other users.");
                }

                var distributeService = new SmartPlaylistDistributeService(
                    _smartPlaylistStore,
                    Plugin.Instance.UserManager,
                    _smartPlaylistValidator,
                    childId => _messageBus.Publish(new UpdateSmartPlaylistCommand(childId, ExecutionModes.OnSave)),
                    _folderRepository);

                var result = await distributeService.DistributeAsync(request).ConfigureAwait(false);
                return ResponseDto<DistributePlaylistResultDto>.CreateSuccess(result);
            }
            catch (SecurityException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Plugin.Instance.Logger.ErrorException("Error distributing smart playlist.", ex);
                return ResponseDto<DistributePlaylistResultDto>.CreateError(ex.Message);
            }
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
            if (string.Equals(dto.SourceType, "Playlist", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dto.SourceType, "Collection", StringComparison.OrdinalIgnoreCase))
            {
                if (dto.Source == null || !Guid.TryParse(dto.Source.Id, out var sourceFolderId))
                {
                    throw new ArgumentException($"Configured source {dto.SourceType} is invalid.");
                }

                var visible = string.Equals(dto.SourceType, "Playlist", StringComparison.OrdinalIgnoreCase)
                    ? _folderRepository.GetAllPlaylists(currentUser)
                    : _folderRepository.GetAllCollections(currentUser);
                if (visible == null || !visible.Any(x => x != null && x.Id == sourceFolderId))
                {
                    throw new SecurityException($"Access denied to configured source {dto.SourceType}.");
                }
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

        internal static CriteriaDefinition[] BuildUserScopedCriteriaDefinitions(User user)
        {
            var userLibs = Getter.GetLibrariesForUser(user);
            return DefinedCriteriaDefinitions.All
                .Select(def => string.Equals(def.Name, "Library", StringComparison.OrdinalIgnoreCase)
                    ? (CriteriaDefinition)new ScopedLibraryCriteriaDefinition(def, userLibs)
                    : def)
                .ToArray();
        }

        private sealed class ScopedLibraryCriteriaDefinition : CriteriaDefinition
        {
            private readonly CriteriaDefinition _inner;
            private readonly Value[] _values;
            private readonly CriteriaDefinitionType _type;

            public ScopedLibraryCriteriaDefinition(CriteriaDefinition inner, ListValue[] values)
            {
                _inner = inner;
                var safeValues = values != null && values.Length > 0 ? values : new[] { ListValue.Create("") };
                _values = safeValues.Cast<Value>().ToArray();
                _type = new ListValueDefinitionType(safeValues[0]);
            }

            public override string Name => _inner.Name;
            public override CriteriaDefinitionType Type => _type;
            public override Value[] Values => _values;
            public override bool IsUserSpecific => _inner.IsUserSpecific;
            public override Value GetValue(UserItem item) => _inner.GetValue(item);
        }

        private User GetUser()
        {
            return _sessionContext.GetUser(Request);
        }
    }
}
