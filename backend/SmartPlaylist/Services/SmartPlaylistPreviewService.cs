using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using SmartPlaylist.Contracts;
using SmartPlaylist.Domain;
using SmartPlaylist.Domain.Rule;
using SmartPlaylist.Services.SmartPlaylist;

namespace SmartPlaylist.Services
{
    /// <summary>
    /// Evaluates a SmartPlaylist completely in memory with zero writes to Emby or SmartPlaylistStore.
    /// </summary>
    public class SmartPlaylistPreviewService
    {
        private const int MaxPreviewItems = 50;
        private const int MaxLinkedChainDepth = 8;

        private readonly IFolderRepository _folderRepository;
        private readonly IUserItemsProvider _userItemsProvider;
        private readonly ISmartPlaylistStore _smartPlaylistStore;
        private readonly SmartPlaylistValidator _validator;

        public SmartPlaylistPreviewService(
            IFolderRepository folderRepository,
            IUserItemsProvider userItemsProvider,
            ISmartPlaylistStore smartPlaylistStore,
            SmartPlaylistValidator validator)
        {
            _folderRepository = folderRepository;
            _userItemsProvider = userItemsProvider;
            _smartPlaylistStore = smartPlaylistStore;
            _validator = validator;
        }

        public async Task<SmartPlaylistPreviewDto> PreviewAsync(SmartPlaylistDto dto, User currentUser, bool isAdminOrApiKey)
        {
            var sw = Stopwatch.StartNew();
            if (dto == null)
            {
                throw new ArgumentNullException(nameof(dto), "Playlist payload is required.");
            }

            // Clone minimal mutable properties without mutating caller state unexpectedly
            var workingDto = CloneForPreview(dto, currentUser, isAdminOrApiKey);
            _validator.Validate(workingDto);

            var smartPlaylist = new Domain.SmartPlaylist(workingDto);
            User user = null;
            if (isAdminOrApiKey
                && smartPlaylist.UserId != Guid.Empty
                && (currentUser == null || currentUser.Id != smartPlaylist.UserId))
            {
                user = _folderRepository.GetUser(smartPlaylist.UserId);
            }
            user = user ?? currentUser ?? _folderRepository.GetUser(smartPlaylist.UserId);
            if (user == null)
            {
                throw new InvalidOperationException("Target Emby user could not be resolved.");
            }

            var visited = new HashSet<Guid> { smartPlaylist.Id };
            var sourceItems = await ResolveSourceItemsReadOnlyAsync(smartPlaylist, user, isAdminOrApiKey, visited).ConfigureAwait(false);
            var expanded = UserFolder.ExpandFolders(sourceItems, user).ToArray();

            var virtualFolder = new UserFolder(user, smartPlaylist);
            var matchedRaw = expanded
                .Where(x => x != null && smartPlaylist.Rules.All(r => r.IsMatch(new UserItem(user, x, smartPlaylist))))
                .ToArray();

            var finalItems = smartPlaylist.ApplyPostFilterPipeline(virtualFolder, matchedRaw);

            var breakdown = BuildRuleBreakdown(smartPlaylist, expanded, user);

            sw.Stop();

            return new SmartPlaylistPreviewDto
            {
                TotalCandidates = expanded.Length,
                MatchedBeforeGrouping = matchedRaw.Length,
                FinalCount = finalItems.Length,
                DurationMs = sw.ElapsedMilliseconds,
                Items = finalItems.Take(MaxPreviewItems).Select(MapPreviewItem).ToArray(),
                RuleBreakdown = breakdown
            };
        }

        private async Task<BaseItem[]> ResolveSourceItemsReadOnlyAsync(
            Domain.SmartPlaylist smartPlaylist,
            User user,
            bool isAdminOrApiKey,
            HashSet<Guid> visited)
        {
            if (string.Equals(smartPlaylist.SourceType, "Playlist", StringComparison.OrdinalIgnoreCase)
                || string.Equals(smartPlaylist.SourceType, "Collection", StringComparison.OrdinalIgnoreCase))
            {
                if (smartPlaylist.Source == null || !Guid.TryParse(smartPlaylist.Source.Id, out var sourceFolderId))
                {
                    throw new InvalidOperationException("Configured source playlist or collection identifier is missing or invalid.");
                }

                if (!isAdminOrApiKey)
                {
                    var visible = string.Equals(smartPlaylist.SourceType, "Playlist", StringComparison.OrdinalIgnoreCase)
                        ? _folderRepository.GetAllPlaylists(user)
                        : _folderRepository.GetAllCollections(user);
                    if (visible == null || !visible.Any(x => x != null && x.Id == sourceFolderId))
                    {
                        throw new UnauthorizedAccessException($"Access denied to configured source {smartPlaylist.SourceType}.");
                    }
                }

                return _folderRepository.GetItemsForFolderId(sourceFolderId, user) ?? Array.Empty<BaseItem>();
            }

            if (string.Equals(smartPlaylist.SourceType, "Smart Playlist (Execute)", StringComparison.OrdinalIgnoreCase))
            {
                if (smartPlaylist.Source == null || !Guid.TryParse(smartPlaylist.Source.Id, out var linkedId))
                {
                    throw new InvalidOperationException("Linked Smart Playlist source is missing or invalid.");
                }

                if (visited.Contains(linkedId))
                {
                    throw new InvalidOperationException($"Circular Smart Playlist chain detected referencing '{linkedId:D}'.");
                }

                if (visited.Count >= MaxLinkedChainDepth)
                {
                    throw new InvalidOperationException($"Smart Playlist chain exceeded maximum depth ({MaxLinkedChainDepth}).");
                }

                var linkedDto = await _smartPlaylistStore.GetSmartPlaylistAsync(linkedId).ConfigureAwait(false);
                if (linkedDto == null)
                {
                    throw new InvalidOperationException("Linked Smart Playlist source was not found.");
                }

                if (!isAdminOrApiKey && linkedDto.UserId != user.Id)
                {
                    throw new UnauthorizedAccessException("Access denied to another user's linked smart playlist.");
                }

                visited.Add(linkedId);
                var linkedDomain = new Domain.SmartPlaylist(linkedDto);
                var linkedUser = linkedDomain.UserId == user.Id ? user : (_folderRepository.GetUser(linkedDomain.UserId) ?? user);
                var linkedRaw = await ResolveSourceItemsReadOnlyAsync(linkedDomain, linkedUser, isAdminOrApiKey, visited).ConfigureAwait(false);
                var linkedExpanded = UserFolder.ExpandFolders(linkedRaw, linkedUser).ToArray();
                return linkedDomain.FilterPlaylistItems(new UserFolder(linkedUser, linkedDomain), linkedExpanded, includeExistingItems: false);
            }

            // Default: Media Items
            if (_userItemsProvider == null)
            {
                return Array.Empty<BaseItem>();
            }

            return _userItemsProvider.GetItems(user, Const.SupportedItemTypeNames)?.ToArray() ?? Array.Empty<BaseItem>();
        }

        private static RuleMatchBreakdownDto[] BuildRuleBreakdown(
            Domain.SmartPlaylist smartPlaylist,
            BaseItem[] expanded,
            User user)
        {
            var results = new List<RuleMatchBreakdownDto>();
            var visibleUsers = UserDto.ForUser(user);
            var leafRules = new List<Domain.Rule.Rule>();
            CollectLeafRules(smartPlaylist.Rules, leafRules);

            foreach (var rule in leafRules.Take(25))
            {
                var hs = new HierarchyStringDto(string.Empty, 0);
                rule.Explain(hs, 0, visibleUsers);
                var label = hs.Children.FirstOrDefault()?.Value ?? rule.Criteria?.Definition?.Name ?? "Rule";
                int matched = 0;
                for (int i = 0; i < expanded.Length; i++)
                {
                    var item = expanded[i];
                    if (item != null && rule.IsMatch(new UserItem(user, item, smartPlaylist)))
                    {
                        matched++;
                    }
                }

                results.Add(new RuleMatchBreakdownDto
                {
                    RuleLabel = label,
                    MatchedCount = matched,
                    TotalEvaluated = expanded.Length
                });
            }

            return results.ToArray();
        }

        private static void CollectLeafRules(IEnumerable<RuleBase> rules, List<Domain.Rule.Rule> target)
        {
            if (rules == null) return;
            foreach (var r in rules)
            {
                if (r is Domain.Rule.Rule leaf)
                {
                    target.Add(leaf);
                }
                else if (r is RuleGroup group)
                {
                    CollectLeafRules(group.Children, target);
                }
            }
        }

        private static SmartPlaylistPreviewItemDto MapPreviewItem(BaseItem item)
        {
            var ep = item as Episode;
            int? runtimeMinutes = item.RunTimeTicks.HasValue && item.RunTimeTicks.Value > 0
                ? (int?)Math.Round(TimeSpan.FromTicks(item.RunTimeTicks.Value).TotalMinutes)
                : null;

            return new SmartPlaylistPreviewItemDto
            {
                Id = item.Id.ToString("N"),
                InternalId = item.InternalId,
                Name = item.Name ?? string.Empty,
                Type = item.GetType().Name,
                SeriesName = ep?.SeriesName,
                SeasonNumber = ep?.ParentIndexNumber,
                EpisodeNumber = ep?.IndexNumber,
                Year = item.ProductionYear,
                CommunityRating = item.CommunityRating,
                RuntimeMinutes = runtimeMinutes
            };
        }

        private static SmartPlaylistDto CloneForPreview(SmartPlaylistDto dto, User currentUser, bool isAdminOrApiKey)
        {
            var id = string.IsNullOrWhiteSpace(dto.Id) || !Guid.TryParse(dto.Id, out _)
                ? Guid.NewGuid().ToString("D")
                : dto.Id;
            var name = string.IsNullOrWhiteSpace(dto.Name) ? "__preview__" : dto.Name;
            var userId = currentUser != null && !isAdminOrApiKey
                ? currentUser.Id
                : (dto.UserId != Guid.Empty ? dto.UserId : (currentUser?.Id ?? Guid.Empty));

            return new SmartPlaylistDto
            {
                Id = id,
                Name = name,
                RulesTree = dto.RulesTree,
                UserId = userId,
                Limit = dto.Limit,
                NewItemOrder = dto.NewItemOrder,
                LastShuffleUpdate = dto.LastShuffleUpdate,
                UpdateType = dto.UpdateType,
                SmartType = dto.SmartType,
                InternalId = 0,
                OriginalSmartType = dto.SmartType,
                ForceCreate = false,
                CollectionMode = dto.CollectionMode,
                Enabled = true,
                SourceType = string.IsNullOrWhiteSpace(dto.SourceType) ? "Media Items" : dto.SourceType,
                Source = dto.Source,
                SortJob = dto.SortJob,
                MonitorMode = dto.MonitorMode,
                UISections = dto.UISections,
                Notes = dto.Notes,
                GroupOptions = dto.GroupOptions,
                TemplateId = dto.TemplateId
            };
        }
    }
}
