using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Downloader;

/// <summary>
///     Class for streaming data with throttling support.
/// </summary>
internal class ThrottledStream : Stream
{
    public const long Infinite = long.MaxValue;
    private readonly Stream _baseStream;
    private long _bandwidthLimit;
    private Bandwidth _bandwidth;

    /// <summary>
    ///     Initializes a new instance of the <see cref="T:ThrottledStream" /> class.
    /// </summary>
    /// <param name="baseStream">The base stream.</param>
    /// <param name="bandwidthLimit">The maximum bytes per second that can be transferred through the base stream.</param>
    /// <exception cref="ArgumentNullException">Thrown when baseStream /> is a null reference.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <see cref="BandwidthLimit" /> is a negative value.</exception>
    public ThrottledStream(Stream baseStream, long bandwidthLimit)
    {
        if (bandwidthLimit < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bandwidthLimit),
                bandwidthLimit, "The maximum number of bytes per second can't be negative.");
        }

        _baseStream = baseStream ?? throw new ArgumentNullException(nameof(baseStream));
        BandwidthLimit = bandwidthLimit;
    }

    /// <summary>
    ///     Bandwidth Limit (in B/s)
    /// </summary>
    /// <value>The maximum bytes per second.</value>
    public long BandwidthLimit
    {
        // Changed from another thread while a chunk reads (issue #247), so keep it atomic and visible.
        get => Interlocked.Read(ref _bandwidthLimit);
        set
        {
            long limit = value <= 0 ? Infinite : value;
            Interlocked.Exchange(ref _bandwidthLimit, limit);
            _bandwidth ??= new Bandwidth();
            _bandwidth.BandwidthLimit = limit;
        }
    }

    /// <inheritdoc />
    public override bool CanRead => _baseStream.CanRead;

    /// <inheritdoc />
    public override bool CanSeek => _baseStream.CanSeek;

    /// <inheritdoc />
    public override bool CanWrite => _baseStream.CanWrite;

    /// <inheritdoc />
    public override long Length => _baseStream.Length;

    /// <inheritdoc />
    public override long Position
    {
        get => _baseStream.Position;
        set => _baseStream.Position = value;
    }

    /// <inheritdoc />
    public override void Flush()
    {
        _baseStream.Flush();
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin)
    {
        return _baseStream.Seek(offset, origin);
    }

    /// <inheritdoc />
    public override void SetLength(long value)
    {
        _baseStream.SetLength(value);
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        int read = _baseStream.Read(buffer, offset, count);
        Throttle(read).Wait();
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        ReadAsync(buffer, cancellationToken, null);

    internal async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken,
        CancellationTokenSource readTimeout)
    {
        int read = await _baseStream.ReadAsync(buffer, readTimeout?.Token ?? cancellationToken).ConfigureAwait(false);
        // Only the network read has a deadline. An intentional delay must still honor user cancellation.
        readTimeout?.CancelAfter(Timeout.Infinite);
        await Throttle(read, cancellationToken).ConfigureAwait(false);
        return read;
    }

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count)
    {
        Throttle(count).Wait();
        _baseStream.Write(buffer, offset, count);
    }

    /// <inheritdoc />
    public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        await Throttle(count, cancellationToken).ConfigureAwait(false);
        await _baseStream.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
    }

    public override void Close()
    {
        _baseStream.Close();
        base.Close();
    }

    private async Task Throttle(int transmissionVolume, CancellationToken cancellationToken = default)
    {
        // Make sure the buffer isn't empty.
        if (BandwidthLimit != Infinite && transmissionVolume > 0)
        {
            // Calculate the time to sleep.
            _bandwidth.CalculateSpeed(transmissionVolume);
            await Sleep(_bandwidth.PopSpeedRetrieveTime(), cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task Sleep(int time, CancellationToken cancellationToken)
    {
        if (time > 0)
        {
            await Task.Delay(time, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public override string ToString()
    {
        return _baseStream.ToString();
    }
}