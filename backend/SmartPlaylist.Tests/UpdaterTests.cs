using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using Moq;
using SmartPlaylist.Domain;
using SmartPlaylist.Domain.Values;
using SmartPlaylist.Services;
using Xunit;

namespace SmartPlaylist.Tests
{
    [Collection("EmbyLibraryManager")]
    public class UpdaterTests
    {
        [Fact]
        public void PlayListItemsUpdater_StaleCollectionModeSeries_RemovesByEntryIdWithoutDuplicating()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var series = ctx.CreateSeries(10, "Show");
            var season = ctx.CreateSeason(11, "Season 1", series, 1);
            var ep1Current = ctx.CreateEpisode(101, "Ep 1", season, "Show", 1, 1, listItemEntryId: 9001);
            var ep2Current = ctx.CreateEpisode(102, "Ep 2", season, "Show", 1, 2, listItemEntryId: 9002);
            var ep3New = ctx.CreateEpisode(103, "Ep 3", season, "Show", 1, 3);

            var dto = TestFixtures.CreateDto(
                "Stale Mode Playlist",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Episode", "Episode"))),
                smartType: "Playlist",
                collectionMode: "Series",
                updateType: "Live",
                userId: user.Id);
            var sp = new Domain.SmartPlaylist(dto);

            var playlistEntity = new Playlist { InternalId = 555, Id = Guid.NewGuid(), Name = "Stale Mode Playlist" };
            var folder = new StubLibraryUserFolder<Playlist>(
                user,
                playlistEntity,
                sp,
                new BaseItem[] { ep1Current, ep2Current });

            var removedEntries = new List<long>();
            var addedIds = new List<long>();

            var playlistManager = new Mock<IPlaylistManager>();
            playlistManager
                .Setup(m => m.RemoveFromPlaylist(555, It.IsAny<long[]>()))
                .Callback<long, long[]>((_, ids) => removedEntries.AddRange(ids))
                .Returns(Task.CompletedTask);
            playlistManager
                .Setup(m => m.AddToPlaylist(555, It.IsAny<long[]>(), user))
                .Callback<long, long[], User>((_, ids, _) => addedIds.AddRange(ids));

            var updater = new PlayListItemsUpdater(playlistManager.Object);

            var result = updater.UpdateAsync(folder, new BaseItem[] { ep1Current, ep3New });

            Assert.Equal(555, result.internalId);
            Assert.Equal(new long[] { 9002 }, removedEntries);
            Assert.Equal(new long[] { 103 }, addedIds);
            Assert.Contains("Removed: 1 Added: 1", result.message);
        }

        [Fact]
        public void CollectionItemUpdater_ModeSwitchFromItemToSeries_RemovesOldEpisodesAndAddsSeries()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var series = ctx.CreateSeries(10, "Show");
            var season = ctx.CreateSeason(11, "Season 1", series, 1);
            var oldEp1 = ctx.CreateEpisode(101, "Ep 1", season, "Show", 1, 1);
            var oldEp2 = ctx.CreateEpisode(102, "Ep 2", season, "Show", 1, 2);

            var dto = TestFixtures.CreateDto(
                "Switched Collection",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Episode", "Episode"))),
                smartType: "Collection",
                collectionMode: "Series",
                updateType: "Live",
                userId: user.Id);
            var sp = new Domain.SmartPlaylist(dto);

            var boxSet = new BoxSet { InternalId = 777, Id = Guid.NewGuid(), Name = "Switched Collection" };
            var folder = new StubLibraryUserFolder<Folder>(
                user,
                boxSet,
                sp,
                new BaseItem[] { oldEp1, oldEp2 });

            var removedIds = new List<long>();
            var addedIds = new List<long>();

            var collectionManager = new Mock<ICollectionManager>();
            collectionManager
                .Setup(m => m.RemoveFromCollection(boxSet, It.IsAny<long[]>()))
                .Callback<BoxSet, long[]>((_, ids) => removedIds.AddRange(ids));
            collectionManager
                .Setup(m => m.AddToCollection(777, It.IsAny<long[]>()))
                .Callback<long, long[]>((_, ids) => addedIds.AddRange(ids));

            var updater = new CollectionItemUpdater(ctx.LibraryManagerMock.Object, collectionManager.Object);
            var result = updater.UpdateAsync(folder, new BaseItem[] { series });

            Assert.Equal(777, result.internalId);
            Assert.Equal(new long[] { 101, 102 }, removedIds.OrderBy(x => x).ToArray());
            Assert.Equal(new long[] { 10 }, addedIds);
            Assert.Contains("Removed: 2 Added: 1", result.message);
        }

        [Fact]
        public void CollectionItemUpdater_ClearPlaylist_SkipsRemoveCallWhenAlreadyEmpty()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var dto = TestFixtures.CreateDto(
                "Empty Collection",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "is", "string", StringValue.Create("X"))),
                userId: user.Id);
            var sp = new Domain.SmartPlaylist(dto);
            var boxSet = new BoxSet { InternalId = 888, Id = Guid.NewGuid(), Name = "Empty Collection" };
            var folder = new StubLibraryUserFolder<Folder>(user, boxSet, sp, Array.Empty<BaseItem>());

            var collectionManager = new Mock<ICollectionManager>();
            var updater = new CollectionItemUpdater(ctx.LibraryManagerMock.Object, collectionManager.Object);

            var cleared = updater.ClearPlaylist(folder);

            Assert.Equal(0, cleared);
            collectionManager.Verify(m => m.RemoveFromCollection(It.IsAny<BoxSet>(), It.IsAny<long[]>()), Times.Never);
        }

        [Fact]
        public void PlayListItemsUpdater_RemoveItems_SkipsZeroEntryIdsToAvoidMalformedSqlDelete()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var mZeroEntry = ctx.CreateMovie(1, "No Entry Id", listItemEntryId: 0);
            var mValidEntry = ctx.CreateMovie(2, "Valid Entry", listItemEntryId: 42);

            var dto = TestFixtures.CreateDto(
                "PL",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Movie", "Movie"))),
                smartType: "Playlist",
                userId: user.Id);
            var sp = new Domain.SmartPlaylist(dto);
            var pl = new Playlist { InternalId = 556, Id = Guid.NewGuid(), Name = "PL" };
            var folder = new StubLibraryUserFolder<Playlist>(user, pl, sp, new BaseItem[] { mZeroEntry, mValidEntry });

            var removedEntries = new List<long>();
            var playlistManager = new Mock<IPlaylistManager>();
            playlistManager
                .Setup(m => m.RemoveFromPlaylist(556, It.IsAny<long[]>()))
                .Callback<long, long[]>((_, ids) => removedEntries.AddRange(ids))
                .Returns(Task.CompletedTask);

            var updater = new PlayListItemsUpdater(playlistManager.Object);

            // When all items to remove have ListItemEntryId == 0, RemoveFromPlaylist must not be called.
            updater.RemoveItems(folder, new BaseItem[] { mZeroEntry }, Array.Empty<BaseItem>());
            playlistManager.Verify(m => m.RemoveFromPlaylist(It.IsAny<long>(), It.IsAny<long[]>()), Times.Never);

            // When mixed, only valid (> 0) entry IDs are sent.
            updater.RemoveItems(folder, new BaseItem[] { mZeroEntry, mValidEntry }, Array.Empty<BaseItem>());
            Assert.Equal(new long[] { 42 }, removedEntries);
        }
    }
}
