using Microsoft.Extensions.Logging;
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Downloader;

/// <summary>
/// Represents a thread-safe, ordered collection of objects.
/// With thread-safe multi-thread adding and single-thread consuming methodology (N producers - 1 consumer)
/// </summary>
/// <remarks>
/// <typeparam name="T">Specifies the type of elements in the ConcurrentDictionary.</typeparam>
/// </remarks>
[DebuggerTypeProxy(typeof(IReadOnlyCollection<>))]
[DebuggerDisplay("Count = {Count}")]
internal class ConcurrentPacketBuffer<T>(ILogger logger = null) : IReadOnlyCollection<T>, IDisposable
    where T : ISizeableObject, IDisposable
{
    private long _queuedBytes;
    private volatile bool _disposed;
    private volatile bool _closed; // the consumer is gone: no new item is taken
    private readonly SemaphoreSlim _queueConsumeLocker = new(0);
    private readonly PauseTokenSource _addingBlocker = new();
    private readonly PauseTokenSource _flushBlocker = new();
    private readonly ConcurrentQueue<T> _queue = new();

    public long BufferSize
    {
        get;
        set => field = (value <= 0) ? long.MaxValue : value;
    } = long.MaxValue;

    public ConcurrentPacketBuffer(long size, ILogger logger = null) : this(logger)
    {
        BufferSize = size;
    }

    public IEnumerator<T> GetEnumerator()
    {
        // ReSharper disable once NotDisposedResourceIsReturned
        return _queue.GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }

    public int Count => _queue.Count;
    public bool IsAddingCompleted => _addingBlocker.IsPaused;
    public bool IsEmpty => _queue.IsEmpty;

    public T[] ToArray()
    {
        return _queue.ToArray();
    }

    public void Add(T item)
    {
        ObjectDisposedException.ThrowIf(_disposed || _closed, this);
        _flushBlocker.Pause();
        // Charge before publishing. The consumer may return the array as soon as it sees the packet.
        long queued = Interlocked.Add(ref _queuedBytes, item.RetainedBytes);
        _queue.Enqueue(item);
        _queueConsumeLocker.Release();
        StopAddingIfLimitationExceeded(queued);
    }

    public async Task<bool> TryAddAsync(T item)
    {
        try
        {
            await _addingBlocker.WaitWhilePausedAsync().ConfigureAwait(false);
            Add(item);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task WaitTryTakeAsync(CancellationToken cancellation, Func<T, CancellationToken, Task> callbackTask)
    {
        try
        {
            await _queueConsumeLocker.WaitAsync(cancellation).ConfigureAwait(false);
            if (_queue.TryDequeue(out T item) && item != null)
            {
                Interlocked.Add(ref _queuedBytes, -item.RetainedBytes);
                await callbackTask(item, cancellation).ConfigureAwait(false);
            }
        }
        finally
        {
            ResumeAddingIfEmpty(cancellation);
        }
    }

    private void StopAddingIfLimitationExceeded(long queued)
    {
        if (queued >= BufferSize)
        {
            if (logger?.IsEnabled(LogLevel.Debug) == true)
                logger.LogDebug("Pausing writers with {QueuedBytes} bytes queued", queued);
            StopAdding();
            // The consumer may have emptied the queue between the check and the stop. Then it already
            // looked for an empty queue and will not look again, so resume here or adding stays stopped.
            if (IsEmpty || _closed || _disposed)
                ResumeAdding();
        }
    }

    private void ResumeAddingIfEmpty(CancellationToken cancellation)
    {
        if (IsEmpty || cancellation.IsCancellationRequested)
        {
            _flushBlocker.Resume();
            ResumeAdding();
        }
    }

    public async Task WaitToComplete()
    {
        await _flushBlocker.WaitWhilePausedAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Force-releases the flush blocker. Called when the consumer (Watcher) crashes
    /// to prevent WaitToComplete from hanging forever.
    /// </summary>
    internal void ForceFlushRelease()
    {
        _flushBlocker.Resume();
    }

    /// <summary>
    /// Called when the consumer stops for good (the writer failed). New items are refused, and every
    /// producer waiting for room and every flush waiting for an empty queue wakes up at once.
    /// </summary>
    internal void Close()
    {
        _closed = true;
        ForceFlushRelease();
        ResumeAdding();
    }

    private void StopAdding()
    {
        if (logger?.IsEnabled(LogLevel.Debug) == true)
            logger.LogDebug("ConcurrentPacketBuffer: stop writing new items to the list by blocking writer threads");
        _addingBlocker.Pause();
    }

    private void ResumeAdding()
    {
        if (logger?.IsEnabled(LogLevel.Debug) == true)
            logger.LogDebug("ConcurrentPacketBuffer: resume writing new item to the list");
        _addingBlocker.Resume();
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            StopAdding();
            _queueConsumeLocker.Dispose();
            _addingBlocker.Resume();

            // Drain remaining packets and dispose them to return rented buffers to ArrayPool
            while (_queue.TryDequeue(out T item))
            {
                item?.Dispose();
            }
        }
    }
}