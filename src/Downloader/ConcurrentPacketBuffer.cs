using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Downloader;

/// <summary>
/// Represents a thread-safe, ordered collection of objects.
/// With thread-safe multi-thread adding and single-thread consuming methodology (N producers - 1 consumer)
/// </summary>
[DebuggerTypeProxy(typeof(IReadOnlyCollection<>))]
[DebuggerDisplay("Count = {Count}")]
internal partial class ConcurrentPacketBuffer<T>(ILogger logger = null) : IReadOnlyCollection<T>, IDisposable
    where T : ISizeableObject, IDisposable
{
    private readonly ILogger _logger = logger ?? NullLogger.Instance;
    private long _queuedBytes;
    private bool _closed; // the consumer is gone: no new item is taken
    private readonly SemaphoreSlim _queueConsumeLocker = new(0);
    private readonly PauseTokenSource _addingBlocker = new();
    private readonly PauseTokenSource _flushBlocker = new();
    private readonly Queue<T> _queue = new();

    public long BufferSize
    {
        get;
        set => field = (value <= 0) ? long.MaxValue : value;
    } = long.MaxValue;

    public ConcurrentPacketBuffer(long size, ILogger logger = null) : this(logger)
    {
        BufferSize = size;
    }

    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)ToArray()).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public int Count { get { lock (_queue) return _queue.Count; } }
    public bool IsAddingCompleted => _addingBlocker.IsPaused;
    public bool IsEmpty => Count == 0;

    public T[] ToArray()
    {
        lock (_queue)
            return _queue.ToArray();
    }

    public void Add(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        // Publishing, charging and closing form one transition. Nothing after publication may
        // reject the packet, or the producer could return its array while the writer uses it.
        lock (_queue)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            long queued = _queuedBytes + item.RetainedBytes;
            if (queued >= BufferSize && !_addingBlocker.IsPaused)
            {
                LogQueueSize(_logger, queued);
                LogStop(_logger);
                _addingBlocker.Pause();
            }

            if (!_flushBlocker.IsPaused)
                _flushBlocker.Pause();
            _queuedBytes = queued;
            _queue.Enqueue(item);
            _queueConsumeLocker.Release();
        }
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
            T item;
            lock (_queue)
            {
                if (!_queue.TryDequeue(out item))
                    return; // closed and drained
                _queuedBytes -= item.RetainedBytes;
            }
            await callbackTask(item, cancellation).ConfigureAwait(false);
        }
        finally
        {
            lock (_queue)
            {
                if (_queue.Count == 0 || cancellation.IsCancellationRequested)
                {
                    _flushBlocker.Resume();
                    _addingBlocker.Resume();
                    LogResume(_logger);
                }
            }
        }
    }

    public Task WaitToComplete() => _flushBlocker.WaitWhilePausedAsync();

    internal void ForceFlushRelease() => _flushBlocker.Resume();

    // The writer is gone. Drop outstanding packets, cancel their flush markers and release waiters.
    internal void Close()
    {
        lock (_queue)
        {
            if (_closed)
                return;
            _closed = true;
            while (_queue.TryDequeue(out T item))
                item.Dispose();
            _queuedBytes = 0;
            ForceFlushRelease();
            _addingBlocker.Resume();
            _queueConsumeLocker.Release();
        }
    }

    // A synchronous Dispose can race WaitAsync. SemaphoreSlim owns no native handle here
    // (AvailableWaitHandle is never used), so wake the consumer and let it finish safely.
    public void Dispose() => Close();

    [LoggerMessage(0, LogLevel.Debug, "Pausing writers with {QueuedBytes} bytes queued")]
    private static partial void LogQueueSize(ILogger logger, long queuedBytes);

    [LoggerMessage(0, LogLevel.Debug, "ConcurrentPacketBuffer: stop writing new items to the list by blocking writer threads")]
    private static partial void LogStop(ILogger logger);

    [LoggerMessage(0, LogLevel.Debug, "ConcurrentPacketBuffer: resume writing new item to the list")]
    private static partial void LogResume(ILogger logger);
}
