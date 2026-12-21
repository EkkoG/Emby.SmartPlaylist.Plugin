using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using Moq;
using SmartPlaylist.Contracts;
using SmartPlaylist.Domain;
using SmartPlaylist.Domain.Values;
using SmartPlaylist.Handlers.CommandHandlers;
using SmartPlaylist.Handlers.Commands;
using SmartPlaylist.Services;
using SmartPlaylist.Services.SmartPlaylist;
using Xunit;

namespace SmartPlaylist.Tests
{
    [Collection("EmbyLibraryManager")]
    public class CombinatorialMatrixTests
    {
        [Theory]
        [InlineData("is", "string", "Matrix Reloaded", true)]
        [InlineData("is", "string", "matrix reloaded", true)]
        [InlineData("is", "string", "Matrix", false)]
        [InlineData("is not", "string", "Matrix", true)]
        [InlineData("is not", "string", "Matrix Reloaded", false)]
        [InlineData("contains", "string", "Reload", true)]
        [InlineData("contains", "string", "Inception", false)]
        [InlineData("does not contain", "string", "Inception", true)]
        [InlineData("does not contain", "string", "Reload", false)]
        [InlineData("starts with", "string", "Matrix", true)]
        [InlineData("starts with", "string", "Reloaded", false)]
        [InlineData("ends with", "string", "Reloaded", true)]
        [InlineData("ends with", "string", "Matrix", false)]
        public void StringOperators_AllSupportedOperators_MatchExpected(string opName, string opType, string pattern, bool expectedMatch)
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var movie = ctx.CreateMovie(1, "Matrix Reloaded", 2003);

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Name", opName, opType, StringValue.Create(pattern)));
            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("StringOp", rules, userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { movie }, includeExistingItems: false);
            Assert.Equal(expectedMatch ? 1 : 0, result.Length);
        }

        [Theory]
        [InlineData("regular expression (match)", "^Matrix\\s+Reloaded$", false, true)]
        [InlineData("regular expression (match)", "^matrix", false, true)]
        [InlineData("regular expression (match)", "^matrix", true, false)]
        [InlineData("regular expression (no match)", "^Inception$", false, true)]
        [InlineData("regular expression (no match)", "Reloaded$", false, false)]
        public void RegexOperators_CaseSensitivityAndNegation_MatchExpected(string opName, string pattern, bool caseSensitive, bool expectedMatch)
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var movie = ctx.CreateMovie(1, "Matrix Reloaded", 2003);

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Name", opName, "regex", RegexValue.Create(pattern, caseSensitive)));
            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("RegexOp", rules, userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { movie }, includeExistingItems: false);
            Assert.Equal(expectedMatch ? 1 : 0, result.Length);
        }

        [Theory]
        [InlineData("is", 2020, true)]
        [InlineData("is", 2021, false)]
        [InlineData("is not", 2021, true)]
        [InlineData("is not", 2020, false)]
        [InlineData("is greater than", 2019, true)]
        [InlineData("is greater than", 2020, false)]
        [InlineData("is less than", 2021, true)]
        [InlineData("is less than", 2020, false)]
        public void NumberOperators_YearComparisons_MatchExpected(string opName, float value, bool expectedMatch)
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var movie = ctx.CreateMovie(1, "Tenet", 2020);

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Year", opName, "number", NumberValue.Create(value)));
            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("NumOp", rules, userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { movie }, includeExistingItems: false);
            Assert.Equal(expectedMatch ? 1 : 0, result.Length);
        }

        [Theory]
        [InlineData("Collection", "Item", 2, typeof(Episode))]
        [InlineData("Collection", "Season", 2, typeof(Season))]
        [InlineData("Collection", "Series", 1, typeof(Series))]
        [InlineData("Playlist", "Item", 2, typeof(Episode))]
        [InlineData("Playlist", "Season", 2, typeof(Episode))]
        [InlineData("Playlist", "Series", 2, typeof(Episode))]
        public void SmartTypeAndCollectionModeMatrix_ProducesExpectedItemTypesAndCounts(
            string smartType,
            string collectionMode,
            int expectedCount,
            Type expectedItemType)
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var series = ctx.CreateSeries(10, "Dark");
            var s1 = ctx.CreateSeason(11, "Season 1", series, 1);
            var s2 = ctx.CreateSeason(12, "Season 2", series, 2);
            var ep1 = ctx.CreateEpisode(101, "Secrets", s1, "Dark", 1, 1);
            var ep2 = ctx.CreateEpisode(102, "Beginnings", s2, "Dark", 2, 1);

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Episode", "Episode")),
                TestFixtures.Rule("Series", "is", "string", StringValue.Create("Dark")));

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto(
                "Matrix",
                rules,
                smartType: smartType,
                collectionMode: collectionMode,
                userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { ep1, ep2 }, includeExistingItems: false);

            Assert.Equal(expectedCount, result.Length);
            Assert.All(result, item => Assert.IsType(expectedItemType, item));
        }

        [Fact]
        public void Sorter_AllPrimaryNumericAndTextOrdersAndThenBys_SortDeterministically()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();

            var m1 = ctx.CreateMovie(1, "Bravo", 2020, dateCreated: new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
            m1.RunTimeTicks = 300;
            m1.CommunityRating = 7.5f;

            var m2 = ctx.CreateMovie(2, "Alpha", 2022, dateCreated: new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.Zero));
            m2.RunTimeTicks = 100;
            m2.CommunityRating = 9.0f;

            var m3 = ctx.CreateMovie(3, "Charlie", 2021, dateCreated: new DateTimeOffset(2021, 1, 1, 0, 0, 0, TimeSpan.Zero));
            m3.RunTimeTicks = 100;
            m3.CommunityRating = 8.0f;

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto(
                "SortTest",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Movie", "Movie"))),
                userId: user.Id));
            var items = new BaseItem[] { m1, m2, m3 };

            Assert.Equal(new long[] { 2, 1, 3 }, Sorter.Sort(items, sp, IOrder.GetOrderFromString("Name")).Select(x => x.InternalId).ToArray());
            Assert.Equal(new long[] { 2, 3, 1 }, Sorter.Sort(items, sp, IOrder.GetOrderFromString("Added date desc")).Select(x => x.InternalId).ToArray());
            Assert.Equal(new long[] { 1, 3, 2 }, Sorter.Sort(items, sp, IOrder.GetOrderFromString("Added date asc")).Select(x => x.InternalId).ToArray());
            Assert.Equal(new long[] { 2, 3, 1 }, Sorter.Sort(items, sp, IOrder.GetOrderFromString("Community rating desc")).Select(x => x.InternalId).ToArray());
            Assert.Equal(new long[] { 1, 3, 2 }, Sorter.Sort(items, sp, IOrder.GetOrderFromString("Community rating asc")).Select(x => x.InternalId).ToArray());
            Assert.Equal(new long[] { 1, 2, 3 }, Sorter.Sort(items, sp, new[] { IOrder.GetOrderFromString("Runtime desc"), IOrder.GetOrderFromString("Name") }).Select(x => x.InternalId).ToArray());
            Assert.Equal(new long[] { 2, 3, 1 }, Sorter.Sort(items, sp, new[] { IOrder.GetOrderFromString("Runtime asc"), IOrder.GetOrderFromString("Name") }).Select(x => x.InternalId).ToArray());
        }

        [Fact]
        public async Task FolderRepository_LivePlaylistWithUserItemsProvider_ScansFullLibraryInsteadOfOnlyExistingItems()
        {
            // Regression test for upstream bug where manual/OnSave/scheduled refresh on an existing
            // Live Playlist only scanned its own existing items instead of the full user library.
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var playlistEntity = ctx.Register(new Playlist { InternalId = 700, Id = Guid.NewGuid(), Name = "Live PL" });
            var libraryMovie = ctx.CreateMovie(701, "New Library Movie", 2025);

            var userManagerMock = new Mock<IUserManager>();
            userManagerMock.Setup(m => m.GetUserById(user.Id)).Returns(user);

            var itemsProviderMock = new Mock<IUserItemsProvider>();
            itemsProviderMock
                .Setup(p => p.GetItems(user, Const.SupportedItemTypeNames))
                .Returns(new BaseItem[] { libraryMovie });

            var repo = new FolderRepository(
                userManagerMock.Object,
                ctx.LibraryManagerMock.Object,
                Mock.Of<IFolderItemsUpdater>(),
                Mock.Of<IFolderItemsUpdater>(),
                Mock.Of<ISmartPlaylistStore>());

            var dto = TestFixtures.CreateDto(
                "Live PL",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Movie", "Movie"))),
                smartType: "Playlist",
                updateType: "Live",
                userId: user.Id);
            dto.InternalId = 700;
            var sp = new Domain.SmartPlaylist(dto);

            var (folder, items) = await repo.GetBaseItemsForSmartPlayList(sp, itemsProviderMock.Object);

            Assert.IsType<LibraryUserFolder<Playlist>>(folder);
            Assert.Single(items);
            Assert.Equal(701, items[0].InternalId);
            itemsProviderMock.Verify(p => p.GetItems(user, Const.SupportedItemTypeNames), Times.Once);

            // ShuffleDaily + MonitorMode when NOT due must NOT scan full library.
            var notDueDto = TestFixtures.CreateDto(
                "Shuffle PL",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Movie", "Movie"))),
                smartType: "Playlist",
                updateType: "ShuffleDaily",
                userId: user.Id);
            notDueDto.InternalId = 700;
            notDueDto.MonitorMode = true;
            notDueDto.LastShuffleUpdate = DateTimeOffset.Now.AddDays(1);
            var notDueSp = new Domain.SmartPlaylist(notDueDto);

            itemsProviderMock.Invocations.Clear();
            await repo.GetBaseItemsForSmartPlayList(notDueSp, itemsProviderMock.Object);
            itemsProviderMock.Verify(p => p.GetItems(It.IsAny<User>(), It.IsAny<string[]>()), Times.Never);

            // ShuffleDaily + MonitorMode when DUE must scan full library to redraw.
            var dueDto = TestFixtures.CreateDto(
                "Shuffle PL",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Movie", "Movie"))),
                smartType: "Playlist",
                updateType: "ShuffleDaily",
                userId: user.Id);
            dueDto.InternalId = 700;
            dueDto.MonitorMode = true;
            dueDto.LastShuffleUpdate = DateTimeOffset.Now.AddDays(-1);
            var dueSp = new Domain.SmartPlaylist(dueDto);

            var (_, dueItems) = await repo.GetBaseItemsForSmartPlayList(dueSp, itemsProviderMock.Object);
            Assert.Single(dueItems);
            itemsProviderMock.Verify(p => p.GetItems(user, Const.SupportedItemTypeNames), Times.Once);
        }

        [Fact]
        public void SmartPlaylistUpdater_GetItemsToProcess_CoversLiveScheduledAndNullBranches()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var m1 = ctx.CreateMovie(1, "M1");
            var m2 = ctx.CreateMovie(2, "M2");

            var updater = new SmartPlaylistUpdater(
                Mock.Of<IFolderRepository>(),
                Mock.Of<IFolderItemsUpdater>(),
                Mock.Of<IFolderItemsUpdater>(),
                Mock.Of<ISmartPlaylistStore>(),
                ExecutionModes.Manual);

            var rules = TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Movie", "Movie")));
            var liveSp = new Domain.SmartPlaylist(TestFixtures.CreateDto("Live", rules, updateType: "Live", userId: user.Id));
            var dailySp = new Domain.SmartPlaylist(TestFixtures.CreateDto("Daily", rules, updateType: "Daily", userId: user.Id));

            // newItems == null -> returns folderItems
            Assert.Equal(new long[] { 1 }, updater.GetItemsToProcess(liveSp, null, new BaseItem[] { m1 }).Select(x => x.InternalId).ToArray());
            // folderItems == null -> returns newItems
            Assert.Equal(new long[] { 2 }, updater.GetItemsToProcess(liveSp, new BaseItem[] { m2 }, null).Select(x => x.InternalId).ToArray());
            // Live with both -> returns only newItems (existing items come from GetSourceItems)
            Assert.Equal(new long[] { 2 }, updater.GetItemsToProcess(liveSp, new BaseItem[] { m2 }, new BaseItem[] { m1 }).Select(x => x.InternalId).ToArray());
            // Daily with both -> returns union
            Assert.Equal(new long[] { 1, 2 }, updater.GetItemsToProcess(dailySp, new BaseItem[] { m2 }, new BaseItem[] { m1 }).Select(x => x.InternalId).OrderBy(x => x).ToArray());
            // Both null -> empty array
            Assert.Empty(updater.GetItemsToProcess(liveSp, null, null));

            // SourceType = Playlist with Live update -> must NOT leak unrelated Live newItems outside source scope
            var scopedDto = TestFixtures.CreateDto("Scoped Live", rules, updateType: "Live", userId: user.Id);
            scopedDto.SourceType = "Playlist";
            var scopedSp = new Domain.SmartPlaylist(scopedDto);
            Assert.Equal(new long[] { 1 }, updater.GetItemsToProcess(scopedSp, new BaseItem[] { m2 }, new BaseItem[] { m1 }).Select(x => x.InternalId).ToArray());
        }

        [Fact]
        public void ExplainRules_BuildsReadableWhereTree()
        {
            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Movie", "Movie")),
                TestFixtures.Rule("Year", "is greater than", "number", NumberValue.Create(2020)));
            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("ExplainTest", rules));

            var where = new HierarchyStringDto("WHERE", 0);
            foreach (var r in sp.Rules)
            {
                r.Explain(where, 1, Array.Empty<UserDto>());
            }
            where.CompressContainers();

            Assert.Equal("WHERE", where.Value);
            Assert.NotEmpty(where.Children);
        }
    }
}
