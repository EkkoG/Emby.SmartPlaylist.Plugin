using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SmartPlaylist.Extensions;

namespace SmartPlaylist.Infrastructure.Queue
{
    public class AutoDequeueQueue<T> : IDisposable
    {
        private readonly AutoDequeueQueueConfig _config;
        private readonly ConcurrentQueue<T> _items = new ConcurrentQueue<T>();
        private readonly object _syncRoot = new object();
        private readonly Action<IEnumerable<T>> _onDequeue;
        private readonly TimeSpan _period = Timeout.InfiniteTimeSpan;
        private Timer _absoluteTimer;
        private Timer _timer;
        private bool _disposed;

        public ConcurrentQueue<T> Items => _items;

        public AutoDequeueQueue(Action<IEnumerable<T>> onDequeue, AutoDequeueQueueConfig config)
        {
            _onDequeue = onDequeue;
            _config = config;
        }

        public void Dispose()
        {
            lock (_syncRoot)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                StopTimerLocked();
            }
        }

        public void Enqueue(T item)
        {
            T[] flushBatch = null;
            lock (_syncRoot)
            {
                if (_disposed)
                {
                    return;
                }

                _items.Enqueue(item);
                if (_items.Count >= _config.MaxItemsLimit)
                {
                    flushBatch = DrainLocked();
                }
                else
                {
                    StartOrUpdateTimerLocked();
                }
            }

            DispatchBatch(flushBatch);
        }

        private void StartOrUpdateTimerLocked()
        {
            if (_timer == null)
            {
                _timer = CreateTimer(_config.InactiveDequeueTime);
                _absoluteTimer = CreateTimer(_config.AbsoluteDequeueTime);
            }
            else
            {
                _timer.Change(_config.InactiveDequeueTime, _period);
            }
        }

        private Timer CreateTimer(TimeSpan dueTime)
        {
            return new Timer(OnTimerCallback, null, dueTime, _period);
        }

        private void OnTimerCallback(object state)
        {
            T[] batch;
            lock (_syncRoot)
            {
                if (_disposed)
                {
                    return;
                }
                batch = DrainLocked();
            }

            DispatchBatch(batch);
        }

        private T[] DrainLocked()
        {
            StopTimerLocked();
            return _items.DequeueAll().ToArray();
        }

        private void DispatchBatch(T[] batch)
        {
            if (batch == null || batch.Length == 0)
            {
                return;
            }

            Task.Run(() =>
            {
                try
                {
                    _onDequeue(batch);
                }
                catch (Exception ex)
                {
                    Logger.Instance?.LogError(ex);
                }
            });
        }

        private void StopTimerLocked()
        {
            _absoluteTimer?.Dispose();
            _timer?.Dispose();
            _timer = null;
            _absoluteTimer = null;
        }
    }
}
