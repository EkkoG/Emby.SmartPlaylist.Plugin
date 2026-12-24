using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Users;
using Moq;
using SmartPlaylist.Api;
using SmartPlaylist.Contracts;
using SmartPlaylist.Domain;
using SmartPlaylist.Domain.CriteriaDefinition;
using SmartPlaylist.Domain.CriteriaDefinition.CriteriaDefinitions;
using SmartPlaylist.Domain.Operator.Operators.DateOperators;
using SmartPlaylist.Domain.Rule;
using SmartPlaylist.Domain.Values;
using SmartPlaylist.Handlers.CommandHandlers;
using SmartPlaylist.Handlers.Commands;
using SmartPlaylist.Parsers.JsonValueParsers;
using SmartPlaylist.PerfLoggerDecorators.Services;
using SmartPlaylist.Services;
using SmartPlaylist.Services.SmartPlaylist;
using Xunit;

namespace SmartPlaylist.Tests
{
    [Collection("EmbyLibraryManager")]
    public class V270FeatureTests
    {
        // ------------------------------------------------------------------
        // 1. Annual Recurring Date Rules & Current Date
        // ------------------------------------------------------------------

        [Theory]
        [InlineData(12, 1, 12, 31, 2026, 12, 1, true)]
        [InlineData(12, 1, 12, 31, 2026, 12, 24, true)]
        [InlineData(12, 1, 12, 31, 2026, 12, 31, true)]
        [InlineData(12, 1, 12, 31, 2026, 11, 30, false)]
        [InlineData(12, 1, 12, 31, 2026, 1, 1, false)]
        // Year-wrapping winter range: Dec 15 .. Feb 15
        [InlineData(12, 15, 2, 15, 2026, 12, 15, true)]
        [InlineData(12, 15, 2, 15, 2026, 12, 31, true)]
        [InlineData(12, 15, 2, 15, 2027, 1, 10, true)]
        [InlineData(12, 15, 2, 15, 2027, 2, 15, true)]
        [InlineData(12, 15, 2, 15, 2026, 12, 14, false)]
        [InlineData(12, 15, 2, 15, 2027, 2, 16, false)]
        // Leap day preserved
        [InlineData(2, 28, 3, 1, 2024, 2, 29, true)]
        [InlineData(2, 29, 2, 29, 2024, 2, 29, true)]
        [InlineData(2, 29, 2, 29, 2026, 2, 28, false)]
        public void AnnualDateRange_Contains_HandlesNormalWrapAndLeapDay(
            int fm, int fd, int tm, int td, int y, int m, int d, bool expected)
        {
            var range = AnnualDateRangeValue.Create(fm, fd, tm, td);
            var itemDate = new DateValue(new DateTimeOffset(y, m, d, 12, 0, 0, TimeSpan.FromHours(8)));

            var inOp = new IsInAnnualPeriodOperator();
            var notInOp = new IsNotInAnnualPeriodOperator();

            Assert.Equal(expected, inOp.Compare(itemDate, range));
            Assert.Equal(!expected, notInOp.Compare(itemDate, range));
        }

        [Fact]
        public void AnnualDateRangeValueParser_ParsesAnyKeyOrder_AndRejectsInvalid()
        {
            var parser = new AnnualDateRangeValueParser();

            Assert.True(parser.TryParse("{kind:annualDateRange,fromMonth:12,fromDay:1,toMonth:12,toDay:31}", out var v1));
            Assert.Equal(AnnualDateRangeValue.Create(12, 1, 12, 31), v1);

            Assert.True(parser.TryParse("{toDay:15,toMonth:2,kind:annualDateRange,fromDay:20,fromMonth:12}", out var v2));
            Assert.Equal(AnnualDateRangeValue.Create(12, 20, 2, 15), v2);

            Assert.False(parser.TryParse("{kind:dateRange,from:2026-01-01,to:2026-12-31}", out _));
            Assert.False(parser.TryParse("{kind:annualDateRange,fromMonth:12}", out _));
        }

        [Fact]
        public void CurrentDate_WithAnnualPeriod_AutoActivatesInSeasonAndClearsOffSeason()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var xmasMovie = ctx.CreateMovie(101, "Die Hard", 1988, tags: new[] { "Christmas" });

            var tree = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Current Date", "is in annual period", "annualDateRange", AnnualDateRangeValue.Create(12, 1, 12, 31)),
                TestFixtures.Rule("Tag", "contains", "string", StringValue.Create("Christmas")));
            var dto = TestFixtures.CreateDto("December Picks", tree, smartType: "Collection", updateType: "Daily", userId: user.Id);
            var sp = new Domain.SmartPlaylist(dto);
            var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());

            var prevClock = CurrentDateCriteriaDefinition.Clock;
            try
            {
                CurrentDateCriteriaDefinition.Clock = () => new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.FromHours(8));
                var decItems = sp.FilterPlaylistItems(folder, new BaseItem[] { xmasMovie }, includeExistingItems: false);
                Assert.Single(decItems);

                CurrentDateCriteriaDefinition.Clock = () => new DateTimeOffset(2026, 7, 15, 9, 0, 0, TimeSpan.FromHours(8));
                var julItems = sp.FilterPlaylistItems(folder, new BaseItem[] { xmasMovie }, includeExistingItems: false);
                Assert.Empty(julItems);
            }
            finally
            {
                CurrentDateCriteriaDefinition.Clock = prevClock;
            }
        }

        // ------------------------------------------------------------------
        // 2. Modern Media & Audit Criteria
        // ------------------------------------------------------------------

        [Fact]
        public void VideoRange_AudioChannels_SpatialAudio_And_HasSubtitles_ExtractAccurately()
        {
            var dvAtmos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            StreamVideoRangeCriteriaDefinition.ExtractVideoRanges(new MediaStream
            {
                Type = MediaStreamType.Video,
                ExtendedVideoType = ExtendedVideoTypes.DolbyVision,
                DisplayTitle = "4K HEVC Dolby Vision"
            }, dvAtmos);
            Assert.Contains("Dolby Vision", dvAtmos);
            Assert.Contains("HDR", dvAtmos);
            Assert.DoesNotContain("SDR", dvAtmos);

            var sdr = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            StreamVideoRangeCriteriaDefinition.ExtractVideoRanges(new MediaStream
            {
                Type = MediaStreamType.Video,
                ExtendedVideoType = ExtendedVideoTypes.None,
                DisplayTitle = "1080p H264"
            }, sdr);
            Assert.Contains("SDR", sdr);
            Assert.DoesNotContain("HDR", sdr);

            var spatial = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            StreamSpatialAudioCriteriaDefinition.ExtractSpatialAudioFormats(new MediaStream
            {
                Type = MediaStreamType.Audio,
                Codec = "truehd",
                Profile = "Dolby TrueHD + Dolby Atmos",
                DisplayTitle = "English TrueHD 7.1 Atmos"
            }, spatial);
            Assert.Contains("Dolby Atmos", spatial);
            Assert.Contains("TrueHD", spatial);

            var dts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            StreamSpatialAudioCriteriaDefinition.ExtractSpatialAudioFormats(new MediaStream
            {
                Type = MediaStreamType.Audio,
                Codec = "dts",
                Profile = "DTS-HD MA",
                DisplayTitle = "English DTS-HD MA 5.1"
            }, dts);
            Assert.Contains("DTS-HD MA", dts);
            Assert.DoesNotContain("Dolby Atmos", dts);
        }

        [Fact]
        public void Library_HasPrimaryImage_And_HasIntroMarker_EvaluateProperly()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var movie = ctx.CreateMovie(201, "Blade Runner 2049", 2017);
            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto(
                "Audit",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "contains", "string", StringValue.Create("Blade"))),
                userId: user.Id));

            var prevLibResolver = LibraryCriteriaDefinition.LibraryResolver;
            var prevChapProvider = HasIntroMarkerCriteriaDefinition.ChaptersProvider;
            try
            {
                LibraryCriteriaDefinition.LibraryResolver = item => item.InternalId == 201 ? new[] { "4K Movies" } : Array.Empty<string>();
                var libDef = new LibraryCriteriaDefinition();
                var libVal = libDef.GetValue(new UserItem(user, movie, sp)) as ArrayValue<ListValue>;
                Assert.NotNull(libVal);
                Assert.Single(libVal.Values);
                Assert.Equal("4K Movies", libVal.Values[0].Value);

                var imgDef = new HasPrimaryImageCriteriaDefinition();
                Assert.Equal(BoolValue.Create(false), imgDef.GetValue(new UserItem(user, movie, sp)));
                movie.SetImage(new ItemImageInfo { Type = ImageType.Primary, Path = "/tmp/poster.jpg" }, 0);
                Assert.Equal(BoolValue.Create(true), imgDef.GetValue(new UserItem(user, movie, sp)));

                var introDef = new HasIntroMarkerCriteriaDefinition();
                var markerProp = typeof(ChapterInfo).GetProperty("MarkerType", BindingFlags.Public | BindingFlags.Instance);
                var introChapter = new ChapterInfo { Name = "Intro" };
                if (markerProp != null && markerProp.PropertyType.IsEnum)
                {
                    var introVal = Enum.Parse(markerProp.PropertyType, "IntroStart", ignoreCase: true);
                    markerProp.SetValue(introChapter, introVal);
                }

                HasIntroMarkerCriteriaDefinition.ChaptersProvider = _ => new[] { new ChapterInfo { Name = "Chapter 1" } };
                Assert.Equal(BoolValue.Create(false), introDef.GetValue(new UserItem(user, movie, sp)));

                if (markerProp != null)
                {
                    HasIntroMarkerCriteriaDefinition.ChaptersProvider = _ => new[] { introChapter };
                    Assert.Equal(BoolValue.Create(true), introDef.GetValue(new UserItem(user, movie, sp)));
                }
            }
            finally
            {
                LibraryCriteriaDefinition.LibraryResolver = prevLibResolver;
                HasIntroMarkerCriteriaDefinition.ChaptersProvider = prevChapProvider;
            }
        }

        // ------------------------------------------------------------------
        // 3. NextUpPerSeries & Per-Group Cap
        // ------------------------------------------------------------------

        [Fact]
        public void NextUpPerSeries_PicksNextUnwatchedPerShow_SkipsSpecials_AndIsolatesUsers()
        {
            using var ctx = new InMemoryEmbyContext();
            var userA = TestFixtures.CreateUser();
            var userB = TestFixtures.CreateUser();

            var s1 = ctx.CreateSeries(1000, "Show Alpha");
            var s1s0 = ctx.CreateSeason(1001, "Specials", s1, 0);
            var s1s1 = ctx.CreateSeason(1002, "Season 1", s1, 1);
            var ep0 = ctx.CreateEpisode(1010, "Special 1", s1s0, "Show Alpha", 0, 1);
            var ep1 = ctx.CreateEpisode(1011, "S01E01", s1s1, "Show Alpha", 1, 1);
            var ep2 = ctx.CreateEpisode(1012, "S01E02", s1s1, "Show Alpha", 1, 2);
            var ep3 = ctx.CreateEpisode(1013, "S01E03", s1s1, "Show Alpha", 1, 3);

            var s2 = ctx.CreateSeries(2000, "Show Beta");
            var s2s1 = ctx.CreateSeason(2001, "Season 1", s2, 1);
            var b1 = ctx.CreateEpisode(2011, "Beta E01", s2s1, "Show Beta", 1, 1);
            var b2 = ctx.CreateEpisode(2012, "Beta E02", s2s1, "Show Beta", 1, 2);

            var movie = ctx.CreateMovie(3001, "Standalone Movie", 2024);

            // UserA watched Alpha E01+E02 (next is E03), finished all of Beta (0 next up)
            ctx.SetUserData(userA, ep1, played: true);
            ctx.SetUserData(userA, ep2, played: true);
            ctx.SetUserData(userA, b1, played: true);
            ctx.SetUserData(userA, b2, played: true);

            // UserB watched nothing -> Alpha E01 and Beta E01 (skipping S00 special)
            var opts = new SmartPlaylistGroupOptions(new SmartPlaylistGroupOptionsDto
            {
                NextUpPerSeries = true,
                SkipSpecialsInNextUp = true
            });

            var all = new BaseItem[] { ep0, ep3, ep1, ep2, b2, b1, movie };

            var resA = opts.ApplyNextUpPerSeries(all, userA);
            Assert.Equal(new long[] { 3001, 1013 }, resA.Select(x => x.InternalId).ToArray());

            var resB = opts.ApplyNextUpPerSeries(all, userB);
            Assert.Equal(new long[] { 3001, 1011, 2011 }, resB.Select(x => x.InternalId).ToArray());

            // When SkipSpecialsInNextUp = false, UserB gets S00E01 first for Alpha
            var optsWithSpecials = new SmartPlaylistGroupOptions(new SmartPlaylistGroupOptionsDto
            {
                NextUpPerSeries = true,
                SkipSpecialsInNextUp = false
            });
            var resBSpec = optsWithSpecials.ApplyNextUpPerSeries(all, userB);
            Assert.Equal(new long[] { 3001, 1010, 2011 }, resBSpec.Select(x => x.InternalId).ToArray());
        }

        [Fact]
        public void PerGroupCap_RunsAfterSortAndBeforeLimit_PreservingFullLimitCount()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();

            var m1 = ctx.CreateMovie(401, "Nolan 1", 2010); m1.CommunityRating = 9.0f;
            var m2 = ctx.CreateMovie(402, "Nolan 2", 2014); m2.CommunityRating = 8.9f;
            var m3 = ctx.CreateMovie(403, "Nolan 3", 2023); m3.CommunityRating = 8.8f;
            var m4 = ctx.CreateMovie(404, "Villeneuve 1", 2021); m4.CommunityRating = 8.5f;
            var m5 = ctx.CreateMovie(405, "Bong 1", 2019); m5.CommunityRating = 8.4f;
            var m6 = ctx.CreateMovie(406, "No Director 1", 2020); m6.CommunityRating = 7.0f;
            var m7 = ctx.CreateMovie(407, "No Director 2", 2020); m7.CommunityRating = 6.9f;

            var dirMap = new Dictionary<long, string>
            {
                [401] = "Christopher Nolan",
                [402] = "Christopher Nolan",
                [403] = "Christopher Nolan",
                [404] = "Denis Villeneuve",
                [405] = "Bong Joon-ho",
            };

            var prevDir = SmartPlaylistGroupOptions.DirectorResolver;
            try
            {
                SmartPlaylistGroupOptions.DirectorResolver = it => dirMap.TryGetValue(it.InternalId, out var d) ? d : null;

                var tree = TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Media Type", "is", "listMapValue", ListMapValue.Create("Movie", "Movie")));
                var dto = TestFixtures.CreateDto(
                    "Diverse Top 3",
                    tree,
                    smartType: "Playlist",
                    updateType: "Daily",
                    limit: new SmartPlaylistLimitDto { HasLimit = true, MaxItems = 3, OrderBy = "Community rating desc" },
                    userId: user.Id);
                dto.GroupOptions = new SmartPlaylistGroupOptionsDto { GroupBy = "Director", MaxItemsPerGroup = 1 };

                var sp = new Domain.SmartPlaylist(dto);
                var folder = new StubUserFolder(user, sp, Array.Empty<BaseItem>());
                var result = sp.FilterPlaylistItems(folder, new BaseItem[] { m1, m2, m3, m4, m5, m6, m7 }, includeExistingItems: false);

                // Must pick top 1 Nolan (9.0), Villeneuve (8.5), Bong (8.4) => exact count 3!
                Assert.Equal(new long[] { 401, 404, 405 }, result.Select(x => x.InternalId).ToArray());

                // Without limit, two director-less movies must NOT collide with each other
                dto.Limit = new SmartPlaylistLimitDto { HasLimit = false, MaxItems = 0, OrderBy = "None" };
                var spNoLimit = new Domain.SmartPlaylist(dto);
                var allCapped = spNoLimit.FilterPlaylistItems(folder, new BaseItem[] { m1, m2, m6, m7 }, includeExistingItems: false);
                Assert.Equal(3, allCapped.Length);
                Assert.Contains(allCapped, x => x.InternalId == 406);
                Assert.Contains(allCapped, x => x.InternalId == 407);
            }
            finally
            {
                SmartPlaylistGroupOptions.DirectorResolver = prevDir;
            }
        }

        [Fact]
        public void Validator_RejectsInvalidGroupOptions()
        {
            var validator = new SmartPlaylistValidator();
            var tree = TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "contains", "string", StringValue.Create("A")));

            var badMode = TestFixtures.CreateDto("Bad Mode", tree, smartType: "Playlist");
            badMode.GroupOptions = new SmartPlaylistGroupOptionsDto { GroupBy = "InvalidField", MaxItemsPerGroup = 1 };
            Assert.Throws<Exception>(() => validator.Validate(badMode));

            var badMax = TestFixtures.CreateDto("Bad Max", tree, smartType: "Playlist");
            badMax.GroupOptions = new SmartPlaylistGroupOptionsDto { GroupBy = "Series", MaxItemsPerGroup = 0 };
            Assert.Throws<Exception>(() => validator.Validate(badMax));

            var valid = TestFixtures.CreateDto("Valid", tree, smartType: "Playlist");
            valid.GroupOptions = new SmartPlaylistGroupOptionsDto { NextUpPerSeries = true, GroupBy = "Series", MaxItemsPerGroup = 2 };
            validator.Validate(valid);
        }

        // ------------------------------------------------------------------
        // 4. Dry-Run Preview Service (Zero Side Effects & Cycle Guard)
        // ------------------------------------------------------------------

        [Fact]
        public async Task PreviewService_ReturnsBreakdownAndSample_WithoutMutatingStoreOrEmby()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var m1 = ctx.CreateMovie(501, "Inception", 2010); m1.CommunityRating = 8.8f;
            var m2 = ctx.CreateMovie(502, "Interstellar", 2014); m2.CommunityRating = 8.7f;
            var m3 = ctx.CreateMovie(503, "Low Rated", 2015); m3.CommunityRating = 5.0f;

            var storeMock = new Mock<ISmartPlaylistStore>(MockBehavior.Strict);
            var folderRepoMock = new Mock<IFolderRepository>(MockBehavior.Strict);
            var itemsProviderMock = new Mock<IUserItemsProvider>();
            itemsProviderMock
                .Setup(p => p.GetItems(user, It.IsAny<string[]>()))
                .Returns(new BaseItem[] { m1, m2, m3 });

            var svc = new SmartPlaylistPreviewService(
                folderRepoMock.Object,
                itemsProviderMock.Object,
                storeMock.Object,
                new SmartPlaylistValidator());

            var tree = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Media Type", "is", "listMapValue", ListMapValue.Create("Movie", "Movie")),
                TestFixtures.Rule("Rating (Community)", "is greater than", "number", NumberValue.Create(7.5f)));
            var dto = TestFixtures.CreateDto(
                "Preview Test",
                tree,
                smartType: "Playlist",
                updateType: "Daily",
                limit: new SmartPlaylistLimitDto { HasLimit = true, MaxItems = 1, OrderBy = "Community rating desc" },
                userId: user.Id);

            var preview = await svc.PreviewAsync(dto, user, isAdminOrApiKey: false);

            Assert.Equal(3, preview.TotalCandidates);
            Assert.Equal(2, preview.MatchedBeforeGrouping);
            Assert.Equal(1, preview.FinalCount);
            Assert.Single(preview.Items);
            Assert.Equal("Inception", preview.Items[0].Name);
            Assert.Equal(2, preview.RuleBreakdown.Length);
            Assert.Equal(3, preview.RuleBreakdown[0].MatchedCount); // All 3 are movies
            Assert.Equal(2, preview.RuleBreakdown[1].MatchedCount); // 2 have rating > 7.5

            // Strict mocks confirm zero Save / Delete / Remove calls occurred!
            storeMock.VerifyNoOtherCalls();
            folderRepoMock.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task PreviewService_DetectsCyclesAndBlocksCrossUserLinkedSource()
        {
            using var ctx = new InMemoryEmbyContext();
            var userA = TestFixtures.CreateUser();
            var userB = TestFixtures.CreateUser();

            var linkedId = Guid.NewGuid();
            var linkedDto = TestFixtures.CreateDto(
                "UserB Private",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "contains", "string", StringValue.Create("A"))),
                smartType: "Playlist",
                userId: userB.Id);
            linkedDto.Id = linkedId.ToString("D");

            var storeMock = new Mock<ISmartPlaylistStore>();
            storeMock.Setup(s => s.GetSmartPlaylistAsync(linkedId)).ReturnsAsync(linkedDto);

            var folderRepoMock = new Mock<IFolderRepository>();
            var itemsProviderMock = new Mock<IUserItemsProvider>();
            var svc = new SmartPlaylistPreviewService(folderRepoMock.Object, itemsProviderMock.Object, storeMock.Object, new SmartPlaylistValidator());

            var req = TestFixtures.CreateDto(
                "Cross User Attempt",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "contains", "string", StringValue.Create("A"))),
                smartType: "Playlist",
                userId: userA.Id);
            req.SourceType = "Smart Playlist (Execute)";
            req.Source = new SourceDto { Id = linkedId.ToString("D"), Name = "UserB Private", Type = "Smart Playlist (Execute)" };

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.PreviewAsync(req, userA, isAdminOrApiKey: false));

            // Now test cycle A -> B -> A
            var idA = Guid.NewGuid();
            var idB = Guid.NewGuid();
            var dtoA = TestFixtures.CreateDto("A", TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "contains", "string", StringValue.Create("A"))), smartType: "Playlist", userId: userA.Id);
            dtoA.Id = idA.ToString("D");
            dtoA.SourceType = "Smart Playlist (Execute)";
            dtoA.Source = new SourceDto { Id = idB.ToString("D"), Name = "B", Type = "Smart Playlist (Execute)" };

            var dtoB = TestFixtures.CreateDto("B", TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "contains", "string", StringValue.Create("A"))), smartType: "Playlist", userId: userA.Id);
            dtoB.Id = idB.ToString("D");
            dtoB.SourceType = "Smart Playlist (Execute)";
            dtoB.Source = new SourceDto { Id = idA.ToString("D"), Name = "A", Type = "Smart Playlist (Execute)" };

            storeMock.Setup(s => s.GetSmartPlaylistAsync(idB)).ReturnsAsync(dtoB);
            storeMock.Setup(s => s.GetSmartPlaylistAsync(idA)).ReturnsAsync(dtoA);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => svc.PreviewAsync(dtoA, userA, isAdminOrApiKey: true));
            Assert.Contains("Circular", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        // ------------------------------------------------------------------
        // 5. Admin Multi-User Distribute Service
        // ------------------------------------------------------------------

        [Fact]
        public async Task DistributeService_CreatesRebindsAndIdempotentlyUpdatesPerUserCopies()
        {
            using var ctx = new InMemoryEmbyContext();
            var admin = new User { Id = Guid.NewGuid(), Name = "Admin" };
            var alice = new User { Id = Guid.NewGuid(), Name = "Alice" };
            var bob = new User { Id = Guid.NewGuid(), Name = "Bob" };

            var sourceTree = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Media Type", "is", "listMapValue", ListMapValue.Create("Movie", "Movie")),
                new RuleCriteriaValueDto
                {
                    Name = "Played",
                    Operator = new OperatorDto { Name = "is false", Type = "bool" },
                    Value = BoolValue.Create(false),
                    UserId = admin.Id.ToString("D")
                });

            var master = TestFixtures.CreateDto("Unwatched Movies", sourceTree, smartType: "Playlist", updateType: "Daily", userId: admin.Id);
            var stored = new Dictionary<Guid, SmartPlaylistDto> { [Guid.Parse(master.Id)] = master };
            var enqueued = new List<Guid>();

            var storeMock = new Mock<ISmartPlaylistStore>();
            storeMock.Setup(s => s.GetSmartPlaylistAsync(It.IsAny<Guid>()))
                .ReturnsAsync((Guid g) => stored.TryGetValue(g, out var d) ? d : null);
            storeMock.Setup(s => s.LoadPlaylistsAsync(It.IsAny<Guid>()))
                .ReturnsAsync((Guid uid) => stored.Values.Where(x => x.UserId == uid).ToArray());
            storeMock.Setup(s => s.Save(It.IsAny<SmartPlaylistDto>()))
                .Callback((SmartPlaylistDto d) => stored[Guid.Parse(d.Id)] = d);

            var userMgrMock = new Mock<IUserManager>();
            userMgrMock.Setup(m => m.GetUserById(admin.Id)).Returns(admin);
            userMgrMock.Setup(m => m.GetUserById(alice.Id)).Returns(alice);
            userMgrMock.Setup(m => m.GetUserById(bob.Id)).Returns(bob);

            var svc = new SmartPlaylistDistributeService(storeMock.Object, userMgrMock.Object, new SmartPlaylistValidator(), id => enqueued.Add(id));

            // Pass 1: Distribute to admin (skipped), alice (created), bob (created), unknown (skipped)
            var res1 = await svc.DistributeAsync(new DistributePlaylistRequest
            {
                SourcePlaylistId = master.Id,
                TargetUserIds = new[] { admin.Id.ToString("D"), alice.Id.ToString("D"), bob.Id.ToString("D"), Guid.NewGuid().ToString("D") },
                NameTemplate = "{Name} ({User})",
                ExecuteImmediately = true
            });

            Assert.Equal(2, res1.CreatedCount);
            Assert.Equal(0, res1.UpdatedCount);
            Assert.Equal(2, res1.SkippedCount);
            Assert.Equal(2, enqueued.Count);

            var aliceCopy = stored.Values.Single(x => x.UserId == alice.Id);
            Assert.Equal("Unwatched Movies (Alice)", aliceCopy.Name);
            Assert.Equal(master.Id, aliceCopy.TemplateId);
            // User-specific Played criteria must be rebound to Alice, NOT Admin!
            var alicePlayedRule = aliceCopy.RulesTree.Single(n => n.Data?.Criteria?.Name == "Played");
            Assert.Equal(alice.Id.ToString("D"), alicePlayedRule.Data.Criteria.UserId);

            // Simulate Emby assigning InternalId to Alice's playlist
            aliceCopy.InternalId = 7777;
            aliceCopy.SyncCount = 3;

            // Pass 2: Admin updates master name & re-distributes -> idempotent update preserving child Id & InternalId
            master.Name = "Must Watch Movies";
            var res2 = await svc.DistributeAsync(new DistributePlaylistRequest
            {
                SourcePlaylistId = master.Id,
                TargetUserIds = new[] { alice.Id.ToString("D") },
                NameTemplate = "{Name}",
                ExecuteImmediately = false
            });

            Assert.Equal(0, res2.CreatedCount);
            Assert.Equal(1, res2.UpdatedCount);
            var aliceUpdated = stored.Values.Single(x => x.UserId == alice.Id);
            Assert.Equal(aliceCopy.Id, aliceUpdated.Id);
            Assert.Equal(7777, aliceUpdated.InternalId);
            Assert.Equal(3, aliceUpdated.SyncCount);
            Assert.Equal("Must Watch Movies", aliceUpdated.Name);
        }

        [Fact]
        public async Task DistributeService_RejectsCollectionsAndPrivateLinkedSources()
        {
            var adminId = Guid.NewGuid();
            var aliceId = Guid.NewGuid();
            var tree = TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "contains", "string", StringValue.Create("A")));

            var colDto = TestFixtures.CreateDto("Global Col", tree, smartType: "Collection", userId: adminId);
            var linkedDto = TestFixtures.CreateDto("Chained", tree, smartType: "Playlist", userId: adminId);
            linkedDto.SourceType = "Smart Playlist (Execute)";

            var storeMock = new Mock<ISmartPlaylistStore>();
            storeMock.Setup(s => s.GetSmartPlaylistAsync(Guid.Parse(colDto.Id))).ReturnsAsync(colDto);
            storeMock.Setup(s => s.GetSmartPlaylistAsync(Guid.Parse(linkedDto.Id))).ReturnsAsync(linkedDto);

            var svc = new SmartPlaylistDistributeService(storeMock.Object, new Mock<IUserManager>().Object, new SmartPlaylistValidator(), null);

            await Assert.ThrowsAsync<InvalidOperationException>(() => svc.DistributeAsync(new DistributePlaylistRequest
            {
                SourcePlaylistId = colDto.Id,
                TargetUserIds = new[] { aliceId.ToString("D") }
            }));

            await Assert.ThrowsAsync<InvalidOperationException>(() => svc.DistributeAsync(new DistributePlaylistRequest
            {
                SourcePlaylistId = linkedDto.Id,
                TargetUserIds = new[] { aliceId.ToString("D") }
            }));
        }

        // ------------------------------------------------------------------
        // 6. Cold-Audit Regression Suite (P0/P1/P2/P3)
        // ------------------------------------------------------------------

        private sealed class FakeStreamMovie : Movie
        {
            private readonly List<MediaStream> _streams;
            public FakeStreamMovie(long id, string name, List<MediaStream> streams)
            {
                InternalId = id;
                Id = Guid.NewGuid();
                Name = name;
                _streams = streams;
            }
            public override List<MediaStream> GetMediaStreams() => _streams;
        }

        private sealed class FakeRepoSingleArg
        {
            public List<ChapterInfo> GetChapters(BaseItem item) => new List<ChapterInfo> { new ChapterInfo { Name = "SingleArg" } };
        }

        private sealed class FakeRepoWithToken
        {
            public List<ChapterInfo> GetChapters(BaseItem item, CancellationToken token) => new List<ChapterInfo> { new ChapterInfo { Name = "WithToken" } };
        }

        [Fact]
        public void Distribute_CloneAndRebindRulesTree_PreservesIsRoot_AndSortJobNextUpdate()
        {
            var adminId = Guid.NewGuid();
            var aliceId = Guid.NewGuid();
            var sourceTree = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Media Type", "is", "listMapValue", ListMapValue.Create("Movie", "Movie")));
            Assert.Equal(1, sourceTree.Count(n => n.IsRoot));

            var cloned = SmartPlaylistDistributeService.CloneAndRebindRulesTree(sourceTree, aliceId);
            Assert.Equal(1, cloned.Count(n => n.IsRoot));
            Assert.True(cloned[0].IsRoot);

            var master = TestFixtures.CreateDto("Master", sourceTree, smartType: "Playlist", userId: adminId);
            master.SortJob = new SortJobDto { Enabled = true, UpdateType = "Daily", OrderBy = "Name", ThenBys = Array.Empty<string>() };
            var existingChild = TestFixtures.CreateDto("Child", cloned, smartType: "Playlist", userId: aliceId);
            var expectedNext = new DateTime(2026, 12, 31, 4, 0, 0);
            existingChild.SortJob = new SortJobDto { Enabled = true, UpdateType = "Daily", OrderBy = "Name", NextUpdate = expectedNext, SyncCount = 7 };

            var built = SmartPlaylistDistributeService.BuildChildDto(master, existingChild, Guid.Parse(existingChild.Id), aliceId, "Child");
            Assert.Equal(expectedNext, built.SortJob.NextUpdate);
            Assert.Equal(7, built.SortJob.SyncCount);
        }

        [Fact]
        public async Task Distribute_SkipsTargetUserWithPreExistingManualOrSmartPlaylistSameName()
        {
            var admin = new User { Id = Guid.NewGuid(), Name = "Admin" };
            var alice = new User { Id = Guid.NewGuid(), Name = "Alice" };
            var bob = new User { Id = Guid.NewGuid(), Name = "Bob" };

            var tree = TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "contains", "string", StringValue.Create("A")));
            var master = TestFixtures.CreateDto("Weekend Picks", tree, smartType: "Playlist", userId: admin.Id);
            var bobExistingSmart = TestFixtures.CreateDto("Weekend Picks", tree, smartType: "Playlist", userId: bob.Id);

            var stored = new Dictionary<Guid, SmartPlaylistDto>
            {
                [Guid.Parse(master.Id)] = master,
                [Guid.Parse(bobExistingSmart.Id)] = bobExistingSmart
            };

            var storeMock = new Mock<ISmartPlaylistStore>();
            storeMock.Setup(s => s.GetSmartPlaylistAsync(It.IsAny<Guid>()))
                .ReturnsAsync((Guid g) => stored.TryGetValue(g, out var d) ? d : null);
            storeMock.Setup(s => s.LoadPlaylistsAsync(It.IsAny<Guid>()))
                .ReturnsAsync((Guid uid) => stored.Values.Where(x => x.UserId == uid).ToArray());
            storeMock.Setup(s => s.Save(It.IsAny<SmartPlaylistDto>()))
                .Callback((SmartPlaylistDto d) => stored[Guid.Parse(d.Id)] = d);

            var userMgrMock = new Mock<IUserManager>();
            userMgrMock.Setup(m => m.GetUserById(alice.Id)).Returns(alice);
            userMgrMock.Setup(m => m.GetUserById(bob.Id)).Returns(bob);

            var folderRepoMock = new Mock<IFolderRepository>();
            folderRepoMock.Setup(r => r.GetAllPlaylists(alice))
                .Returns(new BaseItem[] { new Playlist { Name = "Weekend Picks", Id = Guid.NewGuid() } });
            folderRepoMock.Setup(r => r.GetAllPlaylists(bob)).Returns(Array.Empty<BaseItem>());

            var svc = new SmartPlaylistDistributeService(storeMock.Object, userMgrMock.Object, new SmartPlaylistValidator(), null, folderRepoMock.Object);
            var res = await svc.DistributeAsync(new DistributePlaylistRequest
            {
                SourcePlaylistId = master.Id,
                TargetUserIds = new[] { alice.Id.ToString("D"), bob.Id.ToString("D") },
                NameTemplate = "{Name}",
                ExecuteImmediately = false
            });

            Assert.Equal(0, res.CreatedCount);
            Assert.Equal(2, res.SkippedCount);
            Assert.All(res.Targets, t =>
            {
                Assert.Equal("skipped", t.Action);
                Assert.Contains("already has a playlist", t.Message, StringComparison.OrdinalIgnoreCase);
            });
            storeMock.Verify(s => s.Save(It.IsAny<SmartPlaylistDto>()), Times.Never);
        }

        [Fact]
        public async Task CleanupOldCriteriaDecorator_PreservesLibraryCriterion()
        {
            var rules = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Library", "is", "listValue", ListValue.Create("4K Movies")));
            var dto = TestFixtures.CreateDto("KeepLibrary", rules);

            var saved = false;
            var mockStore = new Mock<ISmartPlaylistStore>();
            mockStore.Setup(x => x.GetAllSmartPlaylistsAsync()).ReturnsAsync(new[] { dto });
            mockStore.Setup(x => x.Save(It.IsAny<SmartPlaylistDto>())).Callback(() => saved = true);

            var decorator = new CleanupOldCriteriaDecorator(mockStore.Object);
            var loaded = await decorator.GetAllSmartPlaylistsAsync();

            Assert.False(saved);
            var libVal = loaded[0].RulesTree.Single(n => n.Data?.Criteria?.Name == "Library").Data.Criteria.Value;
            Assert.Equal(ListValue.Create("4K Movies"), libVal);
        }

        [Fact]
        public void UpdateAllHandler_RoutesLiveGroupedPlaylistsToFullScan()
        {
            var tree = TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Media Type", "is", "listMapValue", ListMapValue.Create("Episode", "Episode")));

            var plainLiveDto = TestFixtures.CreateDto("PlainLive", tree, smartType: "Playlist", updateType: "Live");
            var nextUpLiveDto = TestFixtures.CreateDto("NextUpLive", tree, smartType: "Playlist", updateType: "Live");
            nextUpLiveDto.GroupOptions = new SmartPlaylistGroupOptionsDto { NextUpPerSeries = true };
            var cappedLiveDto = TestFixtures.CreateDto("CappedLive", tree, smartType: "Playlist", updateType: "Live");
            cappedLiveDto.GroupOptions = new SmartPlaylistGroupOptionsDto { GroupBy = "Series", MaxItemsPerGroup = 1 };

            var plainLive = new Domain.SmartPlaylist(plainLiveDto);
            var nextUpLive = new Domain.SmartPlaylist(nextUpLiveDto);
            var cappedLive = new Domain.SmartPlaylist(cappedLiveDto);

            var cmd = new UpdateAllSmartPlaylistsCommand(new BaseItem[] { new Movie { Name = "Updated" } });
            var incremental = UpdateAllSmartPlaylistsCommandHandler.GetSmartPlaylistToUpdateWithNewItems(
                cmd, new[] { plainLive, nextUpLive, cappedLive });

            Assert.Single(incremental);
            Assert.Equal(plainLive.Id, incremental[0].Id);
        }

        [Fact]
        public void StreamCriteria_SpatialNegation_AttachedPicIgnore_AudioChannels_AndSubtitles()
        {
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var sp = new Domain.SmartPlaylist(TestFixtures.CreateDto(
                "Streams",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "contains", "string", StringValue.Create("M"))),
                userId: user.Id));

            // 1. Plain AAC movie -> StreamSpatialAudio returns empty array (NOT Value.None) so "is not Dolby Atmos" is TRUE
            var aacHdrWithCover = new FakeStreamMovie(9001, "HDR With Cover", new List<MediaStream>
            {
                new MediaStream { Type = MediaStreamType.Video, Codec = "hevc", ExtendedVideoType = ExtendedVideoTypes.DolbyVision },
                new MediaStream { Type = MediaStreamType.Video, Codec = "mjpeg", DisplayTitle = "Embedded Cover" },
                new MediaStream { Type = MediaStreamType.Audio, Codec = "aac", Channels = 6 },
                new MediaStream { Type = MediaStreamType.Subtitle, Codec = "srt", Language = "eng" }
            });
            var noSubStereo = new FakeStreamMovie(9002, "SDR Stereo NoSub", new List<MediaStream>
            {
                new MediaStream { Type = MediaStreamType.Video, Codec = "h264" },
                new MediaStream { Type = MediaStreamType.Audio, Codec = "aac", Channels = 2 }
            });

            // Spatial audio negation
            var spatialDef = new StreamSpatialAudioCriteriaDefinition();
            var spatialVal = spatialDef.GetValue(new UserItem(user, aacHdrWithCover, sp));
            Assert.False(spatialVal.IsNone);
            var arr = Assert.IsType<ArrayValue<ListValue>>(spatialVal);
            Assert.Empty(arr.Values);
            var notAtmosRule = TestFixtures.CreateRuleTree(
                "All",
                TestFixtures.Rule("Stream: Spatial Audio", "is not", "listValue", ListValue.Create("Dolby Atmos")));
            var spNotAtmos = new Domain.SmartPlaylist(TestFixtures.CreateDto("NoAtmos", notAtmosRule, userId: user.Id));
            Assert.Single(spNotAtmos.FilterPlaylistItems(new StubUserFolder(user, spNotAtmos, Array.Empty<BaseItem>()), new BaseItem[] { aacHdrWithCover }, false));

            // Video range must ignore mjpeg cover art and NOT tag HDR MKV as SDR!
            var vrDef = new StreamVideoRangeCriteriaDefinition();
            var vrVal = Assert.IsType<ArrayValue<ListValue>>(vrDef.GetValue(new UserItem(user, aacHdrWithCover, sp)));
            Assert.Contains(vrVal.Values, v => v.Value == "Dolby Vision");
            Assert.Contains(vrVal.Values, v => v.Value == "HDR");
            Assert.DoesNotContain(vrVal.Values, v => v.Value == "SDR");

            // Audio channels direct criterion test
            var chDef = new StreamAudioChannelsCriteriaDefinition();
            var chVal = Assert.IsType<ArrayValue<NumberValue>>(chDef.GetValue(new UserItem(user, aacHdrWithCover, sp)));
            Assert.Contains(chVal.Values, v => Math.Abs(v.Value - 6f) < 0.01f);

            // Has Subtitles direct criterion test
            var subDef = new HasSubtitlesCriteriaDefinition();
            Assert.Equal(BoolValue.Create(true), subDef.GetValue(new UserItem(user, aacHdrWithCover, sp)));
            Assert.Equal(BoolValue.Create(false), subDef.GetValue(new UserItem(user, noSubStereo, sp)));
        }

        [Fact]
        public void JsvParsers_HandleAnyKeyOrder_QuotedKeys_AndRejectUnanchoredStrings()
        {
            var annual = new AnnualDateRangeValueParser();
            Assert.True(annual.TryParse("{\"kind\":\"annualDateRange\",\"fromMonth\":12,\"fromDay\":1,\"toMonth\":12,\"toDay\":31}", out var av));
            Assert.Equal(AnnualDateRangeValue.Create(12, 1, 12, 31), av);
            // Must NOT hijack plain StringValue or trailing text
            Assert.False(annual.TryParse("{kind:annualDateRange,fromMonth:12,fromDay:1,toMonth:12,toDay:31} trailing", out _));
            Assert.False(annual.TryParse("{kind:string,value:\"kind:annualDateRange,fromMonth:12,fromDay:1,toMonth:12,toDay:31\"}", out _));

            // ListMapValueParser accepts starter-template key order with extra numValue or quoted values
            var mapParser = new ListMapValueParser();
            Assert.True(mapParser.TryParse("{kind:listMapValue,value:Movie,map:Movie,numValue:0}", out var mv));
            Assert.Equal(ListMapValue.Create("Movie", "Movie"), mv);
            Assert.True(mapParser.TryParse("{\"value\":\"Episode\",\"kind\":\"listMapValue\",\"map\":\"Episode\"}", out var mv2));
            Assert.Equal(ListMapValue.Create("Episode", "Episode"), mv2);

            // ListValueParser accepts starter-template key order
            var listParser = new ListValueParser();
            Assert.True(listParser.TryParse("{kind:listValue,value:HDR,numValue:0}", out var lv));
            Assert.Equal(ListValue.Create("HDR"), lv);
            Assert.True(listParser.TryParse("{\"value\":\"Dolby Vision\",\"kind\":\"listValue\"}", out var lv2));
            Assert.Equal(ListValue.Create("Dolby Vision"), lv2);
            Assert.False(listParser.TryParse("{kind:listValue,value:HDR,numValue:notanumber}", out _));
        }

        [Fact]
        public void GroupOptions_DefaultIsFreshInstance_ValidatorRejectsUndefinedEnum_AndNextUpHandlesMultiVersion()
        {
            var d1 = SmartPlaylistGroupOptionsDto.Default;
            var d2 = SmartPlaylistGroupOptionsDto.Default;
            Assert.NotSame(d1, d2);
            d1.NextUpPerSeries = true;
            Assert.False(d2.NextUpPerSeries);

            var validator = new SmartPlaylistValidator();
            var tree = TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "contains", "string", StringValue.Create("A")));
            var bogusNum = TestFixtures.CreateDto("Bogus", tree, smartType: "Playlist");
            bogusNum.GroupOptions = new SmartPlaylistGroupOptionsDto { GroupBy = "999", MaxItemsPerGroup = 1 };
            Assert.Throws<Exception>(() => validator.Validate(bogusNum));

            var domainBogus = new SmartPlaylistGroupOptions(new SmartPlaylistGroupOptionsDto { GroupBy = "999", MaxItemsPerGroup = 2 });
            Assert.Equal(GroupByMode.None, domainBogus.GroupBy);
            Assert.False(domainBogus.HasPerGroupCap);

            // Multi-version S01E01 (4K watched, 1080p unwatched) + unnumbered extra -> must advance to S01E02!
            using var ctx = new InMemoryEmbyContext();
            var user = TestFixtures.CreateUser();
            var show = ctx.CreateSeries(7000, "MultiVer Show");
            var s1 = ctx.CreateSeason(7001, "Season 1", show, 1);
            var e1_4k = ctx.CreateEpisode(7011, "Pilot 4K", s1, "MultiVer Show", 1, 1);
            var e1_hd = ctx.CreateEpisode(7012, "Pilot 1080p", s1, "MultiVer Show", 1, 1);
            var e2 = ctx.CreateEpisode(7013, "Episode 2", s1, "MultiVer Show", 1, 2);
            var unnumbered = ctx.CreateEpisode(7014, "Featurette", s1, "MultiVer Show", 1, 99);
            unnumbered.ParentIndexNumber = null;
            unnumbered.IndexNumber = null;
            ctx.SetUserData(user, e1_4k, played: true);
            ctx.SetUserData(user, unnumbered, played: true);

            var opts = new SmartPlaylistGroupOptions(new SmartPlaylistGroupOptionsDto { NextUpPerSeries = true, SkipSpecialsInNextUp = true });
            var picked = opts.ApplyNextUpPerSeries(new BaseItem[] { unnumbered, e2, e1_hd, e1_4k }, user);
            Assert.Single(picked);
            Assert.Equal(7013, picked[0].InternalId);
        }

        [Fact]
        public async Task PreviewService_AdminPreviewsTargetUser_AndNonAdminBlockedFromInvisiblePlaylist()
        {
            using var ctx = new InMemoryEmbyContext();
            var admin = new User { Id = Guid.NewGuid(), Name = "Admin", Policy = new UserPolicy { IsAdministrator = true } };
            var alice = new User { Id = Guid.NewGuid(), Name = "Alice", Policy = new UserPolicy { IsAdministrator = false } };
            var mAlice = ctx.CreateMovie(8001, "Alice Movie", 2024);

            var storeMock = new Mock<ISmartPlaylistStore>();
            var userMgrMock = new Mock<IUserManager>();
            userMgrMock.Setup(m => m.GetUserById(alice.Id)).Returns(alice);
            var folderRepoMock = new Mock<IFolderRepository>(userMgrMock.Object, null, null, null, null);
            folderRepoMock.CallBase = true;
            // Wrap in PlaylistRepositoryPerfLoggerDecorator (exact production DI graph!)
            var decoratedRepo = new PlaylistRepositoryPerfLoggerDecorator(folderRepoMock.Object);

            var itemsMock = new Mock<IUserItemsProvider>();
            itemsMock.Setup(p => p.GetItems(alice, It.IsAny<string[]>())).Returns(new BaseItem[] { mAlice });
            itemsMock.Setup(p => p.GetItems(admin, It.IsAny<string[]>())).Returns(Array.Empty<BaseItem>());

            var svc = new SmartPlaylistPreviewService(decoratedRepo, itemsMock.Object, storeMock.Object, new SmartPlaylistValidator());
            var dto = TestFixtures.CreateDto(
                "Alice's Preview",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Media Type", "is", "listMapValue", ListMapValue.Create("Movie", "Movie"))),
                smartType: "Playlist",
                userId: alice.Id);

            // Admin previewing Alice's playlist must evaluate as Alice (even via API key where currentUser == null)!
            var preview = await svc.PreviewAsync(dto, admin, isAdminOrApiKey: true);
            Assert.Equal(1, preview.FinalCount);
            Assert.Equal("Alice Movie", preview.Items[0].Name);

            var apiKeyPreview = await svc.PreviewAsync(dto, null, isAdminOrApiKey: true);
            Assert.Equal(1, apiKeyPreview.FinalCount);
            Assert.Equal("Alice Movie", apiKeyPreview.Items[0].Name);

            // Non-admin previewing another user's private Playlist source must be rejected
            var secretPlId = Guid.NewGuid();
            folderRepoMock.Setup(r => r.GetAllPlaylists(alice)).Returns(Array.Empty<BaseItem>());
            var privateReq = TestFixtures.CreateDto(
                "Peek",
                TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "contains", "string", StringValue.Create("A"))),
                smartType: "Playlist",
                userId: alice.Id);
            privateReq.SourceType = "Playlist";
            privateReq.Source = new SourceDto { Id = secretPlId.ToString("D"), Name = "Secret", Type = "Playlist" };

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.PreviewAsync(privateReq, alice, isAdminOrApiKey: false));
        }

        [Fact]
        public void Getter_GetLibrariesForUser_FiltersRestrictedUsers_AndHasIntroCompatInvokesBothSignatures()
        {
            var prevProvider = Getter.VirtualFoldersProvider;
            try
            {
                var idMovies = Guid.NewGuid().ToString("N");
                var idAdult = Guid.NewGuid().ToString("N");
                Getter.VirtualFoldersProvider = () => new[]
                {
                    new VirtualFolderInfo { Name = "Movies", Guid = idMovies, ItemId = "10" },
                    new VirtualFolderInfo { Name = "Private", Guid = idAdult, ItemId = "20" }
                };

                var admin = new User { Id = Guid.NewGuid(), Policy = new UserPolicy { IsAdministrator = true, EnableAllFolders = false } };
                var kid = new User
                {
                    Id = Guid.NewGuid(),
                    Policy = new UserPolicy { IsAdministrator = false, EnableAllFolders = false, EnabledFolders = new[] { idMovies } }
                };

                Assert.Equal(new[] { "Movies", "Private" }, Getter.GetLibrariesForUser(admin).Select(x => x.Value).ToArray());
                Assert.Equal(new[] { "Movies" }, Getter.GetLibrariesForUser(kid).Select(x => x.Value).ToArray());

                var scopedDefs = SmartPlaylistService.BuildUserScopedCriteriaDefinitions(kid);
                var libDef = scopedDefs.Single(d => d.Name == "Library");
                Assert.Equal(new[] { "Movies" }, libDef.Values.Cast<ListValue>().Select(x => x.Value).ToArray());
            }
            finally
            {
                Getter.VirtualFoldersProvider = prevProvider;
            }

            var movie = new Movie { Name = "Test" };
            var c1 = HasIntroMarkerCriteriaDefinition.InvokeGetChaptersCompat(new FakeRepoSingleArg(), movie);
            Assert.Single(c1);
            Assert.Equal("SingleArg", c1.First().Name);

            var c2 = HasIntroMarkerCriteriaDefinition.InvokeGetChaptersCompat(new FakeRepoWithToken(), movie);
            Assert.Single(c2);
            Assert.Equal("WithToken", c2.First().Name);
        }

        [Fact]
        public async Task SmartPlaylistStore_ImportAsync_StripsForgedTemplateId()
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), "sp_v270_import_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                var userId = Guid.NewGuid();
                var forgedDto = TestFixtures.CreateDto(
                    "ImportedForged",
                    TestFixtures.CreateRuleTree("All", TestFixtures.Rule("Name", "contains", "string", StringValue.Create("A"))),
                    smartType: "Playlist",
                    userId: userId);
                forgedDto.TemplateId = Guid.NewGuid().ToString("D");

                SmartPlaylistDto savedDto = null;
                var jsonMock = new Mock<IJsonSerializer>();
                jsonMock.Setup(j => j.DeserializeFromStreamAsync<SmartPlaylistDto>(It.IsAny<Stream>()))
                    .ReturnsAsync(forgedDto);
                jsonMock.Setup(j => j.SerializeToFile(It.IsAny<object>(), It.IsAny<string>()))
                    .Callback((object o, string p) =>
                    {
                        savedDto = o as SmartPlaylistDto;
                        File.WriteAllText(p, "{}");
                    });

                var fsMock = new Mock<ISmartPlaylistFileSystem>();
                var userDir = Path.Combine(tempRoot, userId.ToString("D"));
                Directory.CreateDirectory(userDir);
                fsMock.Setup(f => f.GetSmartPlaylistFilePath(It.IsAny<Guid>())).Returns((string)null);
                fsMock.Setup(f => f.GetSmartPlaylistPath(userId, It.IsAny<string>()))
                    .Returns((Guid u, string id) => Path.Combine(userDir, id + ".json"));

                byte[] zipBytes;
                using (var ms = new MemoryStream())
                {
                    using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
                    {
                        var entry = z.CreateEntry(forgedDto.Id + ".json");
                        using var sw = new StreamWriter(entry.Open());
                        sw.Write("{}");
                    }
                    zipBytes = ms.ToArray();
                }

                var store = new SmartPlaylistStore(jsonMock.Object, fsMock.Object);
                var summary = await store.ImportAsync(zipBytes, userId);

                Assert.Contains("Added: 1", summary);
                Assert.NotNull(savedDto);
                Assert.Equal(string.Empty, savedDto.TemplateId);
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        }
    }
}
