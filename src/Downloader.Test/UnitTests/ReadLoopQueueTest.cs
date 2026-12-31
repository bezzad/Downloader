using Moq;

namespace Downloader.Test.UnitTests;

public class ReadLoopQueueTest
{
    [Fact]
    public void NullItemIsRejectedBeforeBlockingFlush()
    {
        using ConcurrentPacketBuffer<Packet> queue = new();
        Assert.Throws<ArgumentNullException>(() => queue.Add(null));
        Assert.True(queue.WaitToComplete().IsCompletedSuccessfully);
    }

    [Fact]
    public void RetainedBytesCountsOnlyArraysStillHeld()
    {
        using Packet packet = new(0, new byte[8], 1, false) { LiveData = new byte[1] };
        Assert.Equal(9, packet.RetainedBytes);
        packet.Dispose();
        Assert.Equal(1, packet.RetainedBytes);
        using Packet empty = new(0, null, 0, false);
        Assert.Equal(0, empty.RetainedBytes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShutdownReleasesBlockedWritersAndFlush(bool dispose)
    {
        using ConcurrentPacketBuffer<Packet> queue = new(2);
        Packet marker = Packet.FlushMarker();
        queue.Add(marker);
        Assert.False(queue.IsAddingCompleted);
        queue.Add(new Packet(0, new byte[1], 1, false) { LiveData = new byte[1] });
        using Packet next = new(1, new byte[1], 1, false);
        Task<bool> waiting = queue.TryAddAsync(next);
        Task flush = queue.WaitToComplete();
        Assert.False(waiting.IsCompleted);
        Assert.False(flush.IsCompleted);
        if (dispose)
            queue.Dispose();
        else
            queue.Close();
        bool accepted = await waiting.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(accepted);
        Assert.True(flush.IsCompletedSuccessfully);
        Assert.True(marker.Flushed.Task.IsCanceled);
        Assert.True(queue.IsEmpty);
    }

    [Fact]
    public async Task FailingLoggerCannotReturnAPublishedPacketToTheCaller()
    {
        Mock<ILogger> logger = new();
        logger.Setup(l => l.IsEnabled(LogLevel.Debug)).Throws(new InvalidOperationException());
        using ConcurrentPacketBuffer<Packet> queue = new(1, logger.Object);
        using Packet packet = new(0, new byte[1], 1, false);
        bool accepted = await queue.TryAddAsync(packet);
        logger.Reset();
        Assert.Equal(accepted, queue.Contains(packet));
    }
}
