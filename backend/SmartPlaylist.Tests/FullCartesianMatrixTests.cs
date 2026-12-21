using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using SmartPlaylist.Contracts;
using SmartPlaylist.Domain;
using SmartPlaylist.Domain.Values;
using Xunit;

namespace SmartPlaylist.Tests
{
    [Collection("EmbyLibraryManager")]
    public class FullCartesianMatrixTests
    {
        public static IEnumerable<object[]> MediaTypePairs()
        {
            var types = new[] { "Movie", "Episode", "Audio", "MusicVideo", "Video" };
            foreach (var target in types)
            {
                foreach (var op in new[] { "is", "is not" })
                {
                    yield return new object[] { target, op };
                }
            }
        }

        [Theory]
        [MemberData(nameof(MediaTypePairs))]
        public void MediaTypeMatrix_AllFiveTypesAcrossIsAndIsNot_MatchExactSubset(string targetType, string opName)
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();

            var movie = ctx.CreateMovie(1, "M1", 2024);
            var series = ctx.CreateSeries(2, "S1");
            var season = ctx.CreateSeason(3, "Season 1", series, 1);
            var ep = ctx.CreateEpisode(4, "E1", season, "S1", 1, 1);
            var audio = ctx.CreateAudio(5, "A1");
            var mv = ctx.Register(new MusicVideo { InternalId = 6, Id = Guid.NewGuid(), Name = "MV1", Path = "/media/mv.mkv" });
            ctx.SetItemLinks(mv);
            var hv = ctx.Register(new Video { InternalId = 7, Id = Guid.NewGuid(), Name = "HV1", Path = "/media/hv.mkv" });
            ctx.SetItemLinks(hv);

            var all = new BaseItem[] { movie, ep, audio, mv, hv };
            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Media Type", opName, "listMapValue", new ListMapValue(targetType, targetType)));

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto($"MT_{targetType}_{opName}", rules, userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, all, includeExistingItems: false);

            if (opName == "is")
            {
                Assert.Single(result);
                Assert.Equal(targetType, result[0].GetType().Name);
            }
            else
            {
                Assert.Equal(all.Length - 1, result.Length);
                Assert.DoesNotContain(result, x => x.GetType().Name == targetType);
            }
        }

        public static IEnumerable<object[]> SmartTypeCollectionModeUpdateTypeMatrix()
        {
            var smartTypes = new[] { "Collection", "Playlist" };
            var modes = new[] { "Item", "Season", "Series" };
            var updates = new[] { "Live", "Manual", "Daily", "Weekly", "Monthly", "ShuffleDaily", "ShuffleWeekly", "ShuffleMonthly" };
            foreach (var st in smartTypes)
            {
                foreach (var mode in modes)
                {
                    foreach (var upd in updates)
                    {
                        yield return new object[] { st, mode, upd };
                    }
                }
            }
        }

        [Theory]
        [MemberData(nameof(SmartTypeCollectionModeUpdateTypeMatrix))]
        public void FullExecutionModeCartesianMatrix_48Combinations_ProduceConsistentOutput(
            string smartType,
            string collectionMode,
            string updateType)
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();

            var s1 = ctx.CreateSeries(10, "Show One");
            var sn1 = ctx.CreateSeason(11, "Season 1", s1, 1);
            var sn2 = ctx.CreateSeason(12, "Season 2", s1, 2);
            var ep1 = ctx.CreateEpisode(101, "Ep 1", sn1, "Show One", 1, 1);
            var ep2 = ctx.CreateEpisode(102, "Ep 2", sn1, "Show One", 1, 2);
            var ep3 = ctx.CreateEpisode(103, "Ep 3", sn2, "Show One", 2, 1);

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Episode", "Episode")),
                TestFixtures.Rule("Series", "is", "string", StringValue.Create("Show One")));

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto(
                $"Cart_{smartType}_{collectionMode}_{updateType}",
                rules,
                smartType: smartType,
                collectionMode: collectionMode,
                updateType: updateType,
                userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { ep1, ep2, ep3 }, includeExistingItems: false);

            if (smartType == "Collection" && collectionMode == "Series")
            {
                Assert.Single(result);
                Assert.IsType<Series>(result[0]);
            }
            else if (smartType == "Collection" && collectionMode == "Season")
            {
                Assert.Equal(2, result.Length);
                Assert.All(result, x => Assert.IsType<Season>(x));
            }
            else
            {
                // Playlist NEVER rolls up regardless of CollectionMode; Collection+Item stays Episode.
                Assert.Equal(3, result.Length);
                Assert.All(result, x => Assert.IsType<Episode>(x));
            }
        }

        [Theory]
        [InlineData("is", 2020, 2020, 2020, 1)]
        [InlineData("is in the range", 2020, 2022, 2020, 1)]
        [InlineData("is in the range", 2020, 2022, 2021, 1)]
        [InlineData("is in the range", 2020, 2022, 2022, 1)]
        [InlineData("is in the range", 2020, 2022, 2019, 0)]
        [InlineData("is in the range", 2020, 2022, 2023, 0)]
        public void NumberRangeBoundaryMatrix_InclusiveBounds(string opName, float lo, float hi, int movieYear, int expectedCount)
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var movie = ctx.CreateMovie(1, "Boundary Film", movieYear);

            object val = opName == "is" ? (object)NumberValue.Create(lo) : NumberRangeValue.Create(lo, hi);
            string opType = opName == "is" ? "number" : "numberRange";
            var rules = TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Year", opName, opType, val));

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("NumRange", rules, userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { movie }, includeExistingItems: false);
            Assert.Equal(expectedCount, result.Length);
        }

        [Theory]
        [InlineData("Favorite", "is", true, 1)]
        [InlineData("Favorite", "is", false, 0)]
        [InlineData("Favorite", "is not", true, 0)]
        [InlineData("Favorite", "is not", false, 1)]
        [InlineData("None", "is", false, 1)]
        [InlineData("None", "is", true, 0)]
        public void ListValueFavoriteMatrix_IsAndIsNotAcrossStates(string expectedVal, string opName, bool isFav, int expectedCount)
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var movie = ctx.CreateMovie(1, "Fav Matrix", 2024);
            ctx.SetUserData(user, movie, isFavorite: isFav);

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Favorite", opName, "listValue", ListValue.Create(expectedVal)));
            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("FavMat", rules, userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { movie }, includeExistingItems: false);
            Assert.Equal(expectedCount, result.Length);
        }

        [Fact]
        public void DeeplyNestedRuleGroups_ThreeLevelsAllAnyAll_EvaluatesCorrectly()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();

            var m1 = ctx.CreateMovie(1, "Match A", 2024, genres: new[] { "Sci-Fi" });
            var m2 = ctx.CreateMovie(2, "Match B", 1999, genres: new[] { "Drama" }, tags: new[] { "Classic" });
            var m3 = ctx.CreateMovie(3, "No Match", 1999, genres: new[] { "Comedy" });

            // WHERE MediaType=Movie AND ( (Year>=2020 AND Genre=Sci-Fi) OR (Year<2000 AND Tag=Classic) )
            var root = Guid.NewGuid().ToString();
            var rType = Guid.NewGuid().ToString();
            var gAny = Guid.NewGuid().ToString();
            var gNew = Guid.NewGuid().ToString();
            var gOld = Guid.NewGuid().ToString();
            var rY1 = Guid.NewGuid().ToString();
            var rG1 = Guid.NewGuid().ToString();
            var rY2 = Guid.NewGuid().ToString();
            var rT2 = Guid.NewGuid().ToString();

            var tree = new[]
            {
                new RuleTreeNodeDto { Id = root, IsRoot = true, Level = 0, Children = new[] { rType, gAny }, Data = new RuleOrRuleGroupDto { Id = Guid.NewGuid().ToString(), Kind = "ruleGroup", MatchMode = "All" } },
                new RuleTreeNodeDto { Id = rType, Level = 1, Children = Array.Empty<string>(), Data = new RuleOrRuleGroupDto { Id = rType, Kind = "rule", Criteria = TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Movie", "Movie")) } },
                new RuleTreeNodeDto { Id = gAny, Level = 1, Children = new[] { gNew, gOld }, Data = new RuleOrRuleGroupDto { Id = Guid.NewGuid().ToString(), Kind = "ruleGroup", MatchMode = "Any" } },
                new RuleTreeNodeDto { Id = gNew, Level = 2, Children = new[] { rY1, rG1 }, Data = new RuleOrRuleGroupDto { Id = Guid.NewGuid().ToString(), Kind = "ruleGroup", MatchMode = "All" } },
                new RuleTreeNodeDto { Id = gOld, Level = 2, Children = new[] { rY2, rT2 }, Data = new RuleOrRuleGroupDto { Id = Guid.NewGuid().ToString(), Kind = "ruleGroup", MatchMode = "All" } },
                new RuleTreeNodeDto { Id = rY1, Level = 3, Children = Array.Empty<string>(), Data = new RuleOrRuleGroupDto { Id = rY1, Kind = "rule", Criteria = TestFixtures.Rule("Year", "is greater than", "number", NumberValue.Create(2020)) } },
                new RuleTreeNodeDto { Id = rG1, Level = 3, Children = Array.Empty<string>(), Data = new RuleOrRuleGroupDto { Id = rG1, Kind = "rule", Criteria = TestFixtures.Rule("Genre", "is", "string", StringValue.Create("Sci-Fi")) } },
                new RuleTreeNodeDto { Id = rY2, Level = 3, Children = Array.Empty<string>(), Data = new RuleOrRuleGroupDto { Id = rY2, Kind = "rule", Criteria = TestFixtures.Rule("Year", "is less than", "number", NumberValue.Create(2000)) } },
                new RuleTreeNodeDto { Id = rT2, Level = 3, Children = Array.Empty<string>(), Data = new RuleOrRuleGroupDto { Id = rT2, Kind = "rule", Criteria = TestFixtures.Rule("Tag", "is", "string", StringValue.Create("Classic")) } }
            };

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("DeepNest", tree, userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { m1, m2, m3 }, includeExistingItems: false);
            Assert.Equal(new long[] { 1, 2 }, result.Select(x => x.InternalId).OrderBy(x => x).ToArray());
        }
    }
}
