using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Serialization;
using Moq;
using SmartPlaylist.Comparers;
using SmartPlaylist.Contracts;
using SmartPlaylist.Domain;
using SmartPlaylist.Domain.CriteriaDefinition.CriteriaDefinitions;
using SmartPlaylist.Domain.Operator.Operators.NumberOperators;
using SmartPlaylist.Domain.Operator.Operators.StringOperators;
using SmartPlaylist.Domain.Rule;
using SmartPlaylist.Domain.Values;
using SmartPlaylist.Handlers.CommandHandlers;
using SmartPlaylist.Handlers.Commands;
using SmartPlaylist.Infrastructure;
using SmartPlaylist.Infrastructure.Queue;
using SmartPlaylist.Parsers.JsonValueParsers;
using SmartPlaylist.Services;
using SmartPlaylist.Services.SmartPlaylist;
using Xunit;

namespace SmartPlaylist.Tests
{
    [Collection("EmbyLibraryManager")]
    public class SecurityAndEngineHardeningTests
    {
        private sealed class StreamMovie : Movie
        {
            private readonly List<MediaStream> _streams;
            public StreamMovie(long id, string name, List<MediaStream> streams)
            {
                InternalId = id;
                Id = Guid.NewGuid();
                Name = name;
                _streams = streams;
            }
            public override List<MediaStream> GetMediaStreams() => _streams;
        }

        [Fact]
        public void EmbeddedResources_ContainValidAmdBaseViewControllerAndHtml()
        {
            var asm = typeof(Plugin).Assembly;
            var ver = asm.GetName().Version;
            var versionStr = $"{ver.Major}.{ver.Minor}.{ver.Build}.{ver.Revision}";

            var jsResourceName = $"SmartPlaylist.Configuration.smartplaylist.{versionStr}.js";
            var htmlResourceName = $"SmartPlaylist.Configuration.smartplaylist.{versionStr}.html";

            using var jsStream = asm.GetManifestResourceStream(jsResourceName);
            Assert.NotNull(jsStream);
            using var jsReader = new StreamReader(jsStream, Encoding.UTF8);
            var js = jsReader.ReadToEnd().TrimStart();

            Assert.True(js.Length > 100_000, $"Embedded JS unexpectedly small: {js.Length}");
            Assert.StartsWith("define(", js);
            Assert.Contains("__smartPlaylistRoots", js);
            Assert.Contains("viewshow", js);
            Assert.Contains("viewhide", js);
            Assert.Contains("viewdestroy", js);
            Assert.Contains("destroy", js);
            Assert.DoesNotContain(".prototype.onResume", js);
            Assert.DoesNotContain(".prototype.onPause", js);

            using var htmlStream = asm.GetManifestResourceStream(htmlResourceName);
            Assert.NotNull(htmlStream);
            using var htmlReader = new StreamReader(htmlStream, Encoding.UTF8);
            var html = htmlReader.ReadToEnd();

            Assert.Contains($"data-controller=\"__plugin/smartplaylist.{versionStr}.js\"", html);
            Assert.Contains("id=\"smartplaylist-root\"", html);
            Assert.DoesNotContain("<<div", html);
        }

        [Fact]
        public void SmartPlaylistFileSystem_BlocksPathTraversalAndFiltersJsonOnly()
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), $"sp_fs_test_{Guid.NewGuid():N}");
            try
            {
                var appPaths = new Mock<IServerApplicationPaths>();
                appPaths.SetupGet(x => x.DataPath).Returns(tempRoot);
                var fs = new SmartPlaylistFileSystem(appPaths.Object);
                var userId = Guid.NewGuid();
                var validId = Guid.NewGuid().ToString("D");

                Assert.Throws<ArgumentException>(() => fs.GetSmartPlaylistLog(userId, "../other/secret"));
                Assert.Throws<ArgumentException>(() => fs.GetSmartPlaylistLog(userId, "/etc/passwd"));
                Assert.Throws<ArgumentException>(() => fs.GetSmartPlaylistPath(userId, "..\\evil"));
                Assert.False(fs.PlaylistFileExists(userId, "../not-a-guid"));

                var jsonPath = fs.GetSmartPlaylistPath(userId, validId);
                var logPath = fs.GetSmartPlaylistLog(userId, validId);
                File.WriteAllText(jsonPath, "{}");
                File.WriteAllText(logPath, "log");
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(jsonPath), "bad.failed"), "bad");

                var files = fs.GetSmartPlaylistFilePaths(userId);
                Assert.Single(files);
                Assert.EndsWith(".json", files[0], StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
        }

        [Fact]
        public async Task SmartPlaylistStore_ImportAsync_BlocksZipSlipReassignsCrossUserIdAndSanitizesNotes()
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), $"sp_import_test_{Guid.NewGuid():N}");
            try
            {
                var appPaths = new Mock<IServerApplicationPaths>();
                appPaths.SetupGet(x => x.DataPath).Returns(tempRoot);
                var fs = new SmartPlaylistFileSystem(appPaths.Object);

                var serializer = new Mock<IJsonSerializer>();
                serializer
                    .Setup(x => x.SerializeToFile(It.IsAny<object>(), It.IsAny<string>()))
                    .Callback<object, string>((obj, path) =>
                    {
                        var dto = (SmartPlaylistDto)obj;
                        File.WriteAllText(path, $"{dto.Id}|{dto.UserId}|{dto.Name}|{dto.Notes}");
                    });
                serializer
                    .Setup(x => x.DeserializeFromStreamAsync<SmartPlaylistDto>(It.IsAny<Stream>()))
                    .Returns<Stream>(async s =>
                    {
                        using var reader = new StreamReader(s, Encoding.UTF8, false, 1024, leaveOpen: true);
                        var content = await reader.ReadToEndAsync();
                        var parts = content.Split('|');
                        var d = TestFixtures.CreateDto(
                            parts[2],
                            TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "is", "string", StringValue.Create("Alpha"))),
                            userId: Guid.Parse(parts[1]));
                        d.Id = parts[0];
                        d.Notes = parts.Length > 3 ? parts[3] : "";
                        return d;
                    });

                var store = new SmartPlaylistStore(serializer.Object, fs);
                var userA = Guid.NewGuid();
                var userB = Guid.NewGuid();
                var sharedId = Guid.NewGuid().ToString("D");

                var dtoA = TestFixtures.CreateDto(
                    "UserA List",
                    TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "is", "string", StringValue.Create("Alpha"))),
                    userId: userA);
                dtoA.Id = sharedId;
                store.Save(dtoA);

                byte[] zipBytes;
                using (var ms = new MemoryStream())
                {
                    using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        var evil = archive.CreateEntry("../../escaped.json");
                        using (var sw = new StreamWriter(evil.Open()))
                            sw.Write($"{Guid.NewGuid():D}|{userB}|Evil|bad");

                        var valid = archive.CreateEntry($"{sharedId}.json");
                        using (var sw = new StreamWriter(valid.Open()))
                            sw.Write($"{sharedId}|{userA}|Shared List|<script>alert(1)</script>Hello");
                    }
                    zipBytes = ms.ToArray();
                }

                var summary = await store.ImportAsync(zipBytes, userB);

                Assert.Equal("Added: 1, Updated: 0, Failed: 1", summary);
                Assert.False(File.Exists(Path.Combine(tempRoot, "escaped.json")));

                var userBFiles = fs.GetSmartPlaylistFilePaths(userB);
                Assert.Single(userBFiles);
                var userBId = Path.GetFileNameWithoutExtension(userBFiles[0]);
                Assert.NotEqual(sharedId, userBId);

                var savedText = File.ReadAllText(userBFiles[0]);
                Assert.DoesNotContain("<script>", savedText, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("Hello", savedText);
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
        }

        [Fact]
        public async Task CacheableSmartPlaylistStore_ReturnsNullOnMissingIdAndSurvivesDuplicateIds()
        {
            var dupId = Guid.NewGuid().ToString("D");
            var dtoA = TestFixtures.CreateDto("A", TestFixtures.CreateRuleTree("All"), userId: Guid.NewGuid());
            dtoA.Id = dupId;
            var dtoB = TestFixtures.CreateDto("B", TestFixtures.CreateRuleTree("All"), userId: Guid.NewGuid());
            dtoB.Id = dupId;

            var mockStore = new Mock<ISmartPlaylistStore>();
            mockStore.Setup(x => x.GetAllSmartPlaylistsAsync()).ReturnsAsync(new[] { dtoA, dtoB });

            var cacheStore = new CacheableSmartPlaylistStore(mockStore.Object);
            var all = await cacheStore.GetAllSmartPlaylistsAsync();
            Assert.Single(all);

            var missing = await cacheStore.GetSmartPlaylistAsync(Guid.NewGuid());
            Assert.Null(missing);
        }

        [Fact]
        public void DataUrl_RejectsMalformedAndOversizedPayloads()
        {
            Assert.Throws<ArgumentException>(() => new DataUrl(""));
            Assert.Throws<FormatException>(() => new DataUrl("not-a-data-url"));
            Assert.Throws<ArgumentException>(() => new DataUrl(new string('A', DataUrl.MaxDataUrlLength + 1)));

            var valid = new DataUrl("data:application/zip;base64,UEsFBgAAAAAAAAAAAAAAAAAAAAAAAA==");
            Assert.Equal("application/zip", valid.ContentType);
            Assert.Equal(0x50, valid.FileData[0]);
            Assert.Equal(0x4B, valid.FileData[1]);
        }

        [Fact]
        public void SmartPlaylistValidator_SanitizesNotesAndBlocksSelfReference()
        {
            var validator = new SmartPlaylistValidator();
            var id = Guid.NewGuid().ToString("D");
            var rules = TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "is", "string", StringValue.Create("X")));

            var dto = TestFixtures.CreateDto("My List", rules);
            dto.Id = id;
            dto.Notes = "<b>Safe</b> <img src=x onerror=alert(1)> note";
            validator.Validate(dto);
            Assert.DoesNotContain("<", dto.Notes);
            Assert.Contains("Safe", dto.Notes);

            var selfRef = TestFixtures.CreateDto("Self Chain", rules);
            selfRef.Id = id;
            selfRef.SourceType = "Smart Playlist (Execute)";
            selfRef.Source = new SourceDto { Id = id, Name = "Self Chain", Type = "Smart Playlist (Execute)" };
            Assert.Throws<Exception>(() => validator.Validate(selfRef));
        }

        [Fact]
        public void FolderRepository_Remove_DoesNotDeleteNonFolderBaseItem()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var movie = ctx.CreateMovie(777, "Do Not Delete Me", 2024);

            var deleted = false;
            ctx.LibraryManagerMock
                .Setup(x => x.DeleteItem(It.IsAny<BaseItem>(), It.IsAny<MediaBrowser.Controller.Library.DeleteOptions>()))
                .Callback(() => deleted = true);
            ctx.LibraryManagerMock
                .Setup(x => x.DeleteItems(It.IsAny<long[]>()))
                .Callback(() => deleted = true);

            var repo = new FolderRepository(
                Mock.Of<MediaBrowser.Controller.Library.IUserManager>(),
                ctx.LibraryManagerMock.Object,
                Mock.Of<IFolderItemsUpdater>(),
                Mock.Of<IFolderItemsUpdater>(),
                Mock.Of<ISmartPlaylistStore>());

            var dto = TestFixtures.CreateDto(
                "Forged",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "is", "string", StringValue.Create("X"))),
                userId: user.Id,
                smartType: "Playlist");
            dto.InternalId = movie.InternalId;

            repo.Remove(new Domain.SmartPlaylist(dto));

            Assert.False(deleted);
        }

        [Fact]
        public void ResolutionCriteria_AllFiveNumberOperators_MatchVideoStreamsCorrectly()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var movie4k = new StreamMovie(1, "4K Movie", new List<MediaStream>
            {
                new MediaStream { Type = MediaStreamType.Video, Width = 3840, Height = 2160 },
                new MediaStream { Type = MediaStreamType.Video, Width = null, Height = null }
            });
            var movie720 = new StreamMovie(2, "720p Movie", new List<MediaStream>
            {
                new MediaStream { Type = MediaStreamType.Video, Width = 1280, Height = 720 }
            });

            var hCrit = new ResolutionHeightCriteriaDefinition();
            var wCrit = new ResolutionWidthCriteriaDefinition();
            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto("Res", TestFixtures.CreateRuleTree("All"), userId: user.Id));

            var h4k = hCrit.GetValue(new UserItem(user, movie4k, sp));
            var h720 = hCrit.GetValue(new UserItem(user, movie720, sp));
            var w4k = wCrit.GetValue(new UserItem(user, movie4k, sp));

            var isOp = new IsNumberOperator();
            var isNotOp = new IsNotNumberOperator();
            var gtOp = new IsGreaterThanNumberOperator();
            var ltOp = new IsLessThanNumberOperator();
            var rngOp = new IsInTheRangeNumberOperator();

            Assert.True(isOp.CanCompare(h4k, NumberValue.Create(2160)));
            Assert.True(isOp.Compare(h4k, NumberValue.Create(2160)));
            Assert.False(isOp.Compare(h720, NumberValue.Create(2160)));

            Assert.False(isNotOp.Compare(h4k, NumberValue.Create(2160)));
            Assert.True(isNotOp.Compare(h720, NumberValue.Create(2160)));

            Assert.True(gtOp.Compare(h4k, NumberValue.Create(1080)));
            Assert.False(gtOp.Compare(h720, NumberValue.Create(1080)));

            Assert.True(ltOp.Compare(h720, NumberValue.Create(1080)));
            Assert.False(ltOp.Compare(h4k, NumberValue.Create(1080)));

            Assert.True(rngOp.Compare(w4k, NumberRangeValue.Create(3000, 4000)));
            Assert.False(rngOp.Compare(h720, NumberRangeValue.Create(1080, 2160)));
        }

        [Fact]
        public void AutoDequeueQueue_FlushesAtMaxLimitWithoutDeadlockOrDroppingItems()
        {
            var flushed = new List<int>();
            using var done = new ManualResetEventSlim(false);
            using var queue = new AutoDequeueQueue<int>(
                batch =>
                {
                    lock (flushed)
                    {
                        flushed.AddRange(batch);
                        if (flushed.Count >= 3) done.Set();
                    }
                },
                new AutoDequeueQueueConfig
                {
                    MaxItemsLimit = 3,
                    InactiveDequeueTime = TimeSpan.FromSeconds(30),
                    AbsoluteDequeueTime = TimeSpan.FromSeconds(60)
                });

            queue.Enqueue(1);
            queue.Enqueue(2);
            queue.Enqueue(3);

            Assert.True(done.Wait(TimeSpan.FromSeconds(3)), "AutoDequeueQueue deadlocked or failed to flush at MaxItemsLimit");
            Assert.Equal(new[] { 1, 2, 3 }, flushed.OrderBy(x => x).ToArray());
        }

        [Fact]
        public void SortJob_AvailableToSort_HandlesNullNextUpdateWithoutThrowing()
        {
            var job = new SortJob(new SortJobDto
            {
                Enabled = true,
                UpdateType = "Daily",
                OrderBy = "Name",
                NextUpdate = null
            });

            Assert.True(job.AvailableToSort());
            job.UpdateNextUpdate();
            Assert.NotNull(job.NextUpdate);
            Assert.False(job.AvailableToSort());
        }

        [Fact]
        public async Task ShuffleMonitorMode_NotDueIncrementalUpdateDoesNotAdvanceLastShuffleUpdate()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var m1 = ctx.CreateMovie(1, "Alpha", 2024);

            var futureDue = DateTimeOffset.Now.Date.AddDays(5);
            var dto = TestFixtures.CreateDto(
                "Shuffle Mon",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Media Type", "is", "listMapValue", new ListMapValue("Movie", "Movie"))),
                userId: user.Id,
                smartType: "Playlist",
                updateType: "ShuffleWeekly");
            dto.MonitorMode = true;
            dto.InternalId = 500;
            dto.LastShuffleUpdate = futureDue;

            var sp = new Domain.SmartPlaylist(dto);
            var plFolder = new StubLibraryUserFolder<Playlist>(user, new Playlist { InternalId = 500, Name = "Shuffle Mon" }, sp, new BaseItem[] { m1 });

            var repoMock = new Mock<IFolderRepository>();
            repoMock.Setup(x => x.GetBaseItemsForSmartPlayList(sp, null))
                .ReturnsAsync((plFolder, new BaseItem[] { m1 }));
            var plUpdater = new Mock<IFolderItemsUpdater>();
            plUpdater.Setup(x => x.UpdateAsync(plFolder, It.IsAny<BaseItem[]>()))
                .Returns((500L, "Completed"));
            var storeMock = new Mock<ISmartPlaylistStore>();

            var updater = new SmartPlaylistUpdater(
                repoMock.Object,
                plUpdater.Object,
                Mock.Of<IFolderItemsUpdater>(),
                storeMock.Object,
                ExecutionModes.Scheduled,
                userItemsProvider: null);

            await updater.Update(sp, new BaseItem[] { m1 });

            Assert.Equal(futureDue, sp.LastShuffleUpdate);
        }

        [Fact]
        public void RegexMatchOperator_RejectsInvalidPatternAndNonRegexValueSafely()
        {
            var op = new RegexMatchOperator();
            Assert.False(op.CanCompare(StringValue.Create("abc"), StringValue.Create("abc")));
            Assert.True(op.CanCompare(StringValue.Create("abc"), RegexValue.Create("[invalid", false)));
            Assert.False(op.Compare(StringValue.Create("abc"), RegexValue.Create("[invalid", false)));
            Assert.True(op.Compare(StringValue.Create("Hello World"), RegexValue.Create("^hello", false)));
        }

        [Fact]
        public void JsonValueParsers_UnquoteJsvAndPreventListValueRangeHijacking()
        {
            var strParser = new StringValueParser();
            Assert.True(strParser.TryParse("{kind:string,value:\"Fast, \"\"Furious\"\"\"}", out var strVal));
            Assert.Equal("Fast, \"Furious\"", ((StringValue)strVal).Value);

            var listParser = new ListValueParser();
            var listRangeInput = "{kind:listValueRange,from:{kind:listValue,value:PG},to:{kind:listValue,value:R}}";
            Assert.False(listParser.TryParse(listRangeInput, out _));

            var dateParser = new DateValueParser();
            Assert.True(dateParser.TryParse("{kind:date,value:2026-01-15T00:00:00Z}", out var dVal));
            Assert.Equal(new DateTime(2026, 1, 15), ((DateValue)dVal).Value.Date);
        }

        [Fact]
        public void SorterAndArtistsComparer_HandleOrderNoneAndNullArraysSafely()
        {
            using var ctx = new InMemoryEmbyContext();
            var m1 = ctx.CreateMovie(1, "B", 2024);
            var m2 = ctx.CreateMovie(2, "A", 2024);

            var result = Sorter.Sort(new BaseItem[] { m1, m2 }, null, new OrderNone());
            Assert.Equal(2, result.Length);

            var cmp = new ArtistsComparer(a => null);
            var a1 = new MediaBrowser.Controller.Entities.Audio.Audio { InternalId = 10, Name = "T1" };
            var a2 = new MediaBrowser.Controller.Entities.Audio.Audio { InternalId = 11, Name = "T2" };
            Assert.Equal(0, cmp.Compare(a1, a2));
        }

        [Fact]
        public void RollUpAndFavoriteParent_SurviveCyclicParentsWithoutStackOverflow()
        {
            var s1 = new Series { InternalId = 100, Name = "LoopSeries1" };
            var s2 = new Series { InternalId = 101, Name = "LoopSeries2", Parent = s1 };
            s1.Parent = s2;
            var ep = new Episode { InternalId = 102, Name = "LoopEp", Parent = s1 };

            var rolled = Domain.SmartPlaylist.RollUpTo(new BaseItem[] { ep }, new EpimodeAttribute(typeof(Season)));
            Assert.Empty(rolled);
        }

        [Fact]
        public async Task SmartPlaylistStorePerfLoggerDecorator_HandlesNullPlaylistAndNullPropertiesSafely()
        {
            var mockStore = new Mock<ISmartPlaylistStore>();
            mockStore.Setup(x => x.GetSmartPlaylistAsync(It.IsAny<Guid>())).ReturnsAsync((SmartPlaylistDto)null);

            var decorator = new SmartPlaylist.PerfLoggerDecorators.Services.SmartPlaylistStorePerfLoggerDecorator(mockStore.Object);
            var missing = await decorator.GetSmartPlaylistAsync(Guid.NewGuid());
            Assert.Null(missing);

            var str = StructuredParamsBuilder.BuildStr(new { smartPlaylistName = (string)null, count = 0 });
            Assert.Contains("smartPlaylistName:''", str);
        }

        [Fact]
        public async Task SmartPlaylistStore_ImportAsync_BlocksNonAdminCollectionsAndExportsScopedByUser()
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), $"sp_priv_test_{Guid.NewGuid():N}");
            try
            {
                var appPaths = new Mock<IServerApplicationPaths>();
                appPaths.SetupGet(x => x.DataPath).Returns(tempRoot);
                var fs = new SmartPlaylistFileSystem(appPaths.Object);

                var serializer = new Mock<IJsonSerializer>();
                serializer
                    .Setup(x => x.SerializeToFile(It.IsAny<object>(), It.IsAny<string>()))
                    .Callback<object, string>((obj, path) =>
                    {
                        var dto = (SmartPlaylistDto)obj;
                        File.WriteAllText(path, $"{dto.Id}|{dto.UserId}|{dto.Name}|{dto.SmartType}");
                    });
                serializer
                    .Setup(x => x.DeserializeFromStreamAsync<SmartPlaylistDto>(It.IsAny<Stream>()))
                    .Returns<Stream>(async s =>
                    {
                        using var reader = new StreamReader(s, Encoding.UTF8, false, 1024, leaveOpen: true);
                        var parts = (await reader.ReadToEndAsync()).Split('|');
                        var d = TestFixtures.CreateDto(
                            parts[2],
                            TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "is", "string", StringValue.Create("Alpha"))),
                            smartType: parts[3],
                            userId: Guid.Parse(parts[1]));
                        d.Id = parts[0];
                        return d;
                    });

                var store = new SmartPlaylistStore(serializer.Object, fs);
                var userA = Guid.NewGuid();
                var userB = Guid.NewGuid();
                var colId = Guid.NewGuid().ToString("D");
                var plId = Guid.NewGuid().ToString("D");

                byte[] zipBytes;
                using (var ms = new MemoryStream())
                {
                    using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        var colEntry = archive.CreateEntry($"{colId}.json");
                        using (var sw = new StreamWriter(colEntry.Open()))
                            sw.Write($"{colId}|{userA}|GlobalCol|Collection");

                        var plEntry = archive.CreateEntry($"{plId}.json");
                        using (var sw = new StreamWriter(plEntry.Open()))
                            sw.Write($"{plId}|{userA}|UserPL|Playlist");
                    }
                    zipBytes = ms.ToArray();
                }

                // Non-admin import must reject Collection and allow Playlist.
                var summary = await store.ImportAsync(zipBytes, userB, allowCollections: false);
                Assert.Equal("Added: 1, Updated: 0, Failed: 1", summary);

                // Legacy duplicate Id across users: scoped ExportAsync must only pack User A's file.
                var dupId = Guid.NewGuid().ToString("D");
                File.WriteAllText(fs.GetSmartPlaylistPath(userA, dupId), "USER_A_SECRET");
                File.WriteAllText(fs.GetSmartPlaylistPath(userB, dupId), "USER_B_SECRET");

                var exportedZip = await store.ExportAsync(new[] { (userA, dupId) });
                try
                {
                    using var zfs = File.OpenRead(exportedZip);
                    using var archive = new ZipArchive(zfs, ZipArchiveMode.Read);
                    Assert.Single(archive.Entries);
                    using var sr = new StreamReader(archive.Entries[0].Open());
                    Assert.Equal("USER_A_SECRET", sr.ReadToEnd());
                }
                finally
                {
                    store.Delete(exportedZip);
                }
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
        }

        [Fact]
        public void FolderRepository_RemoveCollection_DoesNotDeleteSeriesOrSeasonFolder()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var series = ctx.CreateSeries(888, "Do Not Delete Series");

            var deleted = false;
            ctx.LibraryManagerMock
                .Setup(x => x.DeleteItem(It.IsAny<BaseItem>(), It.IsAny<MediaBrowser.Controller.Library.DeleteOptions>()))
                .Callback(() => deleted = true);
            ctx.LibraryManagerMock
                .Setup(x => x.DeleteItems(It.IsAny<long[]>()))
                .Callback(() => deleted = true);

            var repo = new FolderRepository(
                Mock.Of<MediaBrowser.Controller.Library.IUserManager>(),
                ctx.LibraryManagerMock.Object,
                Mock.Of<IFolderItemsUpdater>(),
                Mock.Of<IFolderItemsUpdater>(),
                Mock.Of<ISmartPlaylistStore>());

            var dto = TestFixtures.CreateDto(
                "ForgedCol",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "is", "string", StringValue.Create("X"))),
                userId: user.Id,
                smartType: "Collection");
            dto.InternalId = series.InternalId;

            repo.Remove(new Domain.SmartPlaylist(dto));

            Assert.False(deleted);
        }

        [Fact]
        public void FolderRepository_RemoveCollection_UnlinksBoxSetItemsBeforeDeletingBoxSet()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var movie = ctx.CreateMovie(901, "Linked Movie", 2024);
            var boxSet = new BoxSet { InternalId = 900, Id = Guid.NewGuid(), Name = "Valid Smart Col" };
            ctx.LibraryManagerMock.Setup(x => x.GetItemById(boxSet.InternalId)).Returns(boxSet);
            ctx.LibraryManagerMock
                .Setup(x => x.GetItemsResult(It.IsAny<InternalItemsQuery>()))
                .Returns(new MediaBrowser.Model.Querying.QueryResult<BaseItem> { Items = new BaseItem[] { movie }, TotalRecordCount = 1 });

            long[] unlinkedIds = null;
            BaseItem deletedItem = null;
            var collectionManager = new Mock<MediaBrowser.Controller.Collections.ICollectionManager>();
            collectionManager
                .Setup(x => x.RemoveFromCollection(boxSet, It.IsAny<long[]>()))
                .Callback<BoxSet, long[]>((_, ids) => unlinkedIds = ids);

            ctx.LibraryManagerMock
                .Setup(x => x.DeleteItem(It.IsAny<BaseItem>(), It.IsAny<MediaBrowser.Controller.Library.DeleteOptions>()))
                .Callback<BaseItem, MediaBrowser.Controller.Library.DeleteOptions>((item, _) => deletedItem = item);

            var userMgr = new Mock<MediaBrowser.Controller.Library.IUserManager>();
            userMgr.Setup(x => x.GetUserById(user.Id)).Returns(user);

            var collectionUpdater = new CollectionItemUpdater(ctx.LibraryManagerMock.Object, collectionManager.Object);
            var repo = new FolderRepository(
                userMgr.Object,
                ctx.LibraryManagerMock.Object,
                collectionUpdater,
                Mock.Of<IFolderItemsUpdater>(),
                Mock.Of<ISmartPlaylistStore>());

            var dto = TestFixtures.CreateDto(
                "Valid Smart Col",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "is", "string", StringValue.Create("Linked Movie"))),
                userId: user.Id,
                smartType: "Collection");
            dto.InternalId = boxSet.InternalId;

            repo.Remove(new Domain.SmartPlaylist(dto));

            Assert.NotNull(unlinkedIds);
            Assert.Equal(new[] { movie.InternalId }, unlinkedIds);
            Assert.Same(boxSet, deletedItem);
        }

        [Fact]
        public async Task FolderRepository_GetBaseItemsForSmartPlayList_BlocksSelfCycleAndCrossUserLink()
        {
            using var ctx = new InMemoryEmbyContext();
            var userA = TestFixtures.CreateUser();
            userA.Policy = new MediaBrowser.Model.Users.UserPolicy { IsAdministrator = false };
            var userB = TestFixtures.CreateUser();
            userB.Policy = new MediaBrowser.Model.Users.UserPolicy { IsAdministrator = false };

            var userMgr = new Mock<MediaBrowser.Controller.Library.IUserManager>();
            userMgr.Setup(x => x.GetUserById(userA.Id)).Returns(userA);
            userMgr.Setup(x => x.GetUserById(userB.Id)).Returns(userB);

            var victimId = Guid.NewGuid().ToString("D");
            var victimDto = TestFixtures.CreateDto("VictimPL", TestFixtures.CreateRuleTree("All"), userId: userB.Id);
            victimDto.Id = victimId;

            var store = new Mock<ISmartPlaylistStore>();
            store.Setup(x => x.GetSmartPlaylistAsync(Guid.Parse(victimId))).ReturnsAsync(victimDto);

            var repo = new FolderRepository(
                userMgr.Object,
                ctx.LibraryManagerMock.Object,
                Mock.Of<IFolderItemsUpdater>(),
                Mock.Of<IFolderItemsUpdater>(),
                store.Object);

            // Cross-user linked source must throw UnauthorizedAccessException for non-admin.
            var attackerDto = TestFixtures.CreateDto("AttackerPL", TestFixtures.CreateRuleTree("All"), userId: userA.Id);
            attackerDto.SourceType = "Smart Playlist (Execute)";
            attackerDto.Source = new SourceDto { Id = victimId, Name = "VictimPL", Type = "Smart Playlist (Execute)" };
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                repo.GetBaseItemsForSmartPlayList(new Domain.SmartPlaylist(attackerDto), null));

            // Self-referential cycle must throw InvalidOperationException.
            var selfId = Guid.NewGuid().ToString("D");
            var selfDto = TestFixtures.CreateDto("SelfPL", TestFixtures.CreateRuleTree("All"), userId: userA.Id);
            selfDto.Id = selfId;
            selfDto.SourceType = "Smart Playlist (Execute)";
            selfDto.Source = new SourceDto { Id = selfId, Name = "SelfPL", Type = "Smart Playlist (Execute)" };
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                repo.GetBaseItemsForSmartPlayList(new Domain.SmartPlaylist(selfDto), null));
        }

        [Fact]
        public async Task CleanupOldCriteriaDecorator_PreservesDynamicLibraryListValues()
        {
            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Parental Rating", "is", "listValue", ListValue.Create("PG-13")),
                TestFixtures.Rule("Stream: Video Codec", "is", "listValue", ListValue.Create("hevc")));
            var dto = TestFixtures.CreateDto("KeepMyRules", rules);

            var saved = false;
            var mockStore = new Mock<ISmartPlaylistStore>();
            mockStore.Setup(x => x.GetAllSmartPlaylistsAsync()).ReturnsAsync(new[] { dto });
            mockStore.Setup(x => x.Save(It.IsAny<SmartPlaylistDto>())).Callback(() => saved = true);

            var decorator = new CleanupOldCriteriaDecorator(mockStore.Object);
            var loaded = await decorator.GetAllSmartPlaylistsAsync();

            Assert.False(saved);
            var critValues = loaded[0].RulesTree.Where(n => n.Data?.Criteria != null).Select(n => n.Data.Criteria.Value).ToArray();
            Assert.Contains(ListValue.Create("PG-13"), critValues);
            Assert.Contains(ListValue.Create("hevc"), critValues);
        }

        [Fact]
        public void DoesNotContainAndEmptyOperatorAndListMapParser_HandleEdgeCases()
        {
            var dnc = new DoesNotContainStringOperator();
            var arr = ArrayValue<StringValue>.Create(new[] { StringValue.Create("HBO"), StringValue.Create("Netflix") });
            Assert.False(dnc.Compare(arr, StringValue.Create("net")));
            Assert.True(dnc.Compare(arr, StringValue.Create("Disney")));
            Assert.True(dnc.Compare(ArrayValue<StringValue>.Create(Array.Empty<StringValue>()), StringValue.Create("HBO")));

            var emptyOp = new SmartPlaylist.Domain.Operator.Operators.GlobalOperators.EmptyOperator();
            Assert.True(emptyOp.Compare(Value.None, EmptyValue.Default));
            Assert.True(emptyOp.Compare(ArrayValue<StringValue>.Create(Array.Empty<StringValue>()), EmptyValue.Default));
            Assert.False(emptyOp.Compare(StringValue.Create("NonEmpty"), EmptyValue.Default));

            var mapParser = new ListMapValueParser();
            Assert.True(mapParser.TryParse("{map:\"Movie\",value:\"Movie\",kind:listMapValue}", out var mapVal));
            Assert.Equal("Movie", ((ListMapValue)mapVal).Value);
            Assert.False(mapParser.TryParse("prefix{map:Movie,value:Movie,kind:listMapValue}suffix", out _));
        }
    }
}
