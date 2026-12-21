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
    public class MediaAndExecutionMatrixTests
    {
        [Fact]
        public void AudioCriteria_AlbumArtistTrackDiskAndNullAlbumArtists_FilterSafely()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();

            var track1 = ctx.CreateAudio(
                1,
                "Track One",
                album: "Discovery",
                artists: new[] { "Daft Punk" },
                albumArtists: new[] { "Daft Punk" },
                trackNumber: 3,
                diskNumber: 1);
            var trackNullAlbumArtists = ctx.CreateAudio(
                2,
                "Track Two",
                album: "Other",
                artists: new[] { "Other Artist" },
                albumArtists: null,
                trackNumber: 1,
                diskNumber: 1);

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Audio", "Audio")),
                TestFixtures.Rule("Album", "is", "string", StringValue.Create("Discovery")),
                TestFixtures.Rule("Artist", "contains", "string", StringValue.Create("Daft")),
                TestFixtures.Rule("Album Artist", "contains", "string", StringValue.Create("Daft")),
                TestFixtures.Rule("Track Number", "is in the range", "numberRange", NumberRangeValue.Create(1, 5)),
                TestFixtures.Rule("Disk Number", "is", "number", NumberValue.Create(1)));

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("AudioPL", rules, smartType: "Playlist", userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { track1, trackNullAlbumArtists }, includeExistingItems: false);

            Assert.Single(result);
            Assert.Equal(1, result[0].InternalId);
        }

        [Fact]
        public void VideoMetadataCriteria_RuntimeBitrateRatingsPathOverviewCountryAndNullSafety_MatchExpected()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();

            var m1 = ctx.CreateMovie(1, "High Bitrate SciFi", 2024, genres: new[] { "Sci-Fi" }, tags: new[] { "4K" }, studios: new[] { "A24" });
            m1.RunTimeTicks = TimeSpan.FromMinutes(135).Ticks;
            m1.TotalBitrate = 25_000_000; // 25000 kbps
            m1.CommunityRating = 8.6f;
            m1.CriticRating = 92f;
            m1.Overview = "A gripping space voyage.";
            m1.Path = "/media/movies/4k/High.Bitrate.SciFi.mkv";
            m1.ProductionLocations = new[] { "United States", "United Kingdom" };

            var mNullFields = ctx.CreateMovie(2, "Sparse Film", 2024);
            mNullFields.ProductionLocations = null;
            mNullFields.Overview = null;

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Movie", "Movie")),
                TestFixtures.Rule("Runtime(minutes)", "is greater than", "number", NumberValue.Create(120)),
                TestFixtures.Rule("Bitrate (kbps)", "is greater than", "number", NumberValue.Create(15000)),
                TestFixtures.Rule("Rating (Community)", "is in the range", "numberRange", NumberRangeValue.Create(8.0f, 9.5f)),
                TestFixtures.Rule("Rating (Critic)", "is greater than", "number", NumberValue.Create(80)),
                TestFixtures.Rule("Overview", "contains", "string", StringValue.Create("voyage")),
                TestFixtures.Rule("Path/Filename", "contains", "string", StringValue.Create("/movies/4k/")),
                TestFixtures.Rule("Country", "contains", "string", StringValue.Create("United Kingdom")),
                TestFixtures.Rule("Tag", "contains", "string", StringValue.Create("4K")),
                TestFixtures.Rule("Studio", "is", "string", StringValue.Create("A24")),
                TestFixtures.Rule("Genre", "is", "string", StringValue.Create("Sci-Fi")));

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("RichMovie", rules, userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { m1, mNullFields }, includeExistingItems: false);

            Assert.Single(result);
            Assert.Equal(1, result[0].InternalId);
        }

        [Fact]
        public void EmptyAndNullArrayCriteria_AlbumArtistAndCountry_HandleMissingMetadataForContainsAndIsEmpty()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();

            var trackWithArtist = ctx.CreateAudio(1, "Has AlbumArtist", album: "A", artists: new[] { "X" }, albumArtists: new[] { "Daft Punk" });
            var trackWithoutAlbumArtist = ctx.CreateAudio(2, "Empty AlbumArtist", album: "A", artists: new[] { "X" }, albumArtists: Array.Empty<string>());

            var albumContains = new Domain.SmartPlaylist(TestFixtures.CreateDto(
                "AlbumContains",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Album Artist", "contains", "string", StringValue.Create("Daft"))),
                smartType: "Playlist",
                userId: user.Id));
            var albumEmpty = new Domain.SmartPlaylist(TestFixtures.CreateDto(
                "AlbumEmpty",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Album Artist", "is empty", "empty", EmptyValue.Default)),
                smartType: "Playlist",
                userId: user.Id));

            var audioItems = new BaseItem[] { trackWithArtist, trackWithoutAlbumArtist };
            var albumContainsResult = albumContains.FilterPlaylistItems(new StubUserFolder(user, albumContains, Array.Empty<BaseItem>()), audioItems, includeExistingItems: false);
            var albumEmptyResult = albumEmpty.FilterPlaylistItems(new StubUserFolder(user, albumEmpty, Array.Empty<BaseItem>()), audioItems, includeExistingItems: false);

            Assert.Single(albumContainsResult);
            Assert.Equal(1, albumContainsResult[0].InternalId);
            Assert.Single(albumEmptyResult);
            Assert.Equal(2, albumEmptyResult[0].InternalId);

            var movieWithCountry = ctx.CreateMovie(10, "Has Country", 2024);
            movieWithCountry.ProductionLocations = new[] { "United Kingdom" };
            var movieWithNullCountry = ctx.CreateMovie(11, "Null Country", 2024);
            movieWithNullCountry.ProductionLocations = null;

            var countryContains = new Domain.SmartPlaylist(TestFixtures.CreateDto(
                "CountryContains",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Country", "contains", "string", StringValue.Create("United Kingdom"))),
                userId: user.Id));
            var countryEmpty = new Domain.SmartPlaylist(TestFixtures.CreateDto(
                "CountryEmpty",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Country", "is empty", "empty", EmptyValue.Default)),
                userId: user.Id));

            var movieItems = new BaseItem[] { movieWithCountry, movieWithNullCountry };
            var countryContainsResult = countryContains.FilterPlaylistItems(new StubUserFolder(user, countryContains, Array.Empty<BaseItem>()), movieItems, includeExistingItems: false);
            var countryEmptyResult = countryEmpty.FilterPlaylistItems(new StubUserFolder(user, countryEmpty, Array.Empty<BaseItem>()), movieItems, includeExistingItems: false);

            Assert.Single(countryContainsResult);
            Assert.Equal(10, countryContainsResult[0].InternalId);
            Assert.Single(countryEmptyResult);
            Assert.Equal(11, countryEmptyResult[0].InternalId);
        }

        [Fact]
        public void EpisodeSpecificCriteria_SeasonEpisodeAndEpisodeName_FilterCorrectly()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();

            var series = ctx.CreateSeries(10, "Severance");
            var s1 = ctx.CreateSeason(11, "Season 1", series, 1);
            var s2 = ctx.CreateSeason(12, "Season 2", series, 2);
            var ep1 = ctx.CreateEpisode(101, "Good News About Hell", s1, "Severance", seasonNumber: 1, episodeNumber: 1);
            var ep2 = ctx.CreateEpisode(102, "Hello, Ms. Cobel", s2, "Severance", seasonNumber: 2, episodeNumber: 1);
            var ep3 = ctx.CreateEpisode(103, "Goodbye, Mrs. Selvig", s2, "Severance", seasonNumber: 2, episodeNumber: 2);

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Episode", "Episode")),
                TestFixtures.Rule("Series", "is", "string", StringValue.Create("Severance")),
                TestFixtures.Rule("Season", "is", "number", NumberValue.Create(2)),
                TestFixtures.Rule("Episode", "is", "number", NumberValue.Create(1)),
                TestFixtures.Rule("Episode Name", "starts with", "string", StringValue.Create("Hello")));

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("EpSpecific", rules, smartType: "Playlist", userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { ep1, ep2, ep3 }, includeExistingItems: false);

            Assert.Single(result);
            Assert.Equal(102, result[0].InternalId);
        }

        [Fact]
        public void GlobalIsEmptyOperator_MatchesOnlyItemsWithMissingMetadata()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();

            var withOverview = ctx.CreateMovie(1, "Has Overview", 2024);
            withOverview.Overview = "Some plot summary";
            var withoutOverview = ctx.CreateMovie(2, "No Overview", 2024);
            withoutOverview.Overview = string.Empty;

            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Movie", "Movie")),
                TestFixtures.Rule("Overview", "is empty", "empty", EmptyValue.Default));

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("EmptyOverview", rules, userId: user.Id));
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var result = sp.FilterPlaylistItems(folder, new BaseItem[] { withOverview, withoutOverview }, includeExistingItems: false);

            Assert.Single(result);
            Assert.Equal(2, result[0].InternalId);
        }

        [Theory]
        [InlineData("Manual", false, 0, false, false)]
        [InlineData("Live", false, 0, true, false)]
        [InlineData("Daily", false, 0, true, true)]
        [InlineData("Daily", false, -1, true, true)]
        [InlineData("Daily", false, 2, false, false)]
        [InlineData("Weekly", false, -1, true, true)]
        [InlineData("Weekly", false, 2, false, false)]
        [InlineData("Monthly", false, -1, true, true)]
        [InlineData("Monthly", false, 2, false, false)]
        [InlineData("ShuffleDaily", false, 2, false, false)]
        [InlineData("ShuffleDaily", true, 2, true, false)]
        [InlineData("ShuffleDaily", true, -1, true, true)]
        [InlineData("ShuffleWeekly", false, -1, true, true)]
        [InlineData("ShuffleWeekly", true, 2, true, false)]
        [InlineData("ShuffleMonthly", false, 2, false, false)]
        [InlineData("ShuffleMonthly", true, 2, true, false)]
        public void UpdateTypeAndMonitorModeMatrix_EvaluatesCanUpdateAndIsShuffleDue(
            string updateType,
            bool monitorMode,
            int lastShuffleDaysOffset,
            bool expectedCanUpdate,
            bool expectedIsShuffleDue)
        {
            var rules = TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "is", "string", StringValue.Create("X")));
            var dto = TestFixtures.CreateDto("ScheduleMatrix", rules, updateType: updateType);
            dto.MonitorMode = monitorMode;
            dto.LastShuffleUpdate = lastShuffleDaysOffset == 0
                ? (DateTimeOffset?)null
                : DateTimeOffset.Now.AddDays(lastShuffleDaysOffset);

            var sp = new Domain.SmartPlaylist(dto);

            Assert.Equal(expectedCanUpdate, sp.CanUpdatePlaylist);
            Assert.Equal(expectedIsShuffleDue, sp.IsShuffleDue());
        }

        [Theory]
        [InlineData("Daily", 1)]
        [InlineData("ShuffleDaily", 1)]
        [InlineData("Weekly", 7)]
        [InlineData("ShuffleWeekly", 7)]
        [InlineData("Monthly", 28)]
        [InlineData("ShuffleMonthly", 28)]
        public void UpdateLastShuffleTime_AdvancesNextDueDateForScheduledTypes(string updateType, int minDaysAhead)
        {
            var rules = TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "is", "string", StringValue.Create("X")));
            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("Advance", rules, updateType: updateType));

            var before = DateTimeOffset.Now;
            sp.UpdateLastShuffleTime();

            Assert.True(sp.LastShuffleUpdate.HasValue);
            Assert.True(sp.LastShuffleUpdate.Value.Date >= before.Date.AddDays(minDaysAhead));
            Assert.False(sp.IsShuffleDue());
        }

        [Fact]
        public void Sorter_AdditionalComparers_PlayCountPlayedDateReleaseDateAndAudioOrders()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();

            var m1 = ctx.CreateMovie(1, "Movie 1", 2015);
            m1.PremiereDate = new DateTimeOffset(2015, 3, 1, 0, 0, 0, TimeSpan.Zero);
            m1.PlayCount = 1;
            m1.LastPlayedDate = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);

            var m2 = ctx.CreateMovie(2, "Movie 2", 2024);
            m2.PremiereDate = new DateTimeOffset(2024, 8, 1, 0, 0, 0, TimeSpan.Zero);
            m2.PlayCount = 10;
            m2.LastPlayedDate = new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);

            var m3 = ctx.CreateMovie(3, "Movie 3", 2020);
            m3.PremiereDate = new DateTimeOffset(2020, 6, 1, 0, 0, 0, TimeSpan.Zero);
            m3.PlayCount = 5;
            m3.LastPlayedDate = new DateTimeOffset(2024, 12, 1, 0, 0, 0, TimeSpan.Zero);

            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto(
                "MoreSorts",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Movie", "Movie"))),
                userId: user.Id));
            var items = new BaseItem[] { m1, m2, m3 };

            Assert.Equal(new long[] { 1, 3, 2 }, Sorter.Sort(items, sp, IOrder.GetOrderFromString("Release date asc")).Select(x => x.InternalId).ToArray());
            Assert.Equal(new long[] { 2, 3, 1 }, Sorter.Sort(items, sp, IOrder.GetOrderFromString("Release date desc")).Select(x => x.InternalId).ToArray());
            Assert.Equal(new long[] { 2, 3, 1 }, Sorter.Sort(items, sp, IOrder.GetOrderFromString("Most played")).Select(x => x.InternalId).ToArray());
            Assert.Equal(new long[] { 1, 3, 2 }, Sorter.Sort(items, sp, IOrder.GetOrderFromString("Least played")).Select(x => x.InternalId).ToArray());
            Assert.Equal(new long[] { 2, 3, 1 }, Sorter.Sort(items, sp, IOrder.GetOrderFromString("Played date desc")).Select(x => x.InternalId).ToArray());
            Assert.Equal(new long[] { 1, 3, 2 }, Sorter.Sort(items, sp, IOrder.GetOrderFromString("Played date asc")).Select(x => x.InternalId).ToArray());

            // Audio orders: Album and Artist
            var a1 = ctx.CreateAudio(10, "Song B", album: "Zebra", artists: new[] { "Beta" });
            var a2 = ctx.CreateAudio(11, "Song A", album: "Alpha", artists: new[] { "Alpha" });
            var audios = new BaseItem[] { a1, a2 };

            Assert.Equal(new long[] { 11, 10 }, Sorter.Sort(audios, sp, IOrder.GetOrderFromString("Album")).Select(x => x.InternalId).ToArray());
            Assert.Equal(new long[] { 11, 10 }, Sorter.Sort(audios, sp, IOrder.GetOrderFromString("Artist")).Select(x => x.InternalId).ToArray());

            // Random order preserves exact item set without dropping or duplicating items.
            var randomized = Sorter.Sort(items, sp, IOrder.GetOrderFromString("Random"));
            Assert.Equal(new long[] { 1, 2, 3 }, randomized.Select(x => x.InternalId).OrderBy(x => x).ToArray());
        }
    }
}
