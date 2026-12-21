using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using SmartPlaylist.Infrastructure;
using Xunit;

namespace SmartPlaylist.Tests
{
    public class CompatAndCacheTests
    {
        private sealed class FakeLibraryManager48
        {
            public QueryResult<string> GetAudioCodecs(InternalItemsQuery query) =>
                new QueryResult<string> { Items = new[] { "dts", null, "", "AAC", "aac" } };

            public QueryResult<string> GetStreamLanguages(InternalItemsQuery query, MediaStreamType streamType) =>
                new QueryResult<string> { Items = streamType == MediaStreamType.Audio ? new[] { "eng", "jpn" } : new[] { "chi" } };
        }

        private sealed class FakeLibraryManager49And410
        {
            public int CancellationTokenCallCount { get; private set; }

            public QueryResult<string> GetAudioCodecs(InternalItemsQuery query, CancellationToken cancellationToken)
            {
                if (cancellationToken == CancellationToken.None) CancellationTokenCallCount++;
                return new QueryResult<string> { Items = new[] { "flac", "ac3" } };
            }

            public QueryResult<string> GetVideoCodecs(InternalItemsQuery query, CancellationToken cancellationToken)
            {
                if (cancellationToken == CancellationToken.None) CancellationTokenCallCount++;
                return new QueryResult<string> { Items = new[] { "hevc", "h264" } };
            }

            public QueryResult<string> GetStreamLanguages(InternalItemsQuery query, MediaStreamType streamType, CancellationToken cancellationToken)
            {
                if (cancellationToken == CancellationToken.None) CancellationTokenCallCount++;
                return new QueryResult<string> { Items = streamType == MediaStreamType.Subtitle ? new[] { "zho", "eng" } : new[] { "eng" } };
            }
        }

        private sealed class ThrowingLibraryManager
        {
            public QueryResult<string> GetAudioCodecs(InternalItemsQuery query, CancellationToken cancellationToken)
            {
                throw new InvalidOperationException("Simulated Emby query failure");
            }
        }

        [Fact]
        public void Getter_QueryLibraryStrings_InvokesEmby48SignaturesAndCleansResults()
        {
            var lm48 = new FakeLibraryManager48();

            var codecs = Getter.QueryLibraryStrings(lm48, "GetAudioCodecs", new InternalItemsQuery());
            var audioLangs = Getter.QueryLibraryStrings(lm48, "GetStreamLanguages", new InternalItemsQuery(), MediaStreamType.Audio);
            var subLangs = Getter.QueryLibraryStrings(lm48, "GetStreamLanguages", new InternalItemsQuery(), MediaStreamType.Subtitle);

            Assert.Equal(new[] { "AAC", "dts" }, codecs);
            Assert.Equal(new[] { "eng", "jpn" }, audioLangs);
            Assert.Equal(new[] { "chi" }, subLangs);
        }

        [Fact]
        public void Getter_QueryLibraryStrings_InvokesEmby49And410SignaturesWithCancellationTokenPerCall()
        {
            var lm49 = new FakeLibraryManager49And410();

            var audioCodecs = Getter.QueryLibraryStrings(lm49, "GetAudioCodecs", new InternalItemsQuery());
            var videoCodecs = Getter.QueryLibraryStrings(lm49, "GetVideoCodecs", new InternalItemsQuery());
            var subLangs = Getter.QueryLibraryStrings(lm49, "GetStreamLanguages", new InternalItemsQuery(), MediaStreamType.Subtitle);

            Assert.Equal(3, lm49.CancellationTokenCallCount);
            Assert.Equal(new[] { "ac3", "flac" }, audioCodecs);
            Assert.Equal(new[] { "h264", "hevc" }, videoCodecs);
            Assert.Equal(new[] { "eng", "zho" }, subLangs);
        }

        [Fact]
        public void Getter_QueryLibraryStrings_MissingThrowingOrNullTarget_ReturnsEmptySafely()
        {
            Assert.Empty(Getter.QueryLibraryStrings(null, "GetAudioCodecs", new InternalItemsQuery()));
            Assert.Empty(Getter.QueryLibraryStrings(new FakeLibraryManager48(), "NonExistentMethod", new InternalItemsQuery()));
            Assert.Empty(Getter.QueryLibraryStrings(new ThrowingLibraryManager(), "GetAudioCodecs", new InternalItemsQuery()));
        }

        [Fact]
        public async Task MemCache_GetOrCreateManyAsync_ReplacesDeletedEntriesOnRefreshAndReturnsSnapshot()
        {
            var cache = new MemCache();

            var first = (await cache.GetOrCreateManyAsync(
                () => Task.FromResult(new Dictionary<object, object> { { "a", 1 }, { "b", 2 } }),
                TimeSpan.FromMinutes(10))).ToArray();
            Assert.Equal(2, first.Length);

            cache.Set("c", 3);
            Assert.Equal(2, first.Length);

            var refreshed = (await cache.GetOrCreateManyAsync(
                () => Task.FromResult(new Dictionary<object, object> { { "a", 10 } }),
                TimeSpan.Zero)).ToArray();
            Assert.Single(refreshed);
            Assert.Equal(10, refreshed[0]);

            var cached = (await cache.GetOrCreateManyAsync(
                () => Task.FromResult(new Dictionary<object, object> { { "x", 99 } }),
                TimeSpan.FromMinutes(10))).ToArray();
            Assert.Single(cached);
            Assert.Equal(10, cached[0]);
        }

        [Fact]
        public async Task MemCache_GetOrCreateManyAsync_HoldsLockAcrossAsyncYield()
        {
            // Regression test: SemaphoreSlim must stay held until createAllFunc() finishes
            // so concurrent Set/GetOrCreateManyAsync calls serialize cleanly instead of racing.
            var cache = new MemCache();
            var enteredLoad = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseLoad = new TaskCompletionSource<Dictionary<object, object>>(TaskCreationOptions.RunContinuationsAsynchronously);

            var loadTask = cache.GetOrCreateManyAsync(async () =>
            {
                enteredLoad.TrySetResult(true);
                return await releaseLoad.Task.ConfigureAwait(false);
            }, TimeSpan.FromMinutes(10));

            await enteredLoad.Task;

            // Start a concurrent Set while loadTask is suspended inside createAllFunc().
            var setStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var setTask = Task.Run(() =>
            {
                setStarted.TrySetResult(true);
                cache.Set("concurrent", 42);
            });
            await setStarted.Task;
            await Task.Delay(50);

            // Set MUST still be blocked waiting on the semaphore held by loadTask.
            Assert.False(setTask.IsCompleted);

            // Complete loadTask; Set then unblocks and applies on top of refreshed state (not overwritten!).
            releaseLoad.TrySetResult(new Dictionary<object, object> { { "loaded", 1 } });
            await loadTask;
            await setTask;

            var finalValues = (await cache.GetOrCreateManyAsync(
                () => Task.FromResult(new Dictionary<object, object>()),
                TimeSpan.FromMinutes(10))).Cast<int>().OrderBy(x => x).ToArray();

            Assert.Equal(new[] { 1, 42 }, finalValues);
        }
    }
}
