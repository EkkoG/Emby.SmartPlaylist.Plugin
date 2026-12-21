using System;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using SmartPlaylist.Domain;
using SmartPlaylist.Extensions;
using Xunit;

namespace SmartPlaylist.Tests
{
    [Collection("EmbyLibraryManager")]
    public class RollUpAndFolderExpansionTests
    {
        [Fact]
        public void RollUpTo_SeriesMode_RollsEpisodesToDistinctSeries()
        {
            using var ctx = new InMemoryEmbyContext();
            var series = ctx.CreateSeries(100, "Test Show");
            var season1 = ctx.CreateSeason(101, "Season 1", series, 1);
            var season2 = ctx.CreateSeason(102, "Season 2", series, 2);
            var ep1 = ctx.CreateEpisode(1001, "Ep 1", season1, "Test Show", 1, 1);
            var ep2 = ctx.CreateEpisode(1002, "Ep 2", season2, "Test Show", 2, 1);

            var rollTo = CollectionMode.Series.GetAttributeOfType<EpimodeAttribute>();
            var rolled = Domain.SmartPlaylist.RollUpTo(new BaseItem[] { ep1, ep2 }, rollTo);

            Assert.Single(rolled);
            Assert.IsType<Series>(rolled[0]);
            Assert.Equal(100, rolled[0].InternalId);
        }

        [Fact]
        public void RollUpTo_SeasonMode_RollsEpisodesToDistinctSeasons()
        {
            using var ctx = new InMemoryEmbyContext();
            var series = ctx.CreateSeries(200, "Test Show");
            var season1 = ctx.CreateSeason(201, "Season 1", series, 1);
            var season2 = ctx.CreateSeason(202, "Season 2", series, 2);
            var ep1 = ctx.CreateEpisode(2001, "Ep 1", season1, "Test Show", 1, 1);
            var ep2 = ctx.CreateEpisode(2002, "Ep 2", season1, "Test Show", 1, 2);
            var ep3 = ctx.CreateEpisode(2003, "Ep 3", season2, "Test Show", 2, 1);

            var rollTo = CollectionMode.Season.GetAttributeOfType<EpimodeAttribute>();
            var rolled = Domain.SmartPlaylist.RollUpTo(new BaseItem[] { ep1, ep2, ep3 }, rollTo);

            Assert.Equal(2, rolled.Length);
            Assert.All(rolled, item => Assert.IsType<Season>(item));
            Assert.Equal(new long[] { 201, 202 }, rolled.Select(x => x.InternalId).OrderBy(x => x).ToArray());
        }

        [Fact]
        public void RollUpTo_OrphanEpisodeUnderPlainFolder_DropsEpisodeInsteadOfReturningFolder()
        {
            using var ctx = new InMemoryEmbyContext();
            var libraryFolder = ctx.CreateFolder(1, "TV Library");
            var orphanEpisode = ctx.CreateEpisode(3001, "Orphan Ep", libraryFolder, "Unknown");

            var seriesRoll = CollectionMode.Series.GetAttributeOfType<EpimodeAttribute>();
            var seasonRoll = CollectionMode.Season.GetAttributeOfType<EpimodeAttribute>();

            Assert.Empty(Domain.SmartPlaylist.RollUpTo(new BaseItem[] { orphanEpisode }, seriesRoll));
            Assert.Empty(Domain.SmartPlaylist.RollUpTo(new BaseItem[] { orphanEpisode }, seasonRoll));
        }

        [Fact]
        public void RollUpTo_NullInputsOrNullRollTo_HandlesSafelyWithoutThrowing()
        {
            using var ctx = new InMemoryEmbyContext();
            var movie = ctx.CreateMovie(400, "Sample Movie", 2024);
            var dupMovie = ctx.CreateMovie(400, "Sample Movie Copy", 2024);

            Assert.Empty(Domain.SmartPlaylist.RollUpTo(null, new EpimodeAttribute(typeof(Series))));

            var noAttrResult = Domain.SmartPlaylist.RollUpTo(new BaseItem[] { null, movie, dupMovie }, null);
            Assert.Single(noAttrResult);
            Assert.Equal(400, noAttrResult[0].InternalId);

            var nullMediaTypeResult = Domain.SmartPlaylist.RollUpTo(
                new BaseItem[] { null, movie, dupMovie },
                new EpimodeAttribute(null));
            Assert.Single(nullMediaTypeResult);
            Assert.Equal(400, nullMediaTypeResult[0].InternalId);
        }

        [Fact]
        public void RollUpTo_MixedMoviesAndEpisodes_KeepsMoviesAndRollsEpisodes()
        {
            using var ctx = new InMemoryEmbyContext();
            var movie = ctx.CreateMovie(500, "Sample Movie", 2023);
            var series = ctx.CreateSeries(501, "Sample Show");
            var season = ctx.CreateSeason(502, "Season 1", series, 1);
            var ep = ctx.CreateEpisode(5001, "Ep 1", season, "Sample Show");

            var rollTo = CollectionMode.Series.GetAttributeOfType<EpimodeAttribute>();
            var rolled = Domain.SmartPlaylist.RollUpTo(new BaseItem[] { movie, ep }, rollTo);

            Assert.Equal(2, rolled.Length);
            Assert.Equal(new long[] { 500, 501 }, rolled.Select(x => x.InternalId).OrderBy(x => x).ToArray());
        }

        [Fact]
        public void ExpandFolders_ExpandsSeriesAndDeduplicatesWithLeafItems()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var movie = ctx.CreateMovie(600, "Leaf Movie");
            var series = ctx.CreateSeries(601, "Expanded Show");
            var season = ctx.CreateSeason(602, "Season 1", series, 1);
            var ep1 = ctx.CreateEpisode(6001, "Ep 1", season, "Expanded Show", 1, 1);
            var ep2 = ctx.CreateEpisode(6002, "Ep 2", season, "Expanded Show", 1, 2);
            var unsavedFolder = new Folder { InternalId = 0, Id = Guid.NewGuid(), Name = "Unsaved" };

            Assert.Empty(UserFolder.ExpandFolders(null, user));
            Assert.Empty(UserFolder.ExpandFolders(Array.Empty<BaseItem>(), user));

            // Passing both Series folder and ep1 directly must return {movie, ep1, ep2} without duplicates.
            var expanded = UserFolder.ExpandFolders(new BaseItem[] { null, movie, series, ep1, unsavedFolder }, user);
            Assert.Equal(new long[] { 600, 6001, 6002 }, expanded.Select(x => x.InternalId).OrderBy(x => x).ToArray());
        }
    }
}
