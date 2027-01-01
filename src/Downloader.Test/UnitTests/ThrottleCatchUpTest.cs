using Moq;

namespace Downloader.Test.UnitTests;

public class ThrottleCatchUpTest
{
    private const int KiB = 1024;
    private const int Limit = 10 * KiB * KiB;
    private readonly LateClock _clock = new();

    [Theory]
    [InlineData(1, 100)]
    [InlineData(32, 100)]
    [InlineData(1, 400)]
    [InlineData(32, 400)]
    public async Task LateWakeupsAreRepaidWithoutOvershoot(int blockKiB, int lateMs)
    {
        await using ThrottledStream stream = new(new MemoryStream(new byte[3 * Limit]), Limit, _clock);
        byte[] block = new byte[blockKiB * KiB];
        _clock.LateMs = lateMs;
        while (_clock.NowMs < 2000)
        {
            await stream.ReadExactlyAsync(block);
            // Delays are whole milliseconds.
            Assert.InRange(stream.Position, 0, Limit * (_clock.NowMs + 1) / 1000);
        }

        // Everything but the last late wake-up is repaid.
        double due = Limit * (_clock.NowMs - lateMs) / 1000;
        Assert.True(stream.Position >= 0.99 * due, $"{stream.Position / due:P1} of the limit");
    }

    [Theory]
    [InlineData(0, 51, 1, 50)] // idle, pause or slow storage
    [InlineData(0, 10_000, 1, 50)]
    [InlineData(400, 10_000, 1, 50)] // idle also ends what a late wake-up left to repay
    [InlineData(0, 20, 100, 50)] // a slow server
    [InlineData(10_000, 0, 1, 1000)] // the computer slept
    public async Task BurstIsBounded(int lateMs, int gapMs, int gaps, int creditMs)
    {
        await using ThrottledStream stream = new(new MemoryStream(new byte[3 * Limit]), Limit, _clock);
        byte[] block = new byte[32 * KiB];
        _clock.LateMs = lateMs;
        await stream.ReadExactlyAsync(block);
        _clock.LateMs = 0;
        for (int i = 0; i < gaps; i++)
        {
            _clock.NowMs += gapMs;
            await stream.ReadExactlyAsync(block, 0, KiB);
        }

        long before = stream.Position;
        int delays = _clock.Delays;
        while (_clock.Delays == delays)
            await stream.ReadExactlyAsync(block);

        Assert.InRange(stream.Position - before, 0, Limit / 1000d * (creditMs + 1) + block.Length);
    }

    // Time passes only in delays, and every delay ends LateMs too late.
    private sealed class LateClock : TimeProvider
    {
        public double NowMs { get; set; }
        public double LateMs { get; set; }
        public int Delays { get; private set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => (long)(NowMs * TimeSpan.TicksPerMillisecond);

        public override ITimer CreateTimer(TimerCallback callback, object state, TimeSpan dueTime, TimeSpan period)
        {
            Delays++;
            NowMs += dueTime.TotalMilliseconds + LateMs;
            callback(state);
            return Mock.Of<ITimer>();
        }
    }
}
