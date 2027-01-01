using Moq;

namespace Downloader.Test.UnitTests;

public class ReadLoopPacingTest(ITestOutputHelper output)
{
    private const int KiB = 1024;
    private const int MiB = KiB * KiB;

    [Theory]
    [InlineData(10, 32)]
    [InlineData(20, 32)]
    [InlineData(10, 1)]
    public async Task SustainsLimitAcrossTimerTicks(int limitMiB, int blockKiB)
    {
        int limit = limitMiB * MiB;
        byte[] buffer = new byte[blockKiB * KiB];
        using MemoryStream source = new(new byte[limit * 2]);
        await using ThrottledStream stream = new(source, limit);
        Stopwatch elapsed = Stopwatch.StartNew();
        double stepStart = 0, now = 0, notRepaid = 0, longest = 0;
        // Bound runtime even on a coarse Windows timer with a broken limiter.
        while (now < 2000)
        {
            // The limiter repays a late wake-up, but at most one second of it.
            notRepaid += Math.Max(0, now - stepStart - 1000);
            stepStart = now;
            if (await stream.ReadAsync(buffer.AsMemory()) == 0) break;
            now = elapsed.Elapsed.TotalMilliseconds;
            longest = Math.Max(longest, now - stepStart);
        }

        // A build server can stop for a second. When that is the last step, no time is left to repay it.
        double fraction = source.Position / ((stepStart - notRepaid) / 1000 * limit);
        output.WriteLine($"Cap {limitMiB} MiB/s, block {blockKiB} KiB, achieved {fraction:P2}, longest step {longest:F0} ms");
        Assert.InRange(fraction, 0.90, 1.05);
    }

    [Fact]
    public async Task IdleTimeDoesNotPayForTheFirstLargeBlockAfterResume()
    {
        byte[] buffer = new byte[32 * KiB];
        await using ThrottledStream stream = new(new MemoryStream(new byte[5 * buffer.Length]), 64 * KiB);
        Assert.Equal(buffer.Length, await stream.ReadAsync(buffer.AsMemory()));
        await Task.Delay(650);
        Stopwatch elapsed = Stopwatch.StartNew();
        for (int i = 0; i < 4; i++)
            Assert.Equal(buffer.Length, await stream.ReadAsync(buffer.AsMemory()));

        Assert.True(elapsed.ElapsedMilliseconds >= 1900, $"Four blocks took {elapsed.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task LowerLimitAppliesToNextReadWithoutFreezingTheCurrentBlock()
    {
        DownloadConfiguration config = new();
        Mock<Stream> source = new();
        source.SetupGet(s => s.CanRead).Returns(true);
        List<int> requests = [];
        source.Setup(s => s.ReadAsync(It.IsAny<Memory<byte>>(), It.IsAny<CancellationToken>()))
            .Returns((Memory<byte> buffer, CancellationToken _) => {
                requests.Add(buffer.Length);
                config.MaximumBytesPerSecond = KiB;
                return ValueTask.FromResult(buffer.Length);
            });
        await using ConcurrentStream storage = new();
        using ChunkDownloader downloader = new(new Chunk(0, 33 * KiB - 1), config, storage, null);
        using CancellationTokenSource stop = new();
        Stopwatch elapsed = Stopwatch.StartNew();
        Task read = downloader.ReadStream(source.Object, new PauseTokenSource().Token, stop.Token);
        try
        {
            await Task.WhenAny(read, Task.Delay(2500));
            Assert.True(read.IsCompleted, "32 KiB in flight stalled at the new 1 KiB/s limit");
            await read;
            Assert.Equal([32 * KiB, KiB], requests);
            Assert.True(elapsed.ElapsedMilliseconds >= 900);
        }
        finally
        {
            stop.Cancel();
        }
    }

    [Fact]
    public async Task CancellationInterruptsSpeedDelayBeforePublishingBytes()
    {
        using MemoryStream source = new(new byte[KiB]);
        await using ConcurrentStream storage = new();
        using ChunkDownloader downloader = new(new Chunk(0, KiB - 1), new() { MaximumBytesPerSecond = KiB }, storage, null);
        using CancellationTokenSource stop = new();
        Task read = downloader.ReadStream(source, new PauseTokenSource().Token, stop.Token);
        Assert.Equal(KiB, source.Position);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        Assert.Equal(0, downloader.Chunk.Position);
    }

    [Fact]
    public async Task ExpiredReadReturningEofIsNotSuccessAndRetryGetsAFreshDeadline()
    {
        Mock<Stream> source = new();
        source.Setup(s => s.ReadAsync(It.IsAny<Memory<byte>>(), It.IsAny<CancellationToken>()))
            .Returns(async (Memory<byte> _, CancellationToken token) => {
                TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
                using var registration = token.Register(() => closed.TrySetResult());
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                return 0;
            });
        await using ConcurrentStream storage = new();
        Chunk chunk = new(0, -1) { Timeout = 100 };
        using ChunkDownloader downloader = new(chunk, new(), storage, null);
        PauseToken pause = new PauseTokenSource().Token;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            downloader.ReadStream(source.Object, pause, CancellationToken.None));
        using MemoryStream retry = new([42]);
        await downloader.ReadStream(retry, pause, CancellationToken.None);
        await storage.FlushAsync();
        Assert.Equal(new byte[] { 42 }, storage.Data);
    }

    [Fact]
    public async Task CancelWhilePausedDoesNotNeedResume()
    {
        using MemoryStream source = new([42]);
        await using ConcurrentStream storage = new();
        using ChunkDownloader downloader = new(new Chunk(0, 0), new(), storage, null);
        using CancellationTokenSource stop = new();
        PauseTokenSource pause = new();
        pause.Pause();
        Task read = downloader.ReadStream(source, pause.Token, stop.Token);
        stop.Cancel();
        try
        {
            await Task.WhenAny(read, Task.Delay(1000));
            Assert.True(read.IsCanceled);
        }
        finally
        {
            pause.Resume();
        }
    }
}
