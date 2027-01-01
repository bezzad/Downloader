using System.Buffers;
using Moq;

namespace Downloader.Test.UnitTests;

public class ReadLoopTest
{
    private const int KiB = 1024;

    [Fact]
    public void DefaultReadSizeRespectsLiveSpeedLimit()
    {
        DownloadConfiguration config = new();
        Assert.Equal(32 * KiB, config.BufferBlockSize);
        config.MaximumBytesPerSecond = 3000;
        Assert.Equal(3000, config.BufferBlockSize);
        config.MaximumBytesPerSecond = 0;
        Assert.Equal(32 * KiB, config.BufferBlockSize);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    public async Task SpeedLimitCountsOnlyReturnedBytes(int readKiB)
    {
        byte[] buffer = new byte[64 * KiB];
        using ShortReads source = new(128 * KiB, readKiB * KiB);
        await using ThrottledStream stream = new(source, 256 * KiB);
        Stopwatch elapsed = Stopwatch.StartNew();
        int received = 0;
        // The transfer should take half a second. Stop early on a broken throttle.
        while (received < source.Length && elapsed.ElapsedMilliseconds < 1500)
            received += await stream.ReadAsync(buffer.AsMemory());

        Assert.Equal(128 * KiB, received);
        Assert.InRange(elapsed.ElapsedMilliseconds, 400, 1500);
    }

    [Fact]
    public void ShortReadsChargeTheWholeRentalToTheQueue()
    {
        const int limit = 256 * KiB;
        using ConcurrentPacketBuffer<Packet> queue = new(limit);
        int retained = 0;
        while (!queue.IsAddingCompleted && queue.Count < 257)
        {
            byte[] data = ArrayPool<byte>.Shared.Rent(64 * KiB);
            retained += data.Length;
            queue.Add(new Packet(0, data, KiB));
        }

        Assert.InRange(retained, limit, limit + 64 * KiB);
    }

    [Fact]
    public void QueueAddsUpDifferentBufferSizes()
    {
        using ConcurrentPacketBuffer<Packet> queue = new(10);
        queue.Add(new Packet(0, new byte[9], 9, false));
        queue.Add(new Packet(9, new byte[2], 2, false));
        Assert.True(queue.IsAddingCompleted);
    }

    [Fact]
    public async Task ReadsShareOneTimeoutToken()
    {
        using ShortReads source = new(3000, 1000);
        await Download(source);
        Assert.Equal(3, source.Tokens.Count);
        Assert.Single(source.Tokens.Distinct());
        Assert.True(source.Tokens[0].CanBeCanceled);
    }

    [Fact]
    public async Task ReadRespectsConfiguredSizeEvenWhenPoolRoundsUp()
    {
        using ShortReads source = new(3000, 1000);
        await Download(source);
        Assert.Equal(3000, source.LargestRequest);
    }

    [Fact]
    public async Task DisabledDebugLoggingSkipsReadLoopMessages()
    {
        Mock<ILogger> logger = new();
        using ShortReads source = new(3000, 1000);
        await Download(source, logger.Object);
        Assert.DoesNotContain(logger.Invocations, call => call.Method.Name == nameof(ILogger.Log));
    }

    [Fact]
    public async Task IntentionalSpeedDelayDoesNotExpireReadTimeout()
    {
        await using ThrottledStream source = new(new MemoryStream(new byte[3000]), 6000);
        await Download(source, timeout: 100);
    }

    private static async Task Download(Stream source, ILogger logger = null, int timeout = 5000)
    {
        DownloadConfiguration config = new() { BufferBlockSize = 3000 };
        await using ConcurrentStream storage = new();
        using ChunkDownloader downloader = new(new Chunk(0, 2999) { Timeout = timeout }, config, storage, null, logger);
        await downloader.ReadStream(source, new PauseTokenSource().Token, CancellationToken.None);
        await storage.FlushAsync();
        Assert.Equal(3000, storage.Length);
    }

    private sealed class ShortReads(int size, int maxRead) : MemoryStream(new byte[size])
    {
        public List<CancellationToken> Tokens { get; } = [];
        public int LargestRequest { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Tokens.Add(cancellationToken);
            LargestRequest = Math.Max(LargestRequest, buffer.Length);
            return base.ReadAsync(buffer[..Math.Min(maxRead, buffer.Length)], cancellationToken);
        }
    }
}
