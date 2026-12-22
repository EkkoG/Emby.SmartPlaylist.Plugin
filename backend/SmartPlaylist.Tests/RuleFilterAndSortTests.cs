using System;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using SmartPlaylist.Contracts;
using SmartPlaylist.Domain;
using SmartPlaylist.Domain.Values;
using SmartPlaylist.Services.SmartPlaylist;
using Xunit;

namespace SmartPlaylist.Tests
{
    [Collection("EmbyLibraryManager")]
    public class RuleFilterAndSortTests
    {
        [Fact]
        public void FilterPlaylistItems_YearAndStringOperators_MatchExpectedMovies()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var m1 = ctx.CreateMovie(1, "Alpha One", 2020, new[] { "Sci-Fi" });
            var m2 = ctx.CreateMovie(2, "Beta Two", 2022, new[] { "Drama" });
            var m3 = ctx.CreateMovie(3, "Alpha Three", 2025, new[] { "Sci-Fi" });

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Movie", "Movie")),
                TestFixtures.Rule("Year", "is in the range", "numberRange", NumberRangeValue.Create(2020, 2023)),
                TestFixtures.Rule("Name", "starts with", "string", StringValue.Create("Alpha")));

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("Movies", rules, userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { m1, m2, m3 }, includeExistingItems: false);

            Assert.Single(result);
            Assert.Equal(1, result[0].InternalId);
        }

        [Fact]
        public void FilterPlaylistItems_TreeCrawlGenreAndSeriesRollUp_ResolvesParentSeries()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var s1 = ctx.CreateSeries(10, "Mystery Show", new[] { "Mystery", "Drama" });
            var s1Season = ctx.CreateSeason(11, "Season 1", s1, 1);
            var s1Ep1 = ctx.CreateEpisode(101, "Ep 1", s1Season, "Mystery Show", 1, 1);
            var s1Ep2 = ctx.CreateEpisode(102, "Ep 2", s1Season, "Mystery Show", 1, 2);
            var s1Missing = ctx.CreateEpisode(103, "Missing Ep", s1Season, "Mystery Show", 1, 3, isMissing: true);

            var s2 = ctx.CreateSeries(20, "Comedy Show", new[] { "Comedy" });
            var s2Season = ctx.CreateSeason(21, "Season 1", s2, 1);
            var s2Ep1 = ctx.CreateEpisode(201, "Ep 1", s2Season, "Comedy Show", 1, 1);

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Episode", "Episode")),
                TestFixtures.Rule("Genre (Tree Crawl)", "contains", "string", StringValue.Create("Mystery")));

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto(
                "Mystery TV",
                rules,
                smartType: "Collection",
                collectionMode: "Series",
                userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(
                folder,
                new BaseItem[] { s1Ep1, s1Ep2, s1Missing, s2Ep1 },
                includeExistingItems: false);

            Assert.Single(result);
            Assert.IsType<Series>(result[0]);
            Assert.Equal(10, result[0].InternalId);
            Assert.Equal(0, folder.GetSourceItemsCallCount);
        }

        [Fact]
        public void FilterPlaylistItems_LiveSyncWithExistingSeriesInCollection_ExpandsAndPreservesSeries()
        {
            // Regression test for Emby 4.9/4.10 Live wipe bug: existing BoxSet holds direct Series
            // members while Live event passes a single Movie.
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var s1 = ctx.CreateSeries(10, "Mystery Show", new[] { "Mystery" });
            var s1Season = ctx.CreateSeason(11, "Season 1", s1, 1);
            ctx.CreateEpisode(101, "Ep 1", s1Season, "Mystery Show", 1, 1);
            var unrelatedMovie = ctx.CreateMovie(999, "Random Movie", 2024);

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Episode", "Episode")),
                TestFixtures.Rule("Genre (Tree Crawl)", "contains", "string", StringValue.Create("Mystery")));

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto(
                "Mystery TV",
                rules,
                smartType: "Collection",
                collectionMode: "Series",
                updateType: "Live",
                userId: user.Id));
            var folder = new StubUserFolder(user, sp, new BaseItem[] { s1 });

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { unrelatedMovie }, includeExistingItems: true);

            Assert.Single(result);
            Assert.Equal(10, result[0].InternalId);
            Assert.Equal(1, folder.GetSourceItemsCallCount);
        }

        [Fact]
        public void FilterPlaylistItems_StudioAndTagTreeCrawl_InheritsFromParentSeries()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var s1 = ctx.CreateSeries(10, "Original Show", genres: new[] { "Drama" }, tags: new[] { "MustWatch" }, studios: new[] { "Netflix" });
            var s1Season = ctx.CreateSeason(11, "Season 1", s1, 1);
            var s1Ep = ctx.CreateEpisode(101, "Ep 1", s1Season, "Original Show", 1, 1);

            var s2 = ctx.CreateSeries(20, "Other Show", genres: new[] { "Drama" }, tags: new[] { "Skip" }, studios: new[] { "OtherStudio" });
            var s2Season = ctx.CreateSeason(21, "Season 1", s2, 1);
            var s2Ep = ctx.CreateEpisode(201, "Ep 1", s2Season, "Other Show", 1, 1);

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Episode", "Episode")),
                TestFixtures.Rule("Studio (Tree Crawl)", "contains", "string", StringValue.Create("Netflix")),
                TestFixtures.Rule("Tag (Tree Crawl)", "contains", "string", StringValue.Create("MustWatch")));

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto(
                "Netflix MustWatch",
                rules,
                smartType: "Collection",
                collectionMode: "Series",
                userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { s1Ep, s2Ep }, includeExistingItems: false);

            Assert.Single(result);
            Assert.Equal(10, result[0].InternalId);
        }

        [Fact]
        public void FilterPlaylistItems_StudioTreeCrawl_StudioLessMovieMatchesNegatedRuleAndCycleTerminates()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var noStudioMovie = ctx.CreateMovie(10, "Indie Film", 2024);
            var netflixMovie = ctx.CreateMovie(11, "Netflix Film", 2024, studios: new[] { "Netflix" });

            // Regression test: studio-less Video must return empty ArrayValue (not Value.None)
            // so negated rules like "does not contain" evaluate to true instead of Incomparable.
            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Movie", "Movie")),
                TestFixtures.Rule("Studio (Tree Crawl)", "does not contain", "string", StringValue.Create("Netflix")));

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("Non-Netflix", rules, userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { noStudioMovie, netflixMovie }, includeExistingItems: false);
            Assert.Single(result);
            Assert.Equal(10, result[0].InternalId);

            // Verify parent-chain cycle terminates safely via MaxParentDepth.
            var cyclicFolderA = ctx.CreateFolder(50, "A", parentId: 51);
            var cyclicFolderB = ctx.CreateFolder(51, "B", parentId: 50);
            var movieInCycle = ctx.CreateMovie(52, "Cycle Film", 2024);
            movieInCycle.ParentId = cyclicFolderA.InternalId;
            Assert.NotNull(cyclicFolderB);

            var cycleResult = sp.FilterPlaylistItems(folder, new BaseItem[] { movieInCycle }, includeExistingItems: false);
            Assert.Single(cycleResult);
        }

        [Fact]
        public void FilterPlaylistItems_LimitAndOrderBy_CapsAndSortsResults()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var mC = ctx.CreateMovie(1, "Charlie", 2020, dateCreated: new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var mA = ctx.CreateMovie(2, "Alpha", 2021, dateCreated: new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var mB = ctx.CreateMovie(3, "Bravo", 2022, dateCreated: new DateTimeOffset(2021, 1, 1, 0, 0, 0, TimeSpan.Zero));

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Movie", "Movie")));

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto(
                "Top 2 By Name",
                rules,
                limit: new SmartPlaylistLimitDto { HasLimit = true, MaxItems = 2, OrderBy = "Name" },
                userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { mC, mA, mB }, includeExistingItems: false);

            Assert.Equal(2, result.Length);
            Assert.Equal(new[] { "Alpha", "Bravo" }, result.Select(x => x.Name).ToArray());
        }

        [Fact]
        public void FilterPlaylistItems_NestedAllAndAnyGroups_EvaluatesBooleanLogic()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var m1 = ctx.CreateMovie(1, "Alpha", 2020);
            var m2 = ctx.CreateMovie(2, "Bravo", 2021);
            var m3 = ctx.CreateMovie(3, "Charlie", 2022);

            var rootId = Guid.NewGuid().ToString();
            var typeRuleId = Guid.NewGuid().ToString();
            var anyGroupId = Guid.NewGuid().ToString();
            var name1Id = Guid.NewGuid().ToString();
            var name2Id = Guid.NewGuid().ToString();

            var tree = new[]
            {
                new RuleTreeNodeDto
                {
                    Id = rootId, IsRoot = true, Level = 0, Children = new[] { typeRuleId, anyGroupId },
                    Data = new RuleOrRuleGroupDto { Id = Guid.NewGuid().ToString(), Kind = "ruleGroup", MatchMode = "All" }
                },
                new RuleTreeNodeDto
                {
                    Id = typeRuleId, Level = 1, Children = Array.Empty<string>(),
                    Data = new RuleOrRuleGroupDto { Id = typeRuleId, Kind = "rule", Criteria = TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Movie", "Movie")) }
                },
                new RuleTreeNodeDto
                {
                    Id = anyGroupId, Level = 1, Children = new[] { name1Id, name2Id },
                    Data = new RuleOrRuleGroupDto { Id = Guid.NewGuid().ToString(), Kind = "ruleGroup", MatchMode = "Any" }
                },
                new RuleTreeNodeDto
                {
                    Id = name1Id, Level = 2, Children = Array.Empty<string>(),
                    Data = new RuleOrRuleGroupDto { Id = name1Id, Kind = "rule", Criteria = TestFixtures.Rule("Movie Name", "is", "string", StringValue.Create("Alpha")) }
                },
                new RuleTreeNodeDto
                {
                    Id = name2Id, Level = 2, Children = Array.Empty<string>(),
                    Data = new RuleOrRuleGroupDto { Id = name2Id, Kind = "rule", Criteria = TestFixtures.Rule("Movie Name", "is", "string", StringValue.Create("Charlie")) }
                }
            };

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("Nested", tree, userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { m1, m2, m3 }, includeExistingItems: false);

            Assert.Equal(new long[] { 1, 3 }, result.Select(x => x.InternalId).OrderBy(x => x).ToArray());
        }

        [Fact]
        public void Validator_RejectsInvalidDtoAndNormalizesCollectionAndLivePlaylist()
        {
            var validator = new SmartPlaylistValidator();
            var validRules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Name", "is", "string", StringValue.Create("Valid")));

            var emptyName = TestFixtures.CreateDto("   ", validRules);
            Assert.Throws<Exception>(() => validator.Validate(emptyName));

            var invalidLimit = TestFixtures.CreateDto(
                "Bad Limit",
                validRules,
                limit: new SmartPlaylistLimitDto { HasLimit = true, MaxItems = 0, OrderBy = "Name" });
            Assert.Throws<Exception>(() => validator.Validate(invalidLimit));

            var livePlaylist = TestFixtures.CreateDto(
                "Live PL",
                validRules,
                smartType: "Playlist",
                updateType: "Live",
                newItemOrder: new SmartPlaylistNewItemOrderDto { HasSort = true, OrderBy = "Name" });
            validator.Validate(livePlaylist);
            Assert.False(livePlaylist.NewItemOrder.HasSort);
        }

        [Fact]
        public void SortJob_AvailableToSortAndUpdateNextUpdate_TracksSchedule()
        {
            var pastJob = new SortJob(new SortJobDto
            {
                Enabled = true,
                UpdateType = "Daily",
                OrderBy = "Name",
                NextUpdate = DateTimeOffset.UtcNow.AddHours(-1)
            });
            Assert.True(pastJob.AvailableToSort());

            pastJob.UpdateNextUpdate();
            Assert.False(pastJob.AvailableToSort());
        }

        [Fact]
        public void IsNotStringOperator_ArrayValues_ExcludesMatchingElementsWithoutDoubleNegation()
        {
            var op = new SmartPlaylist.Domain.Operator.Operators.StringOperators.IsNotStringOperator();
            var target = StringValue.Create("Comedy");

            // Single matching element must return false.
            var onlyComedy = ArrayValue<StringValue>.Create(new[] { StringValue.Create("Comedy") });
            Assert.False(op.Compare(onlyComedy, target));

            // Multi-element array containing a case-insensitive match must return false.
            var mixedComedy = ArrayValue<StringValue>.Create(new[] { StringValue.Create("Action"), StringValue.Create("comedy") });
            Assert.False(op.Compare(mixedComedy, target));

            // Array without the excluded value must return true.
            var noComedy = ArrayValue<StringValue>.Create(new[] { StringValue.Create("Action"), StringValue.Create("Drama") });
            Assert.True(op.Compare(noComedy, target));

            // Empty array has no excluded value and must return true.
            var empty = ArrayValue<StringValue>.Create(Array.Empty<StringValue>());
            Assert.True(op.Compare(empty, target));

            // Scalar string behavior remains unchanged.
            Assert.False(op.Compare(StringValue.Create("comedy"), target));
            Assert.True(op.Compare(StringValue.Create("Drama"), target));
        }

        [Fact]
        public void FilterPlaylistItems_GenreIsNot_ReturnsExactComplement()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Genre", "is not", "string", StringValue.Create("Comedy")));

            var sp = new SmartPlaylist.Domain.SmartPlaylist(TestFixtures.CreateDto("No Comedy", rules, userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());
            var m1 = ctx.CreateMovie(1, "Pure Comedy", 2022, new[] { "Comedy" });
            var m2 = ctx.CreateMovie(2, "Action Comedy", 2022, new[] { "Action", "Comedy" });
            var m3 = ctx.CreateMovie(3, "Pure Drama", 2022, new[] { "Drama" });
            var m4 = ctx.CreateMovie(4, "No Genre", 2022, Array.Empty<string>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { m1, m2, m3, m4 }, includeExistingItems: false);

            Assert.Equal(new long[] { 3, 4 }, result.Select(x => x.InternalId).OrderBy(x => x).ToArray());
        }
    }
}
