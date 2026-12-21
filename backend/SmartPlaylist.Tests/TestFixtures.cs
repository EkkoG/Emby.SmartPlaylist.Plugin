using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Users;
using Moq;
using SmartPlaylist.Contracts;
using SmartPlaylist.Domain;
using Xunit;

namespace SmartPlaylist.Tests
{
    [CollectionDefinition("EmbyLibraryManager", DisableParallelization = true)]
    public class EmbyLibraryManagerCollection
    {
    }

    /// <summary>
    /// In-memory LibraryManager harness so real sealed Emby entities (Series, Season, Episode)
    /// resolve Parent, SeriesName, and AncestorIds queries without a running Emby server.
    /// </summary>
    internal sealed class InMemoryEmbyContext : IDisposable
    {
        private readonly ILibraryManager _previousLibraryManager;
        private readonly IUserManager _previousUserManager;
        private readonly IItemRepository _previousItemRepository;
        private readonly IUserDataManager _previousUserDataManager;
        private readonly Dictionary<long, BaseItem> _itemsById = new Dictionary<long, BaseItem>();
        private readonly Dictionary<(Guid UserId, long ItemId), UserItemData> _userData =
            new Dictionary<(Guid UserId, long ItemId), UserItemData>();
        private readonly Dictionary<long, List<(ItemLinkType Type, string Name, long Id)>> _itemLinks =
            new Dictionary<long, List<(ItemLinkType Type, string Name, long Id)>>();
        public Mock<ILibraryManager> LibraryManagerMock { get; }

        public InMemoryEmbyContext()
        {
            _previousLibraryManager = BaseItem.LibraryManager;
            _previousUserManager = User.UserManager;
            _previousItemRepository = BaseItem.ItemRepository;
            _previousUserDataManager = BaseItem.UserDataManager;
            LibraryManagerMock = new Mock<ILibraryManager>();

            var userDataManagerMock = new Mock<IUserDataManager>();
            userDataManagerMock
                .Setup(m => m.GetUserData(It.IsAny<User>(), It.IsAny<BaseItem>()))
                .Returns((User u, BaseItem item) =>
                {
                    if (u == null || item == null) return new UserItemData();
                    return _userData.TryGetValue((u.Id, item.InternalId), out var ud) ? ud : new UserItemData();
                });
            BaseItem.UserDataManager = userDataManagerMock.Object;

            var userManagerMock = new Mock<IUserManager>();
            userManagerMock
                .Setup(m => m.GetUserPolicy(It.IsAny<User>()))
                .Returns(new UserPolicy());
            User.UserManager = userManagerMock.Object;

            var itemRepoMock = new Mock<IItemRepository>();
            itemRepoMock
                .Setup(m => m.GetItemLinks(It.IsAny<long>(), It.IsAny<List<ItemLinkType>>()))
                .Returns((long itemId, List<ItemLinkType> types) =>
                {
                    if (!_itemLinks.TryGetValue(itemId, out var links))
                    {
                        return new List<(ItemLinkType, string, long)>();
                    }
                    if (types == null || types.Count == 0)
                    {
                        return new List<(ItemLinkType, string, long)>(links);
                    }
                    var typeSet = new HashSet<ItemLinkType>(types);
                    return links.Where(l => typeSet.Contains(l.Type)).ToList();
                });
            BaseItem.ItemRepository = itemRepoMock.Object;

            LibraryManagerMock
                .Setup(m => m.GetItemById(It.IsAny<long>()))
                .Returns((long id) => _itemsById.TryGetValue(id, out var item) ? item : null);

            LibraryManagerMock
                .Setup(m => m.GetItemById(It.IsAny<Guid>()))
                .Returns((Guid gid) => _itemsById.Values.FirstOrDefault(x => x.Id == gid));

            LibraryManagerMock
                .Setup(m => m.GetItemsResult(It.IsAny<InternalItemsQuery>()))
                .Returns((InternalItemsQuery q) =>
                {
                    IEnumerable<BaseItem> matches = _itemsById.Values;
                    if (q.ParentIds != null && q.ParentIds.Length > 0)
                    {
                        var parentSet = new HashSet<long>(q.ParentIds);
                        matches = matches.Where(item => parentSet.Contains(item.ParentId));
                    }
                    if (!string.IsNullOrEmpty(q.Name))
                    {
                        matches = matches.Where(item => string.Equals(item.Name, q.Name, StringComparison.OrdinalIgnoreCase));
                    }
                    if (q.AncestorIds != null && q.AncestorIds.Length > 0)
                    {
                        var ancestorSet = new HashSet<long>(q.AncestorIds);
                        matches = matches.Where(item => HasAncestor(item, ancestorSet));
                    }
                    if (q.IncludeItemTypes != null && q.IncludeItemTypes.Length > 0)
                    {
                        var typeSet = new HashSet<string>(q.IncludeItemTypes, StringComparer.OrdinalIgnoreCase);
                        matches = matches.Where(item => typeSet.Contains(item.GetType().Name));
                    }
                    if (q.IsVirtualItem.HasValue)
                    {
                        matches = matches.Where(item => (item.LocationType == LocationType.Virtual) == q.IsVirtualItem.Value);
                    }
                    var arr = matches.ToArray();
                    return new QueryResult<BaseItem>
                    {
                        Items = arr,
                        TotalRecordCount = arr.Length
                    };
                });

            BaseItem.LibraryManager = LibraryManagerMock.Object;
        }

        private bool HasAncestor(BaseItem item, HashSet<long> ancestorIds)
        {
            var curId = item.ParentId;
            int guard = 0;
            while (curId > 0 && guard++ < 16)
            {
                if (ancestorIds.Contains(curId))
                {
                    return true;
                }
                if (!_itemsById.TryGetValue(curId, out var parent))
                {
                    break;
                }
                curId = parent.ParentId;
            }
            return false;
        }

        public T Register<T>(T item) where T : BaseItem
        {
            if (item.InternalId > 0)
            {
                _itemsById[item.InternalId] = item;
            }
            return item;
        }

        public Folder CreateFolder(long id, string name, long parentId = 0)
        {
            return Register(new Folder
            {
                InternalId = id,
                Id = Guid.NewGuid(),
                Name = name,
                ParentId = parentId
            });
        }

        private static readonly FieldInfo TaggedItemsLoadedField =
            typeof(BaseItem).GetField("_taggedItemsLoaded", BindingFlags.NonPublic | BindingFlags.Instance);

        public void SetItemLinks(BaseItem item, string[] genres = null, string[] tags = null, string[] studios = null)
        {
            item.Genres = genres ?? Array.Empty<string>();
            item.Tags = tags ?? Array.Empty<string>();
            item.Studios = studios ?? Array.Empty<string>();
            TaggedItemsLoadedField?.SetValue(item, true);
        }

        public Series CreateSeries(long id, string name, string[] genres = null, long parentId = 0, string[] tags = null, string[] studios = null)
        {
            var series = new Series
            {
                InternalId = id,
                Id = Guid.NewGuid(),
                Name = name,
                ParentId = parentId
            };
            SetItemLinks(series, genres: genres, tags: tags, studios: studios);
            return Register(series);
        }

        public Season CreateSeason(long id, string name, BaseItem parent, int indexNumber = 1)
        {
            var season = new Season
            {
                InternalId = id,
                Id = Guid.NewGuid(),
                Name = name,
                ParentId = parent?.InternalId ?? 0,
                IndexNumber = indexNumber
            };
            SetItemLinks(season);
            return Register(season);
        }

        public Episode CreateEpisode(
            long id,
            string name,
            BaseItem parent,
            string seriesName,
            int seasonNumber = 1,
            int episodeNumber = 1,
            bool isMissing = false,
            long listItemEntryId = 0)
        {
            var episode = new Episode
            {
                InternalId = id,
                Id = Guid.NewGuid(),
                Name = name,
                ParentId = parent?.InternalId ?? 0,
                SeriesName = seriesName,
                ParentIndexNumber = seasonNumber,
                IndexNumber = episodeNumber,
                IsVirtualItem = isMissing,
                Path = isMissing ? null : $"/media/{seriesName}/S{seasonNumber:D2}E{episodeNumber:D2}.mkv",
                PremiereDate = isMissing ? DateTimeOffset.UtcNow.AddDays(-7) : (DateTimeOffset?)null,
                ListItemEntryId = listItemEntryId
            };
            SetItemLinks(episode);
            return Register(episode);
        }

        public Movie CreateMovie(
            long id,
            string name,
            int? year = null,
            string[] genres = null,
            DateTimeOffset? dateCreated = null,
            long listItemEntryId = 0,
            string[] tags = null,
            string[] studios = null)
        {
            var movie = new Movie
            {
                InternalId = id,
                Id = Guid.NewGuid(),
                Name = name,
                ProductionYear = year,
                Path = $"/media/movies/{name}.mkv",
                ListItemEntryId = listItemEntryId
            };
            if (dateCreated.HasValue)
            {
                movie.DateCreated = dateCreated.Value;
            }
            SetItemLinks(movie, genres: genres, tags: tags, studios: studios);
            return Register(movie);
        }

        public void SetUserData(User user, BaseItem item, bool played = false, int playCount = 0, bool isFavorite = false, DateTimeOffset? lastPlayedDate = null)
        {
            _userData[(user.Id, item.InternalId)] = new UserItemData
            {
                Played = played,
                PlayCount = playCount,
                IsFavorite = isFavorite,
                LastPlayedDate = lastPlayedDate
            };
        }

        public Audio CreateAudio(
            long id,
            string name,
            string album = null,
            string[] artists = null,
            string[] albumArtists = null,
            int? trackNumber = null,
            int? diskNumber = null,
            long parentId = 0)
        {
            var audio = new Audio
            {
                InternalId = id,
                Id = Guid.NewGuid(),
                Name = name,
                Album = album,
                Artists = artists ?? Array.Empty<string>(),
                AlbumArtists = albumArtists ?? Array.Empty<string>(),
                IndexNumber = trackNumber,
                ParentIndexNumber = diskNumber,
                ParentId = parentId,
                Path = $"/media/music/{name}.flac"
            };
            SetItemLinks(audio);
            return Register(audio);
        }

        public void Dispose()
        {
            BaseItem.LibraryManager = _previousLibraryManager;
            User.UserManager = _previousUserManager;
            BaseItem.ItemRepository = _previousItemRepository;
            BaseItem.UserDataManager = _previousUserDataManager;
        }
    }

    internal static class TestFixtures
    {
        public static User CreateUser(Guid? id = null)
        {
            return new User
            {
                Id = id ?? Guid.NewGuid(),
                Name = "TestUser"
            };
        }

        public static SmartPlaylistDto CreateDto(
            string name,
            RuleTreeNodeDto[] rulesTree,
            string smartType = "Collection",
            string collectionMode = "Item",
            string updateType = "Live",
            SmartPlaylistLimitDto limit = null,
            SmartPlaylistNewItemOrderDto newItemOrder = null,
            SortJobDto sortJob = null,
            Guid? userId = null)
        {
            return new SmartPlaylistDto
            {
                Id = Guid.NewGuid().ToString(),
                Name = name,
                UserId = userId ?? Guid.NewGuid(),
                RulesTree = rulesTree,
                SmartType = smartType,
                OriginalSmartType = smartType,
                CollectionMode = collectionMode,
                UpdateType = updateType,
                Limit = limit ?? new SmartPlaylistLimitDto { HasLimit = false, MaxItems = 0, OrderBy = "None" },
                NewItemOrder = newItemOrder ?? new SmartPlaylistNewItemOrderDto { HasSort = false, OrderBy = "None" },
                SortJob = sortJob ?? SortJobDto.Default,
                Enabled = true,
                SourceType = "Media Items"
            };
        }

        public static RuleTreeNodeDto[] CreateRuleTree(string matchMode, params RuleCriteriaValueDto[] rules)
        {
            var rootId = Guid.NewGuid().ToString();
            var childIds = new List<string>();
            var nodes = new List<RuleTreeNodeDto>();

            var root = new RuleTreeNodeDto
            {
                Id = rootId,
                IsRoot = true,
                IsExpanded = true,
                Level = 0,
                Data = new RuleOrRuleGroupDto
                {
                    Id = Guid.NewGuid().ToString(),
                    Kind = "ruleGroup",
                    MatchMode = matchMode
                }
            };
            nodes.Add(root);

            foreach (var criteria in rules)
            {
                var nodeId = Guid.NewGuid().ToString();
                childIds.Add(nodeId);
                nodes.Add(new RuleTreeNodeDto
                {
                    Id = nodeId,
                    IsRoot = false,
                    IsExpanded = true,
                    Level = 1,
                    Children = Array.Empty<string>(),
                    Data = new RuleOrRuleGroupDto
                    {
                        Id = nodeId,
                        Kind = "rule",
                        Criteria = criteria
                    }
                });
            }

            root.Children = childIds.ToArray();
            return nodes.ToArray();
        }

        public static RuleCriteriaValueDto Rule(string name, string opName, string opType, object value)
        {
            return new RuleCriteriaValueDto
            {
                Name = name,
                Operator = new OperatorDto { Name = opName, Type = opType },
                Value = value
            };
        }
    }

    internal sealed class StubUserFolder : UserFolder
    {
        private readonly BaseItem[] _items;
        public int GetSourceItemsCallCount { get; private set; }

        public StubUserFolder(User user, Domain.SmartPlaylist smartPlaylist, BaseItem[] items)
            : base(user, smartPlaylist)
        {
            _items = items ?? Array.Empty<BaseItem>();
        }

        public override BaseItem[] GetItems() => _items;

        public override BaseItem[] GetSourceItems()
        {
            GetSourceItemsCallCount++;
            return base.GetSourceItems();
        }
    }

    internal sealed class StubLibraryUserFolder<T> : LibraryUserFolder<T> where T : Folder
    {
        private readonly BaseItem[] _directItems;

        public StubLibraryUserFolder(User user, T folder, Domain.SmartPlaylist smartPlaylist, BaseItem[] directItems)
            : base(user, folder, smartPlaylist)
        {
            _directItems = directItems ?? Array.Empty<BaseItem>();
        }

        public override BaseItem[] GetItems() => _directItems;
    }
}
