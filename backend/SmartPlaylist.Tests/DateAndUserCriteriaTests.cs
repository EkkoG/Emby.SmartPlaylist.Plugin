using System;
using System.Linq;
using MediaBrowser.Controller.Entities;
using SmartPlaylist.Contracts;
using SmartPlaylist.Domain;
using SmartPlaylist.Domain.Values;
using Xunit;

namespace SmartPlaylist.Tests
{
    [Collection("EmbyLibraryManager")]
    public class DateAndUserCriteriaTests
    {
        [Theory]
        [InlineData("is", 0, true)]
        [InlineData("is", -1, false)]
        [InlineData("is not", -1, true)]
        [InlineData("is not", 0, false)]
        [InlineData("is before", 1, true)]
        [InlineData("is before", 0, false)]
        [InlineData("is before", -1, false)]
        [InlineData("is after", -1, true)]
        [InlineData("is after", 0, false)]
        [InlineData("is after", 1, false)]
        public void DateOperators_DateAddedComparisons_MatchExpectedCalendarDates(string opName, int targetOffsetDays, bool expectedMatch)
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var baseDate = new DateTimeOffset(2025, 6, 15, 23, 45, 0, TimeSpan.FromHours(8));
            var movie = ctx.CreateMovie(1, "Midyear Film", 2025, dateCreated: baseDate);

            // Different time-of-day on the target date must still compare by calendar date.
            var target = new DateTimeOffset(2025, 6, 15, 1, 5, 0, TimeSpan.FromHours(8)).AddDays(targetOffsetDays);
            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Date Added", opName, "date", DateValue.Create(target)));

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("DateOp", rules, userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { movie }, includeExistingItems: false);
            Assert.Equal(expectedMatch ? 1 : 0, result.Length);
        }

        [Theory]
        [InlineData("2025-06-01", "2025-06-30", true)]
        [InlineData("2025-06-15", "2025-06-15", true)]
        [InlineData("2025-06-16", "2025-06-30", false)]
        [InlineData("2025-05-01", "2025-06-14", false)]
        public void DateRangeOperator_BoundaryDatesWithTimeOfDay_MatchInclusively(string fromIso, string toIso, bool expectedMatch)
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var movie = ctx.CreateMovie(1, "June Film", 2025, dateCreated: new DateTimeOffset(2025, 6, 15, 10, 0, 0, TimeSpan.Zero));

            // Non-midnight From/To timestamps must still match by calendar date (Bazzu85 p.25 regression).
            var from = DateTimeOffset.Parse(fromIso + "T23:55:00+00:00");
            var to = DateTimeOffset.Parse(toIso + "T00:05:00+00:00");
            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Date Added", "is in the range", "dateRange", DateRangeValue.Create(from, to)));

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("DateRange", rules, userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { movie }, includeExistingItems: false);
            Assert.Equal(expectedMatch ? 1 : 0, result.Length);
        }

        [Theory]
        [InlineData("is in the last", 1, PeriodType.Days, 0, true)]
        [InlineData("is in the last", 1, PeriodType.Days, -1, true)]
        [InlineData("is in the last", 1, PeriodType.Days, -2, false)]
        [InlineData("is not in the last", 1, PeriodType.Days, -2, true)]
        [InlineData("is not in the last", 1, PeriodType.Days, -1, false)]
        [InlineData("is in the last", 2, PeriodType.Weeks, -10, true)]
        [InlineData("is in the last", 2, PeriodType.Weeks, -20, false)]
        [InlineData("is not in the last", 2, PeriodType.Weeks, -20, true)]
        [InlineData("is in the last", 1, PeriodType.Months, -15, true)]
        [InlineData("is in the last", 1, PeriodType.Months, -45, false)]
        public void LastPeriodOperators_DaysWeeksMonths_MatchInclusively(
            string opName,
            int amount,
            PeriodType periodType,
            int itemOffsetDays,
            bool expectedMatch)
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var itemDate = DateTimeOffset.UtcNow.AddDays(itemOffsetDays);
            var movie = ctx.CreateMovie(1, "Recent Film", 2026, dateCreated: itemDate);

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Date Added", opName, "lastPeriod", LastPeriodValue.Create(amount, periodType)));

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("LastPeriod", rules, userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { movie }, includeExistingItems: false);
            Assert.Equal(expectedMatch ? 1 : 0, result.Length);
        }

        [Theory]
        [InlineData(-8)]
        [InlineData(0)]
        [InlineData(8)]
        [InlineData(14)]
        public void LastPeriodOperator_UtcAndNonUtcOffsets_MatchTodayWithoutTimezoneSkew(int offsetHours)
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var offset = TimeSpan.FromHours(offsetHours);
            var nowAtOffset = DateTimeOffset.UtcNow.ToOffset(offset);
            var movie = ctx.CreateMovie(1, "Timezone Film", 2026, dateCreated: nowAtOffset);

            var rulesIn = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Date Added", "is in the last", "lastPeriod", LastPeriodValue.Create(0, PeriodType.Days)));
            var rulesNotIn = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Date Added", "is not in the last", "lastPeriod", LastPeriodValue.Create(0, PeriodType.Days)));

            var spIn = new Domain.SmartPlaylist(TestFixtures.CreateDto("TzIn", rulesIn, userId: user.Id));
            var spNotIn = new Domain.SmartPlaylist(TestFixtures.CreateDto("TzNotIn", rulesNotIn, userId: user.Id));

            Assert.Single(spIn.FilterPlaylistItems(new StubUserFolder(user, spIn, Array.Empty<BaseItem>()), new BaseItem[] { movie }, includeExistingItems: false));
            Assert.Empty(spNotIn.FilterPlaylistItems(new StubUserFolder(user, spNotIn, Array.Empty<BaseItem>()), new BaseItem[] { movie }, includeExistingItems: false));
        }

        [Fact]
        public void DateValue_MinValueWithPositiveOffset_DoesNotThrow()
        {
            var minUtc = new DateValue(DateTimeOffset.MinValue);
            var minPositiveOffset = new DateValue(new DateTimeOffset(1, 1, 1, 8, 0, 0, TimeSpan.FromHours(8)));

            Assert.Equal(1, minUtc.Value.Year);
            Assert.Equal(1, minPositiveOffset.Value.Year);
            Assert.Equal(TimeSpan.Zero, minPositiveOffset.Value.Offset);
            Assert.Equal(minUtc, minPositiveOffset);
        }

        [Fact]
        public void ReleaseDateAndDateModifiedCriteria_FilterItemsCorrectly()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var oldMovie = ctx.CreateMovie(1, "Old Release", 2010);
            oldMovie.PremiereDate = new DateTimeOffset(2010, 5, 1, 0, 0, 0, TimeSpan.Zero);
            oldMovie.DateLastSaved = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

            var newMovie = ctx.CreateMovie(2, "New Release", 2024);
            newMovie.PremiereDate = new DateTimeOffset(2024, 5, 1, 0, 0, 0, TimeSpan.Zero);
            newMovie.DateLastSaved = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

            // Also verify DateTimeOffset.MinValue does not throw in positive UTC offset timezones.
            var unsetDateMovie = ctx.CreateMovie(3, "Unset Date", 2024);
            unsetDateMovie.PremiereDate = new DateTimeOffset(2024, 5, 1, 0, 0, 0, TimeSpan.Zero);
            unsetDateMovie.DateLastSaved = DateTimeOffset.MinValue;

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Release date", "is after", "date", DateValue.Create(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero))),
                TestFixtures.Rule("Date Modified", "is after", "date", DateValue.Create(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero))));

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("ReleaseAndMod", rules, userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { oldMovie, newMovie, unsetDateMovie }, includeExistingItems: false);
            Assert.Single(result);
            Assert.Equal(2, result[0].InternalId);
        }

        [Theory]
        [InlineData("is true", true, true)]
        [InlineData("is true", false, false)]
        [InlineData("is false", false, true)]
        [InlineData("is false", true, false)]
        public void PlayedBoolOperators_IsolatePerUser(string opName, bool userAPlayed, bool expectedForUserA)
        {
            using var ctx = new InMemoryEmbyContext();
            var userA = TestFixtures.CreateUser();
            var userB = TestFixtures.CreateUser();
            var movie = ctx.CreateMovie(1, "Shared Movie", 2024);

            ctx.SetUserData(userA, movie, played: userAPlayed, playCount: userAPlayed ? 1 : 0);
            ctx.SetUserData(userB, movie, played: !userAPlayed, playCount: !userAPlayed ? 3 : 0);

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Played", opName, "bool", BoolValue.Create(true)));

            var spA = new Domain.SmartPlaylist(TestFixtures.CreateDto("PlayedA", rules, userId: userA.Id));
            var spB = new Domain.SmartPlaylist(TestFixtures.CreateDto("PlayedB", rules, userId: userB.Id));

            var resA = spA.FilterPlaylistItems(new StubUserFolder(userA, spA, Array.Empty<BaseItem>()), new BaseItem[] { movie }, includeExistingItems: false);
            var resB = spB.FilterPlaylistItems(new StubUserFolder(userB, spB, Array.Empty<BaseItem>()), new BaseItem[] { movie }, includeExistingItems: false);

            Assert.Equal(expectedForUserA ? 1 : 0, resA.Length);
            Assert.Equal(expectedForUserA ? 0 : 1, resB.Length);
        }

        [Fact]
        public void PlayCountFavoriteAndLastPlayedCriteria_IsolateTwoUsersIndependently()
        {
            using var ctx = new InMemoryEmbyContext();
            var userA = TestFixtures.CreateUser();
            var userB = TestFixtures.CreateUser();
            var movie = ctx.CreateMovie(1, "Rewatched Favorite", 2023);
            movie.CustomRating = "A+";

            ctx.SetUserData(userA, movie, played: true, playCount: 5, isFavorite: true, lastPlayedDate: DateTimeOffset.UtcNow.AddDays(-2));
            ctx.SetUserData(userB, movie, played: false, playCount: 0, isFavorite: false, lastPlayedDate: null);

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Play Count", "is greater than", "number", NumberValue.Create(3)),
                TestFixtures.Rule("Favorite", "is", "listValue", ListValue.Create("Favorite")),
                TestFixtures.Rule("Last Played", "is in the last", "lastPeriod", LastPeriodValue.Create(7, PeriodType.Days)),
                TestFixtures.Rule("Rating (Custom)", "is", "string", StringValue.Create("A+")));

            var spA = new Domain.SmartPlaylist(TestFixtures.CreateDto("UserA", rules, userId: userA.Id));
            var spB = new Domain.SmartPlaylist(TestFixtures.CreateDto("UserB", rules, userId: userB.Id));

            var resA = spA.FilterPlaylistItems(new StubUserFolder(userA, spA, Array.Empty<BaseItem>()), new BaseItem[] { movie }, includeExistingItems: false);
            var resB = spB.FilterPlaylistItems(new StubUserFolder(userB, spB, Array.Empty<BaseItem>()), new BaseItem[] { movie }, includeExistingItems: false);

            Assert.Single(resA);
            Assert.Empty(resB);
        }

        [Fact]
        public void FavoriteTreeCrawl_InheritsFavoriteFromParentSeriesPerUser()
        {
            using var ctx = new InMemoryEmbyContext();
            var userA = TestFixtures.CreateUser();
            var userB = TestFixtures.CreateUser();

            var series = ctx.CreateSeries(10, "Loved Show");
            var season = ctx.CreateSeason(11, "Season 1", series, 1);
            var ep = ctx.CreateEpisode(101, "Ep 1", season, "Loved Show", 1, 1);

            // Favorite is set only on parent Series for userA, not on Episode or userB.
            ctx.SetUserData(userA, series, isFavorite: true);
            ctx.SetUserData(userB, series, isFavorite: false);

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Episode", "Episode")),
                TestFixtures.Rule("Favorite (Tree Crawl)", "is", "listValue", ListValue.Create("Favorite")));

            var spA = new Domain.SmartPlaylist(TestFixtures.CreateDto("FavTvA", rules, smartType: "Collection", collectionMode: "Series", userId: userA.Id));
            var spB = new Domain.SmartPlaylist(TestFixtures.CreateDto("FavTvB", rules, smartType: "Collection", collectionMode: "Series", userId: userB.Id));

            var resA = spA.FilterPlaylistItems(new StubUserFolder(userA, spA, Array.Empty<BaseItem>()), new BaseItem[] { ep }, includeExistingItems: false);
            var resB = spB.FilterPlaylistItems(new StubUserFolder(userB, spB, Array.Empty<BaseItem>()), new BaseItem[] { ep }, includeExistingItems: false);

            Assert.Single(resA);
            Assert.Equal(10, resA[0].InternalId);
            Assert.Empty(resB);
        }
    }
}
