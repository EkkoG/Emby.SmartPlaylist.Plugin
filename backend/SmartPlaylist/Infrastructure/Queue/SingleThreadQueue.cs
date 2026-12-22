using System;
using System.Collections.Concurrent;
using System.Threading;

namespace SmartPlaylist.Infrastructure.Queue
{
    public class SingleThreadQueue<T> : IDisposable
    {
        private readonly BlockingCollection<T> _items = new BlockingCollection<T>();
        private readonly Action<T> _onConsumeItem;
        private readonly Thread _workerThread;
        private int _disposed;

        public SingleThreadQueue(Action<T> onConsumeItem)
        {
            _onConsumeItem = onConsumeItem;
            _workerThread = new Thread(OnHandlerStart)
            {
                IsBackground = true
            };
            _workerThread.Start();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _items.CompleteAdding();
            try
            {
                _workerThread.Join(TimeSpan.FromSeconds(5));
            }
            catch
            {
            }
            _items.Dispose();
        }

        public void Enqueue(T item)
        {
            if (Volatile.Read(ref _disposed) != 0 || _items.IsAddingCompleted)
            {
                return;
            }

            try
            {
                _items.Add(item);
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void OnHandlerStart()
        {
            try
            {
                foreach (var item in _items.GetConsumingEnumerable(CancellationToken.None))
                {
                    try
                    {
                        _onConsumeItem(item);
                    }
                    catch (Exception ex)
                    {
                        Logger.Instance?.LogError(ex);
                    }
                }
            }
            catch (ObjectDisposedException)
            {
            }
            catch (OperationCanceledException)
            {
            }
        }
    }
}
