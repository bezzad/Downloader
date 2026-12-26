using Downloader.Exceptions;
using Microsoft.Extensions.Logging;
using System;
using System.IO;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Downloader;

/// <summary>
/// Represents a stream that supports concurrent read and write operations with optional memory buffering.
/// </summary>
public class ConcurrentStream : TaskStateManagement, IDisposable, IAsyncDisposable
{
    private ConcurrentPacketBuffer<Packet> _inputBuffer;
    private volatile bool _disposed;
    private Stream _stream; // Lazy base stream
    private FileStream _readStream;
    private long _position;
    private CancellationTokenSource _watcherCancelSource;
    private Task _watcherTask;

    /// <summary>
    /// Gets the stream for reading and writing.
    /// </summary>
    protected Stream Stream => _stream ?? GetStream();

    /// <summary>
    /// keep state of the stream is disposed or not.
    /// </summary>
    [JsonIgnore] public bool IsDisposed => _disposed;

    /// <summary>
    /// Called on the writer thread after a data packet is written, with its length and live-streaming copy.
    /// </summary>
    internal Action<int, Memory<byte>> DataWritten { get; set; }

    /// <summary>
    /// Gets or sets the path of the file associated with the stream.
    /// </summary>
    public string Path { get; set; }

    /// <summary>
    /// Gets the data of the stream as a byte array if the stream is a MemoryStream.
    /// </summary>
    public byte[] Data
    {
        get
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(Stream));

            if (Stream is MemoryStream mem)
                return mem.ToArray();

            return null;
        }
        set
        {
            if (value is null)
                return;
            // Note: Don't pass straight value to MemoryStream,
            // because causes stream to be an immutable array
            _stream = new MemoryStream();
            _stream.Write(value, 0, value.Length);
        }
    }

    /// <summary>
    /// Is the <see cref="MemoryStream"/> type of the base stream or not.
    /// </summary>
    [JsonIgnore] public bool IsMemoryStream => string.IsNullOrWhiteSpace(Path);

    /// <summary>
    /// Gets a value indicating whether the stream supports reading.
    /// </summary>
    [JsonIgnore] public bool CanRead => IsMemoryStream ? Stream?.CanRead == true : Stream?.CanWrite == true; // a file is read with its own handle

    /// <summary>
    /// Gets a value indicating whether the stream supports seeking.
    /// </summary>
    [JsonIgnore] public bool CanSeek => Stream?.CanSeek == true;

    /// <summary>
    /// Gets a value indicating whether the stream supports writing.
    /// </summary>
    [JsonIgnore] public bool CanWrite => Stream?.CanWrite == true;

    /// <summary>
    /// Gets the length of the stream in bytes.
    /// </summary>
    [JsonIgnore] public long Length => _stream?.Length ?? 0;

    /// <summary>
    /// Gets or sets the current position within the stream.
    /// </summary>
    [JsonIgnore]
    public long Position
    {
        get => _stream?.Position ?? _position;
        set
        {
            if (_stream is null)
                _position = value; // keep value to deserialized and set after init stream
            else
                _stream.Position = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum amount of memory, in bytes, that the stream is allowed to allocate for buffering.
    /// </summary>
    public long MaxMemoryBufferBytes
    {
        get => _inputBuffer.BufferSize;
        set => _inputBuffer.BufferSize = value;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ConcurrentStream"/> class with default settings.
    /// </summary>
    public ConcurrentStream() : this(0) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="ConcurrentStream"/> class with the specified maximum memory buffer size and logger.
    /// </summary>
    /// <param name="maxMemoryBufferBytes">The maximum amount of memory, in bytes, that the stream is allowed to allocate for buffering.</param>
    /// <param name="logger">The logger to use for logging.</param>
    public ConcurrentStream(long maxMemoryBufferBytes, ILogger logger = null) : base(logger)
    {
        Initial(maxMemoryBufferBytes, logger);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ConcurrentStream"/> class with the specified stream and maximum memory buffer size.
    /// </summary>
    /// <param name="stream">The stream to use.</param>
    /// <param name="maxMemoryBufferBytes">The maximum amount of memory, in bytes, that the stream is allowed to allocate for buffering.</param>
    /// <param name="logger">The logger to use for logging.</param>
    public ConcurrentStream(Stream stream, long maxMemoryBufferBytes, ILogger logger = null) : base(logger)
    {
        _stream = stream;
        Initial(maxMemoryBufferBytes, logger);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ConcurrentStream"/> class with the specified file path, initial size, and maximum memory buffer size.
    /// </summary>
    /// <param name="filename">The path of the file to use.</param>
    /// <param name="initSize">The initial size of the file.</param>
    /// <param name="maxMemoryBufferBytes">The maximum amount of memory, in bytes, that the stream is allowed to allocate for buffering.</param>
    /// <param name="logger">The logger to use for logging.</param>
    public ConcurrentStream(string filename, long initSize, long maxMemoryBufferBytes, ILogger logger = null) : base(logger)
    {
        Path = filename;

        if (initSize >= 0 && Stream.Length == 0)
            SetLength(initSize);

        Initial(maxMemoryBufferBytes, logger);
    }

    private void Initial(long maxMemoryBufferBytes, ILogger logger = null)
    {
        _inputBuffer = new ConcurrentPacketBuffer<Packet>(maxMemoryBufferBytes, logger);
        _watcherCancelSource = new CancellationTokenSource();

        Task<Task> task = Task.Factory.StartNew(
            function: Watcher,
            cancellationToken: CancellationToken.None, // don't cancel task creation itself
            creationOptions: TaskCreationOptions.LongRunning,
            scheduler: TaskScheduler.Default);

        _watcherTask = task.Unwrap();
    }

    /// <summary>
    /// Gets the stream for reading and writing.
    /// </summary>
    /// <returns></returns>
    protected Stream GetStream()
    {
        if (_disposed || _stream is not null)
            return _stream;

        lock (this)
        {
            // check again after enter to lock scope to insure another thread didn't create the stream
            if (_stream is not null)
                return _stream;

            // Write-only on purpose: with read access, the Linux NFS client reads each page from the
            // server before a partial write, which makes downloads to a network share many times slower.
            _stream = IsMemoryStream
                ? new MemoryStream()
                : new FileStream(Path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);

            if (_position > 0)
                Seek(_position, SeekOrigin.Begin);
        }

        return _stream;
    }

    /// <summary>
    /// Opens the stream for reading.
    /// </summary>
    /// <returns>The stream for reading.</returns>
    public Stream OpenRead()
    {
        if (IsMemoryStream)
        {
            Seek(0, SeekOrigin.Begin);
            return Stream;
        }

        Stream.Flush();
        if (_readStream?.CanRead != true) // the caller may have disposed the last one
            _readStream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        _readStream.Seek(0, SeekOrigin.Begin);
        return _readStream;
    }

    /// <summary>
    /// Reads a sequence of bytes from the stream and advances the position within the stream by the number of bytes read.
    /// </summary>
    /// <param name="buffer">An array of bytes to store the read data.</param>
    /// <param name="offset">The zero-based byte offset in buffer at which to begin storing the data read from the stream.</param>
    /// <param name="count">The maximum number of bytes to be read from the stream.</param>
    /// <returns>The total number of bytes read into the buffer.</returns>
    public int Read(byte[] buffer, int offset, int count)
    {
        return OpenRead().Read(buffer, offset, count);
    }

    /// <summary>Asynchronously reads a sequence of bytes from the current stream, advances the position within the stream by the number of bytes read, and monitors cancellation requests.</summary>
    /// <param name="buffer">The region of memory to write the data into.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests. The default value is <see cref="P:System.Threading.CancellationToken.None" />.</param>
    /// <exception cref="T:System.OperationCanceledException">The cancellation token was canceled. This exception is stored into the returned task.</exception>
    /// <returns>A task that represents the asynchronous read operation. The value of its <see cref="P:System.Threading.Tasks.ValueTask`1.Result" /> property contains the total number of bytes read into the buffer. The result value can be less than the length of the buffer if that many bytes are not currently available, or it can be 0 (zero) if the length of the buffer is 0 or if the end of the stream has been reached.</returns>
    public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        return OpenRead().ReadAsync(buffer, cancellationToken);
    }

    /// <summary>
    /// Writes downloaded file bytes at the specified position. They count as download progress once
    /// they are on the storage (see <see cref="DataWritten"/>).
    /// </summary>
    /// <param name="position">The position within the stream to write the data.</param>
    /// <param name="bytes">The data to write to the stream.</param>
    /// <param name="length">The number of bytes to write.</param>
    /// <param name="isRented">Indicates whether the buffer is rented from the ArrayPool. A rented buffer
    /// is returned to the pool by this method, also when it throws.</param>
    /// <param name="liveData">A copy of the bytes for live streaming, or empty.</param>
    /// <returns>A task that represents the asynchronous write operation.</returns>
    internal async Task WriteAsync(long position, byte[] bytes, int length, bool isRented = true,
        Memory<byte> liveData = default)
    {
        // The packet owns a rented buffer from here, also when this method throws: the caller must not
        // return it again, or two later reads share one array.
        Packet packet = new(position, bytes, length, isRented) { IsData = true, LiveData = liveData };
        try
        {
            ThrowIfCannotWrite(bytes, length);
        }
        catch
        {
            packet.Dispose();
            throw;
        }

        if (!await _inputBuffer.TryAddAsync(packet).ConfigureAwait(false))
        {
            packet.Dispose(); // return the rented buffer
            ThrowIfFaulted(); // the writer died while this packet waited for room
            throw new ObjectDisposedException(nameof(ConcurrentStream), "The stream is closed; the bytes were not written.");
        }
    }

    private void ThrowIfCannotWrite(byte[] bytes, int length)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, bytes.Length);
        ThrowIfFaulted();
    }

    /// <summary>
    /// Throws a <see cref="StorageException"/> when the writer has failed. A new exception each time,
    /// because many chunks can throw it at the same moment.
    /// </summary>
    private void ThrowIfFaulted()
    {
        if (IsFaulted && Exception?.InnerException is StorageException error)
            throw new StorageException(error.Message, error.InnerException);
    }

    /// <summary>
    /// Writes a sequence of bytes to the stream synchronously at the specified position, such as the
    /// resume metadata. These bytes do not count as download progress.
    /// </summary>
    /// <param name="position">The position within the stream to write the data.</param>
    /// <param name="bytes">The data to write to the stream.</param>
    /// <param name="length">The number of bytes to write.</param>
    /// <param name="isRented">Indicates whether the buffer is rented from the ArrayPool.</param>
    internal void Write(long position, byte[] bytes, int length, bool isRented)
    {
        ThrowIfCannotWrite(bytes, length);

        Packet packet = new(position, bytes, length, isRented);
        try
        {
            _inputBuffer.Add(packet);
        }
        catch
        {
            packet.Dispose(); // return the rented buffer
            throw;
        }
    }

    /// <summary>
    /// Watches for incoming packets and writes them to the stream.
    /// </summary>
    /// <returns>A task that represents the asynchronous watch operation.</returns>
    private async Task Watcher()
    {
        try
        {
            StartState();
            while (!_watcherCancelSource.IsCancellationRequested)
            {
                await _inputBuffer.WaitTryTakeAsync(_watcherCancelSource.Token, WritePacketOnFile).ConfigureAwait(false);
            }
            // Loop exited cleanly due to cancellation — still need to unblock
            CancelState();
        }
        catch (Exception ex) when (ex is TaskCanceledException or OperationCanceledException)
        {
            CancelState();
            Logger?.LogError(ex, "ConcurrentStream: Call CancelState()");
        }
        catch (Exception ex)
        {
            // A storage error (disk full, drive removed) is not a network error: it must not be retried.
            SetException(new StorageException($"Writing to the storage failed: {ex.Message}", ex));
            // Wake every waiting writer and flush, so nobody waits for ever for a dead writer.
            _inputBuffer.Close();
            _watcherCancelSource.Cancel(false);
        }
        finally
        {
            await Task.Yield();
        }
    }

    /// <summary>
    /// Sets the position within the current stream.
    /// </summary>
    /// <param name="offset">A byte offset relative to the origin parameter.</param>
    /// <param name="origin">A value of type SeekOrigin indicating the reference point used to obtain the new position.</param>
    /// <returns>The new position within the current stream.</returns>
    public long Seek(long offset, SeekOrigin origin)
    {
        if (offset != Position && CanSeek)
        {
            Stream.Seek(offset, origin);
        }

        return Position;
    }

    /// <summary>
    /// Sets the length of the current stream.
    /// </summary>
    /// <param name="value">The desired length of the current stream in bytes.</param>
    public void SetLength(long value)
    {
        Stream.SetLength(value);
    }

    /// <summary>
    /// Writes a packet to the stream.
    /// </summary>
    /// <param name="packet">The packet to write.</param>
    /// <returns>A task that represents the asynchronous write operation.</returns>
    private async Task WritePacketOnFile(Packet packet, CancellationToken token)
    {
        try
        {
            if (token.IsCancellationRequested)
                return;

            if (packet.Flushed is not null)
            {
                await FlushBaseStreamAsync(token).ConfigureAwait(false);
                packet.Flushed.TrySetResult();
                return;
            }

            // seek with SeekOrigin.Begin is so faster than SeekOrigin.Current
            Seek(packet.Position, SeekOrigin.Begin);
            await Stream.WriteAsync(packet.Data, token).ConfigureAwait(false);
            if (packet.IsData)
                DataWritten?.Invoke(packet.Length, packet.LiveData);
        }
        finally
        {
            packet.Dispose(); // return rented buffer to ArrayPool (cancels a flush marker that was not done)
        }
        // No catch — OperationCanceledException propagates up to Watcher's catch block
    }

    /// <summary>
    /// Runs on the writer task, so it never runs at the same time as a write.
    /// A file is flushed to the disk, not only to the OS cache.
    /// </summary>
    private async Task FlushBaseStreamAsync(CancellationToken token)
    {
        if (Stream is FileStream file)
            file.Flush(flushToDisk: true);
        else
            await Stream.FlushAsync(token).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes every block given before this call to the base stream and flushes it (a file to the disk).
    /// Blocks given after this call are not waited for, so it ends soon also while a download writes.
    /// </summary>
    /// <remarks>
    /// To save resume data that matches the file: take the chunk positions first, then await this
    /// method, then save the positions.
    /// </remarks>
    /// <returns>A task that represents the asynchronous flush operation.</returns>
    /// <exception cref="ObjectDisposedException">The stream was closed before the flush ended.</exception>
    public async Task FlushAsync()
    {
        ThrowIfFaulted();

        // The queue is FIFO with one writer: all blocks queued before the marker are written before it.
        Packet marker = Packet.FlushMarker();
        try
        {
            _inputBuffer.Add(marker);
        }
        catch (ObjectDisposedException)
        {
            marker.Dispose();
            ThrowIfFaulted(); // the writer died just now: report its error, not "closed"
            throw;
        }

        Task flushed = marker.Flushed.Task;
        await Task.WhenAny(flushed, _watcherTask).ConfigureAwait(false);
        if (flushed.IsCompletedSuccessfully)
            return;

        // The writer failed or was stopped: the marker is dropped. Wait for the writer to record why.
        await _watcherTask.ConfigureAwait(false);
        ThrowIfFaulted();

        throw new ObjectDisposedException(nameof(ConcurrentStream), "The stream was closed before the flush ended.");
    }

    /// <summary>
    /// Releases the unmanaged resources used by the ConcurrentStream and optionally releases the managed resources.
    /// </summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _watcherCancelSource.Cancel(); // request the cancellation
            _stream?.Dispose();
            _readStream?.Dispose();
            _inputBuffer.Dispose();
        }
    }

    /// <summary>
    /// Asynchronously releases the unmanaged resources used by the ConcurrentStream.
    /// </summary>
    /// <returns>A task that represents the asynchronous dispose operation.</returns>
    public async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            await _watcherCancelSource.CancelAsync().ConfigureAwait(false); // request the cancellation
            if (_watcherTask is not null)
            {
                try
                { await _watcherTask.ConfigureAwait(false); }
                catch { /* Watcher may throw on cancellation */ }
            }
            if (_stream is not null)
                await _stream.DisposeAsync().ConfigureAwait(false);
            if (_readStream is not null)
                await _readStream.DisposeAsync().ConfigureAwait(false);
            _inputBuffer.Dispose();
        }
    }
}