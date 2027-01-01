using System.Buffers;
using System.Runtime.InteropServices;
using Moq;

namespace Downloader.Test.UnitTests;

public class ReadLoopBufferTest
{
    private const int KiB = 1024;

    [Theory]
    [InlineData(KiB, 1, 0)]
    [InlineData(3, 8, 0)]
    [InlineData(12 * KiB + 1, 4, 0)]
    [InlineData(64 * KiB + 17, 1, 0)]
    [InlineData(70 * KiB, 1, 69 * KiB)]
    [InlineData(0, 1, 0)]
    public async Task ReadAndRentalFitRemainingBytes(int length, int chunks, int resume)
    {
        const int block = 64 * KiB;
        DownloadConfiguration config = new() { BufferBlockSize = block, ChunkCount = chunks };
        using DownloadPackage package = new() { TotalFileSize = length };
        new ChunkHub(config).SetFileChunks(package);
        Assert.Equal(Math.Max(1, Math.Min(chunks, length)), package.Chunks.Length);
        byte[] expected = DummyData.GenerateOrderedBytes(length == 0 ? 1234 : length);
        await using ConcurrentStream storage = new() { Data = expected[..resume] };
        long progress = resume;
        foreach (Chunk chunk in package.Chunks)
        {
            chunk.Position = resume;
            int start = (int)chunk.Start + resume;
            int end = length == 0 ? expected.Length : (int)chunk.End + 1;
            using RecordingStream source = new(expected[start..end]);
            using ChunkDownloader downloader = new(chunk, config, storage, null);
            downloader.DownloadProgressChanged += (_, e) => {
                progress += e.ProgressedByteSize;
                Assert.Equal(progress - chunk.Start, e.ReceivedBytesSize);
                Assert.Equal(chunk.Length, e.TotalBytesToReceive);
            };
            await downloader.ReadStream(source, new PauseTokenSource().Token, CancellationToken.None);
            List<int> requests = [];
            for (int i = start; i < end; i += block)
                requests.Add(length == 0 ? block : Math.Min(block, end - i));
            if (length == 0)
                requests.Add(block); // EOF probe
            Assert.Equal(requests, source.Requests);
            Assert.Equal(requests.Select(PoolCapacity), source.Capacities);
        }
        await storage.FlushAsync();
        Assert.Equal(expected, storage.Data);
        Assert.Equal(expected.Length, progress);
    }

    private static int PoolCapacity(int requested)
    {
        byte[] rented = ArrayPool<byte>.Shared.Rent(requested);
        ArrayPool<byte>.Shared.Return(rented);
        return rented.Length;
    }

    [Fact]
    public void FewerBytesPerSecondThanWorkersStillAllowsARead()
    {
        DownloadConfiguration config = new() { MaximumBytesPerSecond = 1, ChunkCount = 8, ActiveChunks = 8 };
        Assert.Equal(1, config.BufferBlockSize);
    }

    [Fact]
    public async Task LiveProgressOwnsItsBytesAcrossPoolReuse()
    {
        byte[] expected = DummyData.GenerateOrderedBytes(96 * KiB + 3);
        using MemoryStream source = new(expected);
        await using ConcurrentStream storage = new();
        using ChunkDownloader downloader = new(new Chunk(0, expected.Length - 1), new() { EnableLiveStreaming = true }, storage, null);
        List<Memory<byte>> blocks = [];
        downloader.DownloadProgressChanged += (_, e) => blocks.Add(e.ReceivedBytes);
        await downloader.ReadStream(source, new PauseTokenSource().Token, CancellationToken.None);
        await storage.FlushAsync();
        Assert.Equal([32 * KiB, 32 * KiB, 32 * KiB, 3], blocks.Select(b => b.Length));
        Assert.Equal(expected, blocks.SelectMany(b => b.ToArray()));
        Assert.Equal(expected, storage.Data);
    }

    [Fact]
    public async Task DebugCanBeEnabledAfterConstruction()
    {
        Mock<ILogger> logger = new();
        bool enabled = false;
        logger.Setup(l => l.IsEnabled(LogLevel.Debug)).Returns(() => enabled);
        using MemoryStream source = new([1]);
        await using ConcurrentStream storage = new();
        using ChunkDownloader downloader = new(new Chunk(0, 0), new(), storage, null, logger.Object);
        enabled = true;
        await downloader.ReadStream(source, new PauseTokenSource().Token, CancellationToken.None);
        string[] logs = logger.Invocations.Where(i => i.Method.Name == nameof(ILogger.Log))
            .Select(i => i.Arguments[2].ToString()).ToArray();
        Assert.Contains(logs, line => line.StartsWith("Read 1 bytes"));
        Assert.Contains(logs, line => line.StartsWith("Wrote 1 bytes"));
    }

    private sealed class RecordingStream(byte[] data) : MemoryStream(data)
    {
        public List<int> Requests { get; } = [];
        public List<int> Capacities { get; } = [];

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            Assert.True(MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)buffer, out var array));
            Requests.Add(buffer.Length);
            Capacities.Add(array.Array.Length);
            return base.ReadAsync(buffer, token);
        }
    }
}
