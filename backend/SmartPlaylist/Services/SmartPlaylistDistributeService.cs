using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using SmartPlaylist.Contracts;
using SmartPlaylist.Domain.CriteriaDefinition;
using SmartPlaylist.Handlers.Commands;
using SmartPlaylist.Services.SmartPlaylist;

namespace SmartPlaylist.Services
{
    /// <summary>
    /// Admin-only service that distributes or syncs a master Playlist rule template to multiple Emby users,
    /// isolating each copy under the target user's UserId and rebinding user-specific criteria.
    /// </summary>
    public class SmartPlaylistDistributeService
    {
        private static readonly SemaphoreSlim DistributeLock = new SemaphoreSlim(1, 1);

        private readonly ISmartPlaylistStore _store;
        private readonly IUserManager _userManager;
        private readonly SmartPlaylistValidator _validator;
        private readonly Action<Guid> _enqueueExecution;
        private readonly IFolderRepository _folderRepository;

        public SmartPlaylistDistributeService(
            ISmartPlaylistStore store,
            IUserManager userManager,
            SmartPlaylistValidator validator,
            Action<Guid> enqueueExecution,
            IFolderRepository folderRepository = null)
        {
            _store = store;
            _userManager = userManager;
            _validator = validator;
            _enqueueExecution = enqueueExecution;
            _folderRepository = folderRepository;
        }

        public async Task<DistributePlaylistResultDto> DistributeAsync(DistributePlaylistRequest request)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request), "Distribute request is required.");
            }

            if (!Guid.TryParse(request.SourcePlaylistId, out var sourceId))
            {
                throw new ArgumentException("Invalid source smart playlist identifier.");
            }

            var targetGuids = (request.TargetUserIds ?? Array.Empty<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => Guid.TryParse(x.Trim(), out var g) ? (Guid?)g : null)
                .Where(g => g.HasValue && g.Value != Guid.Empty)
                .Select(g => g.Value)
                .Distinct()
                .ToArray();

            if (targetGuids.Length == 0)
            {
                throw new ArgumentException("At least one valid target user must be selected.");
            }

            await DistributeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                var source = await _store.GetSmartPlaylistAsync(sourceId).ConfigureAwait(false);
                if (source == null)
                {
                    throw new InvalidOperationException("Source smart playlist was not found.");
                }

                if (string.Equals(source.SmartType, "collection", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("Collections are server-wide and cannot be distributed per user. Change type to Playlist first.");
                }

                if (string.Equals(source.SourceType, "Smart Playlist (Execute)", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(source.SourceType, "Playlist", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("Cannot distribute playlists backed by a user-private Playlist or Smart Playlist source. Use 'Media Items' or 'Collection' source.");
                }

                var nameTemplate = string.IsNullOrWhiteSpace(request.NameTemplate) ? "{Name}" : request.NameTemplate.Trim();
                var result = new DistributePlaylistResultDto();
                var targetResults = new List<DistributeTargetResultDto>();

                foreach (var targetUserId in targetGuids)
                {
                    var targetUser = _userManager?.GetUserById(targetUserId);
                    if (targetUser == null)
                    {
                        result.SkippedCount++;
                        targetResults.Add(new DistributeTargetResultDto
                        {
                            UserId = targetUserId.ToString("D"),
                            UserName = string.Empty,
                            Action = "skipped",
                            Message = "User not found."
                        });
                        continue;
                    }

                    if (targetUserId == source.UserId)
                    {
                        result.SkippedCount++;
                        targetResults.Add(new DistributeTargetResultDto
                        {
                            UserId = targetUserId.ToString("D"),
                            UserName = targetUser.Name,
                            PlaylistId = source.Id,
                            PlaylistName = source.Name,
                            Action = "skipped",
                            Message = "Skipped source playlist owner."
                        });
                        continue;
                    }

                    var existingUserPlaylists = await _store.LoadPlaylistsAsync(targetUserId).ConfigureAwait(false)
                        ?? Array.Empty<SmartPlaylistDto>();
                    var existingChild = existingUserPlaylists.FirstOrDefault(p =>
                        p != null && string.Equals(p.TemplateId, source.Id, StringComparison.OrdinalIgnoreCase));

                    string resolvedName = ResolveDistributedName(nameTemplate, source.Name, targetUser.Name);
                    bool isUpdate = existingChild != null;

                    if (!isUpdate)
                    {
                        bool smartNameConflict = existingUserPlaylists.Any(p =>
                            p != null && string.Equals(p.Name, resolvedName, StringComparison.OrdinalIgnoreCase));
                        bool embyPlaylistConflict = false;
                        if (!smartNameConflict && _folderRepository != null)
                        {
                            var embyPlaylists = _folderRepository.GetAllPlaylists(targetUser) ?? Array.Empty<BaseItem>();
                            embyPlaylistConflict = embyPlaylists.Any(p =>
                                p != null && string.Equals(p.Name, resolvedName, StringComparison.OrdinalIgnoreCase));
                        }

                        if (smartNameConflict || embyPlaylistConflict)
                        {
                            result.SkippedCount++;
                            targetResults.Add(new DistributeTargetResultDto
                            {
                                UserId = targetUserId.ToString("D"),
                                UserName = targetUser.Name,
                                PlaylistName = resolvedName,
                                Action = "skipped",
                                Message = $"Skipped: user already has a playlist named '{resolvedName}'."
                            });
                            continue;
                        }
                    }

                    Guid childId = isUpdate && Guid.TryParse(existingChild.Id, out var parsedChildId)
                        ? parsedChildId
                        : Guid.NewGuid();

                    var childDto = BuildChildDto(source, existingChild, childId, targetUserId, resolvedName);
                    _validator.Validate(childDto);
                    _store.Save(childDto);

                    if (request.ExecuteImmediately && _enqueueExecution != null)
                    {
                        _enqueueExecution(childId);
                    }

                    if (isUpdate)
                    {
                        result.UpdatedCount++;
                    }
                    else
                    {
                        result.CreatedCount++;
                    }

                    targetResults.Add(new DistributeTargetResultDto
                    {
                        UserId = targetUserId.ToString("D"),
                        UserName = targetUser.Name,
                        PlaylistId = childId.ToString("D"),
                        PlaylistName = resolvedName,
                        Action = isUpdate ? "updated" : "created",
                        Message = isUpdate ? "Synced template updates." : "Created user playlist from template."
                    });
                }

                result.Targets = targetResults.ToArray();
                return result;
            }
            finally
            {
                DistributeLock.Release();
            }
        }

        internal static string ResolveDistributedName(string nameTemplate, string sourceName, string userName)
        {
            var resolved = (nameTemplate ?? "{Name}")
                .Replace("{Name}", sourceName ?? string.Empty)
                .Replace("{User}", userName ?? string.Empty)
                .Trim();
            return string.IsNullOrWhiteSpace(resolved) ? (sourceName ?? "Smart Playlist") : resolved;
        }

        internal static SmartPlaylistDto BuildChildDto(
            SmartPlaylistDto source,
            SmartPlaylistDto existingChild,
            Guid childId,
            Guid targetUserId,
            string resolvedName)
        {
            var clonedRules = CloneAndRebindRulesTree(source.RulesTree, targetUserId);
            var clonedLimit = source.Limit == null
                ? null
                : new SmartPlaylistLimitDto
                {
                    HasLimit = source.Limit.HasLimit,
                    MaxItems = source.Limit.MaxItems,
                    OrderBy = source.Limit.OrderBy
                };
            var clonedNewItemOrder = source.NewItemOrder == null
                ? SmartPlaylistNewItemOrderDto.Default
                : new SmartPlaylistNewItemOrderDto
                {
                    HasSort = source.NewItemOrder.HasSort,
                    OrderBy = source.NewItemOrder.OrderBy
                };
            var clonedGroupOptions = source.GroupOptions == null
                ? SmartPlaylistGroupOptionsDto.Default
                : new SmartPlaylistGroupOptionsDto
                {
                    NextUpPerSeries = source.GroupOptions.NextUpPerSeries,
                    SkipSpecialsInNextUp = source.GroupOptions.SkipSpecialsInNextUp,
                    GroupBy = source.GroupOptions.GroupBy,
                    MaxItemsPerGroup = source.GroupOptions.MaxItemsPerGroup
                };
            var clonedSortJob = source.SortJob == null
                ? SortJobDto.Default
                : new SortJobDto
                {
                    Enabled = source.SortJob.Enabled,
                    UpdateType = source.SortJob.UpdateType,
                    OrderBy = source.SortJob.OrderBy,
                    ThenBys = source.SortJob.ThenBys != null ? (string[])source.SortJob.ThenBys.Clone() : Array.Empty<string>(),
                    LastUpdated = DateTime.Now,
                    NextUpdate = existingChild?.SortJob?.NextUpdate,
                    LastRan = existingChild?.SortJob?.LastRan,
                    SyncCount = existingChild?.SortJob?.SyncCount ?? 0,
                    LastSyncDuration = existingChild?.SortJob?.LastSyncDuration ?? 0,
                    Status = existingChild?.SortJob?.Status
                };
            var clonedSource = source.Source == null
                ? null
                : new SourceDto
                {
                    Type = source.Source.Type,
                    Id = source.Source.Id,
                    Name = source.Source.Name
                };
            var clonedUiSections = source.UISections == null
                ? UISectionsDto.Default
                : new UISectionsDto
                {
                    Setup = source.UISections.Setup,
                    Sort = source.UISections.Sort,
                    Rules = source.UISections.Rules,
                    Notes = source.UISections.Notes
                };

            return new SmartPlaylistDto
            {
                Id = childId.ToString("D"),
                Name = resolvedName,
                RulesTree = clonedRules,
                UserId = targetUserId,
                Limit = clonedLimit,
                NewItemOrder = clonedNewItemOrder,
                LastShuffleUpdate = existingChild?.LastShuffleUpdate ?? DateTimeOffset.Now.Date,
                LastUpdated = DateTime.Now,
                LastSync = existingChild?.LastSync,
                SyncCount = existingChild?.SyncCount ?? 0,
                LastSyncDuration = existingChild?.LastSyncDuration ?? 0,
                Status = existingChild?.Status ?? string.Empty,
                UpdateType = source.UpdateType,
                SmartType = "Playlist",
                OriginalSmartType = "Playlist",
                InternalId = existingChild?.InternalId ?? 0,
                ForceCreate = false,
                CollectionMode = "Item",
                Enabled = source.Enabled,
                SourceType = source.SourceType,
                Source = clonedSource,
                SortJob = clonedSortJob,
                MonitorMode = source.MonitorMode,
                UISections = clonedUiSections,
                Notes = source.Notes,
                GroupOptions = clonedGroupOptions,
                TemplateId = source.Id
            };
        }

        internal static RuleTreeNodeDto[] CloneAndRebindRulesTree(RuleTreeNodeDto[] nodes, Guid targetUserId)
        {
            if (nodes == null)
            {
                return Array.Empty<RuleTreeNodeDto>();
            }

            var targetUserStr = targetUserId.ToString("D");
            var result = new RuleTreeNodeDto[nodes.Length];

            for (int i = 0; i < nodes.Length; i++)
            {
                var node = nodes[i];
                if (node == null) continue;

                RuleOrRuleGroupDto clonedData = null;
                if (node.Data != null)
                {
                    RuleCriteriaValueDto clonedCriteria = null;
                    if (node.Data.Criteria != null)
                    {
                        var def = DefinedCriteriaDefinitions.All.FirstOrDefault(d =>
                            string.Equals(d.Name, node.Data.Criteria.Name, StringComparison.OrdinalIgnoreCase));
                        bool isUserSpecific = def != null && def.IsUserSpecific;

                        clonedCriteria = new RuleCriteriaValueDto
                        {
                            Name = node.Data.Criteria.Name,
                            Operator = node.Data.Criteria.Operator == null
                                ? null
                                : new OperatorDto
                                {
                                    Name = node.Data.Criteria.Operator.Name,
                                    Type = node.Data.Criteria.Operator.Type
                                },
                            Value = node.Data.Criteria.Value,
                            UserId = isUserSpecific ? targetUserStr : node.Data.Criteria.UserId
                        };
                    }

                    clonedData = new RuleOrRuleGroupDto
                    {
                        Id = node.Data.Id,
                        Kind = node.Data.Kind,
                        MatchMode = node.Data.MatchMode,
                        Criteria = clonedCriteria
                    };
                }

                result[i] = new RuleTreeNodeDto
                {
                    Id = node.Id,
                    IsRoot = node.IsRoot,
                    Level = node.Level,
                    IsExpanded = node.IsExpanded,
                    Children = node.Children != null ? (string[])node.Children.Clone() : Array.Empty<string>(),
                    Data = clonedData
                };
            }

            return result;
        }
    }
}
