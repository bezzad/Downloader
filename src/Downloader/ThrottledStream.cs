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
    private const double IdleCreditMs = 50; // three coarse Windows timer ticks
    private const double MaxCreditMs = 1000; // the computer can sleep during a delay
    private readonly Stream _baseStream;
    private long _bandwidthLimit;
    private readonly TimeProvider _clock;
    private readonly long _start;
    private double _nextDueMs;
    private double _lastMs;
    private double _creditMs = IdleCreditMs;

    /// <summary>
    ///     Initializes a new instance of the <see cref="T:ThrottledStream" /> class.
    /// </summary>
    /// <param name="baseStream">The base stream.</param>
    /// <param name="bandwidthLimit">The maximum bytes per second that can be transferred through the base stream.</param>
    /// <param name="clock">The clock that paces the stream. The system clock by default.</param>
    /// <exception cref="ArgumentNullException">Thrown when baseStream /> is a null reference.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <see cref="BandwidthLimit" /> is a negative value.</exception>
    public ThrottledStream(Stream baseStream, long bandwidthLimit, TimeProvider clock = null)
    {
        if (bandwidthLimit < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bandwidthLimit),
                bandwidthLimit, "The maximum number of bytes per second can't be negative.");
        }

        _baseStream = baseStream ?? throw new ArgumentNullException(nameof(baseStream));
        BandwidthLimit = bandwidthLimit;
        _clock = clock ?? TimeProvider.System;
        _start = _clock.GetTimestamp();
    }

    private double NowMs => _clock.GetElapsedTime(_start).TotalMilliseconds;

    /// <summary>
    ///     Bandwidth Limit (in B/s)
    /// </summary>
    /// <value>The maximum bytes per second.</value>
    public long BandwidthLimit
    {
        // Changed from another thread while a chunk reads (issue #247), so keep it atomic and visible.
        get => Interlocked.Read(ref _bandwidthLimit);
        set => Interlocked.Exchange(ref _bandwidthLimit, value <= 0 ? Infinite : value);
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
        long limit = BandwidthLimit;
        int read = _baseStream.Read(buffer, offset, count);
        Throttle(read, limit).Wait();
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        ReadAsync(buffer, cancellationToken, null, BandwidthLimit);

    internal async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken,
        CancellationTokenSource readTimeout, double limit)
    {
        int read = await _baseStream.ReadAsync(buffer, readTimeout?.Token ?? cancellationToken).ConfigureAwait(false);
        // Only the network read has a deadline. An intentional delay must still honor user cancellation.
        readTimeout?.CancelAfter(Timeout.Infinite);
        cancellationToken.ThrowIfCancellationRequested();
        // Some streams report EOF when Close races a pending read. Never accept that as success.
        if (readTimeout?.IsCancellationRequested == true)
            throw new TaskCanceledException("The read deadline expired.");
        await Throttle(read, limit, cancellationToken).ConfigureAwait(false);
        return read;
    }

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count)
    {
        Throttle(count, BandwidthLimit).Wait();
        _baseStream.Write(buffer, offset, count);
    }

    /// <inheritdoc />
    public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        await Throttle(count, BandwidthLimit, cancellationToken).ConfigureAwait(false);
        await _baseStream.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
    }

    public override void Close()
    {
        _baseStream.Close();
        base.Close();
    }

    private async Task Throttle(int transmissionVolume, double limit, CancellationToken cancellationToken = default)
    {
        if (limit == Infinite || transmissionVolume == 0)
            return;

        // A late wake-up from our own delay is repaid, or a busy computer would stay below the limit.
        // Any other gap (network, pause, storage) is idle time and must not pay for a burst.
        // Clamp before adding this block, so idle time can't pay for an entire large read either.
        double now = NowMs;
        double credit = now - _lastMs > IdleCreditMs ? IdleCreditMs : _creditMs;
        _nextDueMs = Math.Max(now - credit, _nextDueMs) + transmissionVolume * 1000d / limit;
        int delay = (int)(_nextDueMs - now);
        if (delay > 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(delay), _clock, cancellationToken).ConfigureAwait(false);
            now = NowMs;
        }

        _lastMs = now;
        _creditMs = Math.Clamp(now - _nextDueMs, IdleCreditMs, MaxCreditMs);
    }

    /// <inheritdoc />
    public override string ToString()
    {
        return _baseStream.ToString();
    }
}