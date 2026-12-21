using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SmartPlaylist.Infrastructure
{
    public class MemCache
    {
        private readonly Dictionary<object, object> _items = new Dictionary<object, object>();
        private readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);
        private DateTimeOffset? _lastCacheUpdateTime;

        public async Task<T> GetOrCreateAsync<T>(object key, Func<Task<T>> createFunc)
        {
            if (!await _lock.WaitAsync(Const.DefaultSemaphoreSlimTimeout).ConfigureAwait(false))
            {
                throw new TimeoutException("Timed out waiting for MemCache lock.");
            }

            try
            {
                if (!_items.TryGetValue(key, out object item))
                {
                    item = await createFunc().ConfigureAwait(false);
                    _items[key] = item;
                }

                return (T)item;
            }
            finally
            {
                _lock.Release();
            }
        }

        public async Task<IEnumerable<object>> GetOrCreateManyAsync(
            Func<Task<Dictionary<object, object>>> createAllFunc, TimeSpan absoluteExpiration)
        {
            if (!await _lock.WaitAsync(Const.DefaultSemaphoreSlimTimeout).ConfigureAwait(false))
            {
                throw new TimeoutException("Timed out waiting for MemCache lock.");
            }

            try
            {
                if (IsValidGetAllCache(absoluteExpiration))
                {
                    return _items.Values.ToArray();
                }

                var items = await createAllFunc().ConfigureAwait(false);
                _items.Clear();
                if (items != null)
                {
                    foreach (var kv in items)
                    {
                        _items[kv.Key] = kv.Value;
                    }
                }

                _lastCacheUpdateTime = DateTimeOffset.Now;
                return _items.Values.ToArray();
            }
            finally
            {
                _lock.Release();
            }
        }

        private bool IsValidGetAllCache(TimeSpan absoluteExpiration)
        {
            return _lastCacheUpdateTime.HasValue && _lastCacheUpdateTime + absoluteExpiration >= DateTimeOffset.Now;
        }

        public void Set(object key, object value)
        {
            if (!_lock.Wait(Const.DefaultSemaphoreSlimTimeout))
            {
                throw new TimeoutException("Timed out waiting for MemCache lock.");
            }

            try
            {
                _items[key] = value;
            }
            finally
            {
                _lock.Release();
            }
        }

        public void Remove(object key)
        {
            if (!_lock.Wait(Const.DefaultSemaphoreSlimTimeout))
            {
                throw new TimeoutException("Timed out waiting for MemCache lock.");
            }

            try
            {
                _items.Remove(key);
            }
            finally
            {
                _lock.Release();
            }
        }

        public void Invalidate()
        {
            if (!_lock.Wait(Const.DefaultSemaphoreSlimTimeout))
            {
                throw new TimeoutException("Timed out waiting for MemCache lock.");
            }

            try
            {
                _lastCacheUpdateTime = null;
                _items.Clear();
            }
            finally
            {
                _lock.Release();
            }
        }
    }
}
