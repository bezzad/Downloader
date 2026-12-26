using Downloader.Exceptions;
using Downloader.Extensions;

namespace Downloader.Test.IntegrationTests;

[Collection("Sequential")]
public abstract class DownloadIntegrationTest : BaseTestClass, IDisposable
{
    private byte[] FileData { get; set; }
    private string Url { get; set; }
    private int FileSize { get; set; }
    private string Filename { get; set; }
    private string FilePath { get; set; }
    protected DownloadConfiguration Config { get; init; }
    protected DownloadService Downloader { get; init; }

    protected DownloadIntegrationTest(ITestOutputHelper output) : base(output)
    {
        Filename = Path.GetRandomFileName();
        FilePath = Path.Combine(Path.GetTempPath(), Filename);
        FileSize = DummyFileHelper.FileSize16Kb;
        FileData = DummyFileHelper.File16Kb;
        Url = DummyFileHelper.GetFileWithNameUrl(Filename, FileSize);
    }

    public void Dispose()
    {
        if (File.Exists(FilePath))
            File.Delete(FilePath);
    }

    protected void DownloadFileCompleted(object sender, AsyncCompletedEventArgs e)
    {
        if (e.Error is not null)
        {
            Output.WriteLine("Error when completed: " + e.Error.Message);
        }
    }

    [Fact]
    public async Task DownloadUrlWithFilenameOnMemoryTest()
    {
        // arrange
        bool downloadCompletedSuccessfully = false;
        string resultMessage = "";
        Downloader.DownloadFileCompleted += (_, e) => {
            if (e.Cancelled == false && e.Error == null)
            {
                downloadCompletedSuccessfully = true;
            }
            else
            {
                resultMessage = e.Error?.Message;
            }
        };

        // act
        await using Stream memoryStream = await Downloader.DownloadFileTaskAsync(Url);

        // assert
        Assert.True(downloadCompletedSuccessfully, resultMessage);
        Assert.NotNull(memoryStream);
        Assert.True(Downloader.Package.IsSaveComplete);
        Assert.Null(Downloader.Package.FileName);
        Assert.Equal(FileSize, memoryStream.Length);
        Assert.Equal(FileSize, Downloader.Package.TotalFileSize);
        Assert.Equal(100.0, Downloader.Package.SaveProgress);
        Assert.True(FileData.AreEqual(memoryStream));
    }

    [Fact]
    public async Task DownloadAndReadFileOnDownloadFileCompletedEventTest()
    {
        // arrange
        string destFilename = FilePath;
        byte[] downloadedBytes = null;
        bool downloadCompletedSuccessfully = false;
        Downloader.DownloadFileCompleted += (_, e) => {
            if (!e.Cancelled && e.Error is null)
            {
                // Execute the downloaded file within completed event
                // Note: Execute within this event caused to an IOException:
                // The process cannot access the file '...\Temp\tmp14D3.tmp'
                // because it is being used by another process.

                downloadCompletedSuccessfully = true;
                downloadedBytes = File.ReadAllBytes(destFilename);
            }
        };

        // act
        await Downloader.DownloadFileTaskAsync(Url, destFilename);

        // assert
        Assert.True(downloadCompletedSuccessfully);
        Assert.NotNull(downloadedBytes);
        Assert.Equal(destFilename, Downloader.Package.FileName);
        Assert.Equal(FileSize, Downloader.Package.TotalFileSize);
        Assert.Equal(FileSize, downloadedBytes.Length);
        Assert.Equal(FileData.Length, downloadedBytes.Length);
        Assert.True(FileData.SequenceEqual(downloadedBytes));

        File.Delete(destFilename);
    }

    [Fact]
    public async Task Download16KbWithoutFilenameOnDirectoryTest()
    {
        // arrange
        DirectoryInfo dir = new(Path.GetTempPath());

        // act
        await Downloader.DownloadFileTaskAsync(Url, dir);

        // assert
        Assert.True(Downloader.Package.IsSaveComplete);
        Assert.True(File.Exists(Downloader.Package.FileName));
        Assert.NotNull(Downloader.Package.FileName);
        Assert.StartsWith(DummyFileHelper.TempDirectory, Downloader.Package.FileName);
        Assert.Equal(FilePath, Downloader.Package.FileName);
        Assert.Equal(FileSize, Downloader.Package.TotalFileSize);
        Assert.True(FileData.AreEqual(File.OpenRead(Downloader.Package.FileName)));

        File.Delete(FilePath);
    }

    [Fact]
    public async Task Download16KbWithFilenameTest()
    {
        // act
        await Downloader.DownloadFileTaskAsync(Url, FilePath);

        // assert
        Assert.True(File.Exists(Downloader.Package.FileName));
        Assert.NotNull(Downloader.Package.FileName);
        Assert.StartsWith(DummyFileHelper.TempDirectory, Downloader.Package.FileName);
        Assert.Equal(FileSize, Downloader.Package.TotalFileSize);
        Assert.True(FileData.AreEqual(File.OpenRead(Downloader.Package.FileName)));

        File.Delete(Downloader.Package.FileName);
    }

    [Fact(Timeout = 20_000)]
    public async Task Download1KbWhenAnotherBiggerFileExistTest()
    {
        // arrange
        string url1KbFile = DummyFileHelper.GetFileUrl(DummyFileHelper.FileSize1Kb);
        FileInfo file = new(GetTempNoFilename());

        // act
        // write file bigger than download file
        await File.WriteAllBytesAsync(file.FullName, DummyData.GenerateSingleBytes(2048, 250));
        if (File.Exists(file.FullName))
        {
            // override file with downloader
            await Downloader.DownloadFileTaskAsync(url1KbFile, file.FullName);
        }

        // assert
        Assert.True(File.Exists(file.FullName));
        Assert.Equal(file.FullName, Downloader.Package.FileName);
        Assert.Equal(DummyFileHelper.FileSize1Kb, Downloader.Package.TotalFileSize);
        Assert.Equal(DummyFileHelper.FileSize1Kb, file.Length);
        Assert.True(DummyFileHelper.File1Kb.AreEqual(file.OpenRead()));

        file.Delete();
    }

    [Fact]
    public async Task Download16KbOnMemoryTest()
    {
        // act
        Stream fileBytes = await Downloader.DownloadFileTaskAsync(Url);

        // assert
        Assert.Equal(expected: FileSize, actual: Downloader.Package.TotalFileSize);
        Assert.Equal(FileSize, fileBytes.Length);
        Assert.True(FileData.AreEqual(fileBytes));
    }

    [Fact]
    public async Task DownloadProgressChangedTest()
    {
        // arrange
        long progressedBytes = 0;
        long lastReceived = 0;
        Downloader.DownloadProgressChanged += (_, e) => {
            progressedBytes += e.ProgressedByteSize;
            lastReceived = e.ReceivedBytesSize;
        };

        // act
        await Downloader.DownloadFileTaskAsync(Url);
        await WaitForProgressEvents(Downloader);

        // assert — updates can be merged (issue #256), but every byte is reported once.
        Assert.Equal(FileSize, progressedBytes);
        Assert.Equal(FileSize, lastReceived);
        Assert.Equal(100.0, Downloader.Package.SaveProgress);
        Assert.True(Downloader.Package.IsSaveComplete);
        Assert.False(Downloader.Package.IsSaving);
    }

    [Fact]
    public async Task StopResumeDownloadTest()
    {
        // arrange
        int expectedStopCount = 2;
        int stopCount = 0;
        int cancellationsOccurrenceCount = 0;
        int downloadFileExecutionCounter = 0;
        bool downloadCompletedSuccessfully = false;
        Downloader.DownloadFileCompleted += (_, e) => {
            if (e.Cancelled)
            {
                cancellationsOccurrenceCount++;
            }
            else
            {
                downloadCompletedSuccessfully = true;
            }
        };
        Downloader.DownloadStarted += async delegate {
            if (expectedStopCount > stopCount)
            {
                // Stopping after start of downloading
                stopCount++;
                await Downloader.CancelTaskAsync();
            }
        };

        // act
        await Downloader.DownloadFileTaskAsync(Url, GetTempNoFilename());
        while (expectedStopCount > downloadFileExecutionCounter++)
        {
            // resume download from stopped point.
            await Downloader.DownloadFileTaskAsync(Downloader.Package);
        }

        byte[] stream = await File.ReadAllBytesAsync(Downloader.Package.FileName);

        // assert
        Assert.True(File.Exists(Downloader.Package.FileName));
        Assert.Equal(FileSize, Downloader.Package.TotalFileSize);
        Assert.Equal(expectedStopCount, stopCount);
        Assert.Equal(expectedStopCount, cancellationsOccurrenceCount);
        Assert.True(downloadCompletedSuccessfully);
        Assert.Equal(FileData.Length, stream.Length);
        Assert.True(FileData.SequenceEqual(stream.ToArray()));

        File.Delete(Downloader.Package.FileName);
    }

    [Fact]
    public async Task PauseResumeDownloadTest()
    {
        // arrange
        int expectedPauseCount = 2;
        int pauseCount = 0;
        bool downloadCompletedSuccessfully = false;
        Downloader.DownloadFileCompleted += (_, e) => {
            if (e.Cancelled == false && e.Error is null)
                downloadCompletedSuccessfully = true;
        };
        Downloader.DownloadProgressChanged += delegate {
            if (expectedPauseCount > pauseCount)
            {
                // Stopping after start of downloading
                Downloader.Pause();
                pauseCount++; // Because of concurrency may be pauseCount > expectedPauseCount
                Downloader.Resume();
            }
        };

        // act
        await Downloader.DownloadFileTaskAsync(Url, GetTempNoFilename());
        await WaitForProgressEvents(Downloader); // the handler may still be between Pause and Resume
        byte[] stream = await File.ReadAllBytesAsync(Downloader.Package.FileName);

        // assert
        Assert.False(Downloader.IsPaused);
        Assert.True(File.Exists(Downloader.Package.FileName));
        Assert.Equal(FileSize, Downloader.Package.TotalFileSize);
        Assert.True(downloadCompletedSuccessfully);
        Assert.True(FileData.SequenceEqual(stream.ToArray()));

        File.Delete(Downloader.Package.FileName);
    }

    [Fact]
    public async Task StopResumeDownloadFromLastPositionTest()
    {
        // arrange
        int expectedStopCount = 1;
        int stopCount = 0;
        int downloadFileExecutionCounter = 0;
        long totalProgressedByteSize = 0L;
        long totalReceivedBytes = 0L;
        Config.BufferBlockSize = 1024;
        Config.EnableLiveStreaming = true;

        Downloader.DownloadProgressChanged += (_, e) => {
            Interlocked.Add(ref totalProgressedByteSize, e.ProgressedByteSize);
            Interlocked.Add(ref totalReceivedBytes, e.ReceivedBytes.Length);
        };
        Downloader.ChunkDownloadProgressChanged += (_, _) => {
            if (expectedStopCount > stopCount)
            {
                // Stopping after start of downloading
                Downloader.CancelAsync();
                Interlocked.Increment(ref stopCount);
            }
        };

        // act
        await Downloader.DownloadFileTaskAsync(Url);
        while (expectedStopCount > downloadFileExecutionCounter++)
        {
            // resume download from stopped point.
            await Downloader.DownloadFileTaskAsync(Downloader.Package);
        }
        await WaitForProgressEvents(Downloader);

        // assert
        Assert.Equal(FileSize, Downloader.Package.TotalFileSize);
        Assert.Equal(FileSize, totalReceivedBytes);
        Assert.Equal(FileSize, totalProgressedByteSize);
    }

    [Fact]
    public async Task StopResumeDownloadOverFirstPackagePositionTest()
    {
        // arrange
        int cancellationCount = 4;
        bool isSavingStateBeforeCancel = false;
        Config.EnableLiveStreaming = true;

        Downloader.ChunkDownloadProgressChanged += async (_, _) => {
            isSavingStateBeforeCancel |= Downloader.Package.IsSaving;
            // Interlocked: progress events fire concurrently across parallel chunks, so a plain
            // --count races and can leak an extra cancel into the attempt meant to complete.
            // Once the counter is exhausted no attempt is cancelled, so a resume runs to the end.
            if (Interlocked.Decrement(ref cancellationCount) > 0)
            {
                // Stopping after start of downloading
                await Downloader.CancelTaskAsync();
            }
        };

        // act
        Stream result = await Downloader.DownloadFileTaskAsync(Url);
        // check point of package for once time
        string firstCheckPointPackage = JsonConvert.SerializeObject(Downloader.Package);

        while (Downloader.IsCancelled)
        {
            DownloadPackage restoredPackage = JsonConvert.DeserializeObject<DownloadPackage>(firstCheckPointPackage);

            // resume download from first stopped point.
            result = await Downloader.DownloadFileTaskAsync(restoredPackage);
        }

        // assert
        Assert.True(Downloader.Package.IsSaveComplete);
        Assert.False(Downloader.Package.IsSaving);
        Assert.True(isSavingStateBeforeCancel);
        Assert.Equal(FileSize, Downloader.Package.TotalFileSize);
        Assert.Equal(FileSize, result.Length);
    }

    [Fact]
    public async Task TestTotalReceivedBytesWhenResumeDownload()
    {
        // arrange
        bool canStopDownload = true;
        long totalDownloadSize = 0L;
        double lastProgressPercentage = 0.0;
        Config.BufferBlockSize = 1024;
        Config.ChunkCount = 1;
        Config.EnableLiveStreaming = true;
        Downloader.DownloadProgressChanged += (_, e) => {
            totalDownloadSize += e.ReceivedBytes.Length;
            lastProgressPercentage = e.ProgressPercentage;
        };
        Downloader.ChunkDownloadProgressChanged += async (_, _) => {
            if (canStopDownload && Downloader.Package.ReceivedBytesSize > FileSize / 2)
            {
                // Stopping after start of downloading
                canStopDownload = false;
                await Downloader.CancelTaskAsync();
            }
        };

        // act
        await Downloader.DownloadFileTaskAsync(Url);
        await Downloader.DownloadFileTaskAsync(Downloader.Package); // resume download from stopped point.
        await WaitForProgressEvents(Downloader);

        // assert
        Assert.True(Downloader.Package.IsSaveComplete);
        Assert.False(Downloader.IsCancelled);
        Assert.Equal(FileSize, Downloader.Package.TotalFileSize);
        Assert.Equal(FileSize, totalDownloadSize);
        Assert.Equal(100.0, lastProgressPercentage);
    }

    [Fact]
    public async Task TestTotalReceivedBytesOnResumeDownloadWhenLostDownloadedData()
    {
        // arrange
        bool canStopDownload = true;
        long totalDownloadSize = 0L;
        double lastProgressPercentage = 0.0;
        Config.BufferBlockSize = 1024;
        Config.ChunkCount = 1;
        Downloader.DownloadProgressChanged += (_, e) => {
            totalDownloadSize = e.ReceivedBytesSize;
            lastProgressPercentage = e.ProgressPercentage;
        };
        Downloader.ChunkDownloadProgressChanged += (_, _) => {
            if (canStopDownload && Downloader.Package.ReceivedBytesSize > FileSize / 2)
            {
                // Stopping after start of downloading
                Downloader.CancelAsync();
                canStopDownload = false;
            }
        };

        // act
        await Downloader.DownloadFileTaskAsync(Url);
        await Downloader.Package.Storage.DisposeAsync(); // set position to zero
        await Downloader.DownloadFileTaskAsync(Downloader.Package); // resume download from stopped point.
        await WaitForProgressEvents(Downloader);

        // assert
        Assert.Equal(FileSize, Downloader.Package.TotalFileSize);
        Assert.Equal(FileSize, totalDownloadSize);
        Assert.Equal(100.0, lastProgressPercentage);
        Assert.Equal(100.0, Downloader.Package.SaveProgress);
    }

    [Fact]
    public async Task SpeedLimitTest()
    {
        // arrange
        double averageSpeed = 0;
        const double tolerance = 2;
        const int speed = 1024 * 1024; // 1MB/s
        const int fileSize = 1024 * 1024 * 10; // 10MB
        string url = DummyFileHelper.GetFileWithNameUrl(Filename, fileSize);
        Config.BufferBlockSize = 1024; // 1KB
        Config.MaximumBytesPerSecond = speed;

        Downloader.DownloadProgressChanged += (_, e) => {
            averageSpeed = e.AverageBytesPerSecondSpeed;
        };

        // act
        await Downloader.DownloadFileTaskAsync(url);
        await WaitForProgressEvents(Downloader);

        // assert
        Assert.Equal(fileSize, Downloader.Package.TotalFileSize);
        Assert.Equal(speed, Config.MaximumBytesPerSecond);
        Assert.True(averageSpeed <= Config.MaximumBytesPerSecond * tolerance,
            $"Average Speed: {averageSpeed} , Speed Limit: {speed}");
    }

    [Fact]
    public async Task DynamicSpeedLimitTest()
    {
        // arrange
        const long size = 1024 * 256; // 256KB
        const int speedUpLevels = 4; // 4 levels
        const int levelPercent = 100 / speedUpLevels; // 20% each level
        const double tolerance = 2; // 200% of expected avg speed
        const int speedPerStep = 8192; // 8KB/s
        const double sumLevelsSectors = speedUpLevels * (speedUpLevels + 1) / 2d; // n*(n+1)/2
        const double expectedAverageSpeed = speedPerStep * sumLevelsSectors / speedUpLevels;
        int currentLevel = 1;
        long averageSpeed = 0;
        object lockObj = new();
        string url = DummyFileHelper.GetFileWithNameUrl(Filename, size);

        Config.BufferBlockSize = 1024;
        Config.MaximumBytesPerSecond = speedPerStep;

        Downloader.DownloadProgressChanged += (_, e) => {
            averageSpeed = (long)e.AverageBytesPerSecondSpeed;
            lock (lockObj)
            {
                if (currentLevel <= speedUpLevels &&
                    (int)e.ProgressPercentage / (levelPercent * currentLevel) > 1)
                {
                    currentLevel++;
                    // increase speed each 25% of progress:  25%, 50%, 75%, 100%
                    Config.MaximumBytesPerSecond += speedPerStep;
                }
            }
        };

        // act
        await Downloader.DownloadFileTaskAsync(url);
        await WaitForProgressEvents(Downloader);

        // assert
        Assert.Equal(size, Downloader.Package.TotalFileSize);
        Assert.True(averageSpeed <= expectedAverageSpeed * tolerance,
            $"Avg Speed: {averageSpeed} , Expected Avg Speed Limit: {expectedAverageSpeed} * {tolerance}, ");
    }

    [Fact]
    public async Task TestSizeWhenDownloadOnMemoryStream()
    {
        // arrange

        // act
        await using Stream stream = await Downloader.DownloadFileTaskAsync(Url);

        // assert
        Assert.Equal(FileSize, Downloader.Package.TotalFileSize);
        Assert.Equal(FileSize, stream.Length);
    }

    [Fact]
    public async Task TestTypeWhenDownloadOnMemoryStream()
    {
        // arrange

        // act
        await using Stream stream = await Downloader.DownloadFileTaskAsync(Url);

        // assert
        Assert.True(stream is MemoryStream);
    }

    [Fact]
    public async Task TestContentWhenDownloadOnMemoryStream()
    {
        // act
        await using Stream stream = await Downloader.DownloadFileTaskAsync(Url);
        byte[] data = (stream as MemoryStream)?.ToArray();

        // assert
        Assert.NotNull(data);
        Assert.Equal(FileData.Length, data.Length);
        Assert.True(FileData.SequenceEqual(data));
    }

    [Fact(Timeout = 60_000)]
    public async Task Download256BytesRangeOfFileTest()
    {
        // arrange
        Config.RangeDownload = true;
        Config.RangeLow = 256;
        Config.RangeHigh = 511;
        long totalSize = Config.RangeHigh - Config.RangeLow + 1;

        // act
        await using Stream stream = await Downloader.DownloadFileTaskAsync(Url);

        // assert
        Assert.NotNull(stream);
        Assert.Equal(totalSize, stream.Length);
        Assert.Equal(totalSize, Downloader.Package.TotalFileSize);
        Assert.Equal(100.0, Downloader.Package.SaveProgress);
        Assert.IsType<MemoryStream>(stream);

        byte[] bytes = ((MemoryStream)stream).ToArray();
        for (int i = 0; i < totalSize; i++)
            Assert.Equal((byte)i, bytes[i]);
    }

    [Fact]
    public async Task DownloadNegativeRangeOfFileTest()
    {
        // arrange
        Config.RangeDownload = true;
        Config.RangeLow = -256;
        Config.RangeHigh = 255;
        int totalSize = 256;

        // act
        await using Stream stream = await Downloader.DownloadFileTaskAsync(Url);
        byte[] bytes = ((MemoryStream)stream).ToArray();

        // assert
        Assert.NotNull(stream);
        Assert.Equal(totalSize, stream.Length);
        Assert.Equal(totalSize, Downloader.Package.TotalFileSize);
        Assert.Equal(100.0, Downloader.Package.SaveProgress);
        for (int i = 0; i < totalSize; i++)
            Assert.Equal((byte)i, bytes[i]);
    }

    [Fact]
    public async Task TestDownloadParallelVsHalfOfChunks()
    {
        // arrange
        int maxParallelCountTasks = Config.ChunkCount / 2;
        Config.ParallelCount = maxParallelCountTasks;

        int actualMaxParallelCountTasks = 0;
        Downloader.ChunkDownloadProgressChanged += (_, e) => {
            actualMaxParallelCountTasks = Math.Max(actualMaxParallelCountTasks, e.ActiveChunks);
        };

        // act
        await using Stream stream = await Downloader.DownloadFileTaskAsync(Url);
        byte[] bytes = ((MemoryStream)stream).ToArray();

        // assert
        Assert.True(maxParallelCountTasks >= actualMaxParallelCountTasks);
        Assert.NotNull(stream);
        Assert.Equal(FileSize, stream.Length);
        Assert.Equal(FileSize, Downloader.Package.TotalFileSize);
        Assert.Equal(100.0, Downloader.Package.SaveProgress);
        for (int i = 0; i < FileSize; i++)
            Assert.Equal((byte)i, bytes[i]);
    }

    [Fact(Timeout = 30_000)]
    public async Task TestResumeImmediatelyAfterCanceling()
    {
        // arrange
        bool canStopDownload = true;
        double lastProgressPercentage = 0d;
        bool? stopped = null;
        SemaphoreSlim semaphoreSlim = new(1, 1);
        TaskCompletionSource<bool> cancellationCompleted = new();

        Downloader.DownloadFileCompleted += (_, e) => {
            stopped ??= e.Cancelled;
            if (stopped == true)
                cancellationCompleted.TrySetResult(true);
        };
        Downloader.ChunkDownloadProgressChanged += async (_, _) => {
            double percent = ReceivedPercent(Downloader);
            if (canStopDownload && percent > 50)
            {
                try
                {
                    await semaphoreSlim.WaitAsync();
                    if (canStopDownload)
                    {
                        canStopDownload = false;
                        lastProgressPercentage = percent;
                        await Downloader.CancelTaskAsync();
                    }
                }
                finally
                {
                    semaphoreSlim.Release();
                }
            }
        };

        // act
        await Downloader.DownloadFileTaskAsync(Url);
        await cancellationCompleted.Task; // Wait for cancellation to complete
        await using Stream stream = await Downloader.DownloadFileTaskAsync(Downloader.Package); // resume

        // assert
        Assert.True(stopped);
        Assert.True(lastProgressPercentage > 50);
        Assert.True(Downloader.Package.IsSaveComplete);
        Assert.False(Downloader.IsCancelled);
    }

    [Theory]
    [InlineData(true)] // Remove File When Download Failed Test
    [InlineData(false)] // Keep File When Download Failed Test
    public async Task KeepOrRemoveFileWhenDownloadFailedTest(bool clearFileAfterFailure)
    {
        // arrange
        Config.MaxTryAgainOnFailure = 0;
        Config.ClearPackageOnCompletionWithFailure = clearFileAfterFailure;
        Config.DownloadFileExtension = "test";
        DownloadService downloadService = new(Config);
        string url = DummyFileHelper.GetFileWithFailureAfterOffset(FileSize, FileSize / 2);

        // act
        await downloadService.DownloadFileTaskAsync(url, FilePath);
        await Task.Delay(1000);

        // assert
        Assert.Equal(FilePath, downloadService.Package.FileName);
        Assert.False(downloadService.Package.IsSaveComplete);
        Assert.False(downloadService.Package.IsSaving);
        Assert.NotEqual(clearFileAfterFailure, File.Exists(downloadService.Package.DownloadingFileName));
    }

    [Theory]
    [InlineData(true)] // Test Retry Download After Timeout
    [InlineData(false)] // Test Retry Download After Failure
    public async Task TestRetryDownloadAfterFailure(bool timeout)
    {
        // arrange
        Exception error = null;
        int fileSize = FileSize;
        int failureOffset = fileSize / 2;
        Config.MaxTryAgainOnFailure = 5;
        Config.BufferBlockSize = 1024;
        Config.MinimumSizeOfChunking = 0;
        Config.BlockTimeout = 1000;
        Config.ClearPackageOnCompletionWithFailure = false;
        DownloadService downloadService = new(Config);
        TaskCompletionSource<bool> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        string url = timeout
            ? DummyFileHelper.GetFileWithTimeoutAfterOffset(fileSize, failureOffset)
            : DummyFileHelper.GetFileWithFailureAfterOffset(fileSize, failureOffset);
        downloadService.DownloadFileCompleted += (_, e) => {
            error ??= e.Error;
            tcs.TrySetResult(true);
        };

        // act
        Stream stream = await downloadService.DownloadFileTaskAsync(url);
        await tcs.Task; // Wait for completion event
        int retryCount = downloadService.Package.Chunks.Sum(chunk => chunk.FailureCount);

        // assert
        Assert.False(downloadService.Package.IsSaveComplete);
        Assert.False(downloadService.Package.IsSaving);
        Assert.Equal(DownloadStatus.Failed, downloadService.Package.Status);
        Assert.IsType<HttpRequestException>(error);
        Assert.True(((HttpRequestException)error).IsMomentumError());
        Assert.True(Config.MaxTryAgainOnFailure <= retryCount,
            $"Retry download count: {retryCount} > {Config.MaxTryAgainOnFailure}");
        Assert.NotNull(error);
        Assert.Equal(failureOffset, stream.Length);

        await stream.DisposeAsync();
    }

    [Fact]
    public async Task DownloadMultipleFilesWithOneDownloaderInstanceTest()
    {
        // arrange
        int size1 = 1024 * 8;
        int size2 = 1024 * 16;
        int size3 = 1024 * 32;
        int size4 = 1024 * 64;
        string url1 = DummyFileHelper.GetFileUrl(size1);
        string url2 = DummyFileHelper.GetFileUrl(size2);
        string url3 = DummyFileHelper.GetFileUrl(size3);
        string url4 = DummyFileHelper.GetFileUrl(size4);

        // act
        Stream file1 = await Downloader.DownloadFileTaskAsync(url1);
        Stream file2 = await Downloader.DownloadFileTaskAsync(url2);
        Stream file3 = await Downloader.DownloadFileTaskAsync(url3);
        Stream file4 = await Downloader.DownloadFileTaskAsync(url4);

        // assert
        Assert.Equal(size1, file1.Length);
        Assert.Equal(size2, file2.Length);
        Assert.Equal(size3, file3.Length);
        Assert.Equal(size4, file4.Length);
    }

    [Fact]
    public async Task TestStopDownloadWithCancellationToken()
    {
        // arrange
        double downloadProgress = 0d;
        bool downloadCancelled = false;
        CancellationTokenSource cts = new();

        Downloader.DownloadFileCompleted += (_, e) => downloadCancelled = e.Cancelled;
        Downloader.ChunkDownloadProgressChanged += (_, _) => {
            // Keep the peak: several chunks raise this event at once, so the update must be atomic
            // (see RecordPeak) — a plain Math.Max assignment loses the larger value under a race.
            double percent = ReceivedPercent(Downloader);
            RecordPeak(ref downloadProgress, percent);
            if (percent > 10)
            {
                // Stopping after 10% progress of downloading
                cts.Cancel();
            }
        };

        // act
        await Downloader.DownloadFileTaskAsync(Url, cts.Token);
        // Introduce a delay to allow for some progress
        await Task.Delay(500); // Adjust the delay time as needed

        // assert
        Assert.True(downloadCancelled);
        Assert.True(Downloader.IsCancelled);
        Assert.True(Downloader.Status == DownloadStatus.Stopped);
        Assert.True(downloadProgress > 10);
    }

    [Fact(Timeout = 30_000)]
    public async Task TestResumeDownloadWithAnotherUrl()
    {
        // arrange
        string url1 = DummyFileHelper.GetFileWithNameUrl("file1.dat", FileSize);
        string url2 = DummyFileHelper.GetFileWithNameUrl("file2.dat", FileSize);
        bool canStopDownload = true;
        long totalDownloadSize = 0L;
        Config.BufferBlockSize = 1024;
        Config.ChunkCount = 4;
        Downloader.DownloadProgressChanged += (_, e) => totalDownloadSize = e.ReceivedBytesSize;
        Downloader.ChunkDownloadProgressChanged += (_, _) => {
            if (canStopDownload && Downloader.Package.ReceivedBytesSize > FileSize / 4)
            {
                // Stopping after start of downloading
                Downloader.CancelAsync();
                canStopDownload = false;
            }
        };

        // act
        await Downloader.DownloadFileTaskAsync(url1);
        await Downloader.DownloadFileTaskAsync(Downloader.Package, url2); // resume download with new url2.
        await WaitForProgressEvents(Downloader);

        // assert
        Assert.Equal(FileSize, Downloader.Package.TotalFileSize);
        Assert.Equal(FileSize, totalDownloadSize);
        Assert.Equal(Downloader.Package.Storage.Length, FileSize);
        Assert.Equal(100.0, Downloader.Package.SaveProgress);
    }

    [Theory]
    [InlineData(8, 2)] // Download A File From 8 Urls With 2 Chunks Test
    [InlineData(2, 8)] // Download A File From 2 Urls With 8 Chunks Test
    [InlineData(8, 8)] // Download A File From 8 Urls With 8 Chunks Test
    public async Task DownloadAFileFromMultipleUrlsWithMultipleChunksTest(int urlsCount, int chunksCount)
    {
        // arrange
        Config.ChunkCount = chunksCount;
        Config.ParallelCount = chunksCount;
        int totalSize = FileSize;
        int chunkSize = totalSize / Config.ChunkCount;

        string[] urls = Enumerable.Range(1, urlsCount)
            .Select(i => DummyFileHelper.GetFileWithNameUrl("test-file_" + i, totalSize, (byte)i))
            .ToArray();

        // act
        await using Stream stream = await Downloader.DownloadFileTaskAsync(urls);
        byte[] bytes = ((MemoryStream)stream).ToArray();

        // assert
        Assert.NotNull(stream);
        Assert.Equal(totalSize, stream.Length);
        Assert.Equal(totalSize, Downloader.Package.TotalFileSize);
        Assert.Equal(100.0, Downloader.Package.SaveProgress);
        for (int i = 0; i < totalSize; i++)
        {
            byte chunkIndex = (byte)(i / chunkSize);
            int expectedByte = (chunkIndex % urlsCount) + 1;
            Assert.Equal(expectedByte, bytes[i]);
        }
    }

    [Fact]
    public async Task EachChunkUsesItsOwnUrlWhenWorkersAreFewerThanChunksTest()
    {
        // arrange: one worker downloads all 4 chunks, so a url chosen per worker would serve them all
        const int urlsCount = 2;
        Config.ChunkCount = 4;
        Config.ParallelCount = 1;
        int totalSize = FileSize;
        int chunkSize = totalSize / Config.ChunkCount;
        string[] urls = Enumerable.Range(1, urlsCount)
            .Select(i => DummyFileHelper.GetFileWithNameUrl("test-file_" + i, totalSize, (byte)i))
            .ToArray();

        // act
        await using Stream stream = await Downloader.DownloadFileTaskAsync(urls);
        byte[] bytes = ((MemoryStream)stream).ToArray();

        // assert: chunk i comes from url i % count
        Assert.Equal(totalSize, bytes.Length);
        for (int i = 0; i < totalSize; i++)
            Assert.Equal((i / chunkSize % urlsCount) + 1, bytes[i]);
    }

    [Fact]
    public async Task DownloadBigFileOnDisk()
    {
        // arrange
        const int totalSize = 1024 * 1024 * 128; // 128MB
        Config.ChunkCount = 8;
        Config.ParallelCount = 8;
        Config.MaximumBytesPerSecond = 0;
        string url = DummyFileHelper.GetFileWithNameUrl(Filename, totalSize);
        byte[] actualFile = DummyData.GenerateOrderedBytes(totalSize);

        // act
        await Downloader.DownloadFileTaskAsync(url, FilePath);
        byte[] file = await File.ReadAllBytesAsync(FilePath);

        // assert
        Assert.Equal(totalSize, Downloader.Package.TotalFileSize);
        Assert.Equal(totalSize, file.Length);
        Assert.Equal(100.0, Downloader.Package.SaveProgress);
        Assert.True(file.SequenceEqual(actualFile));

        File.Delete(FilePath);
    }

    [Fact]
    public async Task DownloadBigFileOnMemory()
    {
        // arrange
        int totalSize = 1024 * 1024 * 100; // 100MB
        Config.ChunkCount = 8;
        Config.ParallelCount = 8;
        Config.MaximumBytesPerSecond = 0;
        string url = DummyFileHelper.GetFileWithNameUrl(Filename, totalSize);
        byte[] actualFile = DummyData.GenerateOrderedBytes(totalSize);

        // act
        await using Stream stream = await Downloader.DownloadFileTaskAsync(url);

        // assert
        Assert.Equal(totalSize, Downloader.Package.TotalFileSize);
        Assert.Equal(totalSize, stream.Length);
        Assert.Equal(100.0, Downloader.Package.SaveProgress);
        Assert.True(actualFile.AreEqual(stream));
    }

    [Fact]
    public async Task DownloadBigFileWithMemoryLimitationOnDisk()
    {
        // arrange
        int totalSize = 1024 * 1024 * 512; // 512MB
        byte fillByte = 123;
        Config.ChunkCount = 16;
        Config.ParallelCount = 16;
        Config.MaximumBytesPerSecond = 0;
        Config.MaximumMemoryBufferBytes = 1024 * 1024 * 50; // 50MB
        string url = DummyFileHelper.GetFileWithNameUrl(Filename, totalSize, fillByte);
        //Downloader.AddLogger(FileLogger.Factory("D:\\TestDownload"));

        // act
        await Downloader.DownloadFileTaskAsync(url, FilePath);
        await using FileStream fileStream = File.Open(FilePath, FileMode.Open, FileAccess.Read);

        // assert
        Assert.Equal(totalSize, Downloader.Package.TotalFileSize);
        Assert.Equal(totalSize, fileStream.Length);
        Assert.Equal(100.0, Downloader.Package.SaveProgress);
        for (int i = 0; i < totalSize; i++)
        {
            Assert.Equal(fillByte, fileStream.ReadByte());
        }
    }

    [Fact]
    public async Task StorePackageFileWhenDownloadInProgress()
    {
        // arrange
        const int totalSize = 1024 * 1024 * 32; // 32MB
        double snapshotPoint = 0.25; // 25%
        string url = DummyFileHelper.GetFileWithNameUrl(Filename, totalSize);
        byte[] data = DummyData.GenerateOrderedBytes(totalSize);
        byte[] buffer = new byte[totalSize];
        string snapshot = "";
        Exception error = null;

        Config.ChunkCount = 8;
        Config.ParallelCount = 8;
        Config.BufferBlockSize = 1024;
        Config.ClearPackageOnCompletionWithFailure = false;
        // SaveProgress counts written bytes. Without a limit the chunks can read the whole file before a
        // slow disk wrote 0.25% of it, and then no snapshot is taken. The limit makes the chunks wait
        // for the writer, so the snapshot points are always reached.
        Config.MaximumMemoryBufferBytes = 1024 * 1024;

        DownloadService downloader = new(Config, LogFactory);
        DownloadService resumeDownloader = new(Config, LogFactory);
        resumeDownloader.DownloadFileCompleted += (_, args) => error = args.Error;
        downloader.ChunkDownloadProgressChanged += async (_, _) => {
            if (snapshotPoint >= downloader.Package.SaveProgress)
                return;
            if (string.IsNullOrWhiteSpace(snapshot))
            {
                // First snapshot point
                snapshotPoint += 0.25; // +25%
                snapshot = JsonConvert.SerializeObject(downloader.Package);
                Output.WriteLine($"snapshot on {snapshotPoint * 100}%");
            }
            else
            {
                // Second snapshot point
                if (downloader.Status != DownloadStatus.Stopped)
                {
                    Output.WriteLine($"Canceling download...");
                    await downloader.CancelTaskAsync(); // stop download
                }
            }
        };

        // act
        Output.WriteLine("Starting download...");
        await downloader.DownloadFileTaskAsync(url, FilePath);

        // assert
        Assert.False(string.IsNullOrWhiteSpace(snapshot));

        await using DownloadPackage package = JsonConvert.DeserializeObject<DownloadPackage>(snapshot);
        Assert.Equal(totalSize, package.TotalFileSize);
        Assert.True(package.SaveProgress < 100);
        Assert.True(package.SaveProgress > 0);

        Output.WriteLine("Resuming download...");
        await resumeDownloader.DownloadFileTaskAsync(package);
        Assert.Null(package.Storage);
        Assert.Null(error);
        Assert.True(package.IsSaveComplete);

        Output.WriteLine("Download completed.");
        await using FileStream stream = File.OpenRead(FilePath);
        int readBytes = await stream.ReadAsync(buffer.AsMemory());
        Assert.Equal(totalSize, actual: stream.Length);
        Assert.Equal(totalSize, readBytes);
        // for (int i = 0; i < buffer.Length; i++)
        //     Assert.True(buffer[i] == data[i], $"buffer[{i}]: {buffer[i]} != data[{i}]: {data[i]}");
        Assert.True(data.SequenceEqual(buffer));

        // Clear
        stream.Close();
        File.Delete(FilePath);
    }

    [Fact]
    public async Task TestDownloadFromRedirectedUrl()
    {
        // arrange
        string url = DummyFileHelper.GetFileWithNameOnRedirectUrl(Filename, FileSize);

        // act
        await using Stream memoryStream = await Downloader.DownloadFileTaskAsync(url);

        // assert
        Assert.NotNull(memoryStream);
        Assert.True(Downloader.Package.IsSaveComplete);
        Assert.Null(Downloader.Package.FileName);
        Assert.Equal(FileSize, memoryStream.Length);
        Assert.Equal(FileSize, Downloader.Package.TotalFileSize);
    }

    [Fact]
    public async Task TestDownloadFromCookieChallengedUrl()
    {
        // arrange: the server answers the first request with a "307 to self" + Set-Cookie and only
        // serves the file once the retry carries that cookie (ArvanCloud/Cloudflare-style wall).
        string url = DummyFileHelper.GetFileBehindCookieChallengeUrl(Filename, FileSize);

        // act
        await using Stream memoryStream = await Downloader.DownloadFileTaskAsync(url);

        // assert
        Assert.NotNull(memoryStream);
        Assert.True(Downloader.Package.IsSaveComplete);
        Assert.Equal(FileSize, memoryStream.Length);
        Assert.Equal(FileSize, Downloader.Package.TotalFileSize);
        Assert.True(DummyFileHelper.File16Kb.AreEqual(memoryStream));
    }

    [Theory]
    [InlineData(10240, 10, 1024)]
    [InlineData(12303, 12, 1024)]
    [InlineData(12800, 12, 1024)]
    public async Task DownloadAndValidateDownloadedFileTest(int size, int chunk, int bufferSize)
    {
        // arrange
        FileData = DummyData.GenerateOrderedBytes(size);
        Url = DummyFileHelper.GetFileWithNameUrl(Filename, size);
        Config.BufferBlockSize = bufferSize;
        Config.ChunkCount = chunk;

        // act
        await Downloader.DownloadFileTaskAsync(Url, FilePath);
        byte[] downloadedBytes = await File.ReadAllBytesAsync(FilePath);

        // assert
        Assert.NotNull(downloadedBytes);
        Assert.Equal(FilePath, Downloader.Package.FileName);
        Assert.Equal(size, Downloader.Package.TotalFileSize);
        Assert.Equal(size, downloadedBytes.Length);
        Assert.True(FileData.SequenceEqual(downloadedBytes));

        File.Delete(FilePath);
    }

    [Fact]
    public async Task CancellationTokenStopDownloadDirectlyTest()
    {
        // arrange
        FileSize = 1024*1024; // 1MB
        FileData = DummyData.GenerateOrderedBytes(FileSize);
        Url = DummyFileHelper.GetFileWithNameUrl(Filename, FileSize);
        Config.BufferBlockSize = 512;
        Config.ChunkCount = 4;
        // Throttle so the download flows gradually and progress reliably crosses the
        // stopPosition threshold before any transient burst error can occur under CI load.
        Config.MaximumBytesPerSecond = 1024 * 1024; // 1MB/s
        var progressPercentage = 0.0;
        var stopPosition = 1;
        var ct = new CancellationTokenSource();

        // act
        Downloader.ChunkDownloadProgressChanged += async (_, _) => {
            // Keep the peak atomically — see RecordPeak.
            double percent = ReceivedPercent(Downloader);
            RecordPeak(ref progressPercentage, percent);
            if (!ct.IsCancellationRequested && percent > stopPosition)
            {
                await ct.CancelAsync();
            }
        };

        await Downloader.DownloadFileTaskAsync(Url, FilePath, ct.Token);

        // assert
        Assert.True(Downloader.IsCancelled);
        Assert.True(progressPercentage >= stopPosition);
        Assert.False(File.Exists(FilePath));
        Assert.True(Downloader.Package.SaveProgress < 100.0);
        Assert.False(Downloader.Package.IsSaveComplete);
        Assert.False(Downloader.Package.IsSaving);
        Assert.Equal(DownloadStatus.Stopped, Downloader.Package.Status);
        Assert.Equal(FileSize, Downloader.Package.TotalFileSize);
        Assert.InRange(progressPercentage, 1, 99);
    }

    // Regression test for issue #225: pre-cancelled token must yield Stopped, not Failed.
    [Fact(Timeout = 10_000)]
    public async Task PreCancelledTokenYieldsStoppedStatusTest()
    {
        // arrange
        var completedArgs = (AsyncCompletedEventArgs)null;
        Downloader.DownloadFileCompleted += (_, e) => completedArgs = e;

        using var ct = new CancellationTokenSource();
        await ct.CancelAsync(); // cancel before download even starts

        // act
        await Downloader.DownloadFileTaskAsync(Url, FilePath, ct.Token);

        // assert — must be Stopped, never Failed (issue #225).
        // Note: completedArgs.Error may contain a TaskCanceledException; that is acceptable
        // because Cancelled=true indicates the operation was stopped by user request.
        Assert.True(Downloader.IsCancelled);
        Assert.NotNull(completedArgs);
        Assert.True(completedArgs.Cancelled);
        Assert.Equal(DownloadStatus.Stopped, Downloader.Package.Status);
        Assert.False(File.Exists(FilePath));
    }

    // Regression test for issue #225: token cancelled during initial HTTP probe must yield
    // Stopped, not Failed — even when the underlying exception is a network/SSL error.
    [Fact(Timeout = 10_000)]
    public async Task CancellationDuringInitialConnectionYieldsStoppedStatusTest()
    {
        // arrange
        FileSize = 1024 * 1024; // 1MB — large enough that the initial probe takes a moment
        Url = DummyFileHelper.GetFileWithNameUrl(Filename, FileSize);
        var completedArgs = (AsyncCompletedEventArgs)null;
        Downloader.DownloadFileCompleted += (_, e) => completedArgs = e;

        using var ct = new CancellationTokenSource();

        // Cancel almost immediately — before any DownloadProgressChanged fires,
        // while DownloadService is still inside GetFileSizeAsync / FetchResponseHeaders.
        var downloadTask = Downloader.DownloadFileTaskAsync(Url, FilePath, ct.Token);
        await ct.CancelAsync();

        await downloadTask;

        // assert — must be Stopped regardless of whether a network exception was thrown
        Assert.True(Downloader.IsCancelled);
        Assert.NotNull(completedArgs);
        Assert.True(completedArgs.Cancelled);
        Assert.Equal(DownloadStatus.Stopped, Downloader.Package.Status);
        Assert.False(File.Exists(FilePath));
    }

    // Regression test for issue #230: when the server omits Content-Length the total size is
    // unknown, so DownloadProgressChanged must keep TotalBytesToReceive at 0 and ProgressPercentage
    // at 0 during the transfer — instead of falsely jumping to 100% after the first received chunk.
    // The real size is only resolved once the whole body has been received.
    [Fact(Timeout = 30_000)]
    public async Task UnknownSizeDownloadKeepsProgressAtZeroUntilCompletedTest()
    {
        // arrange — this endpoint streams the body without a Content-Length header
        int size = 16 * 1024; // spans several buffer reads → multiple progress events
        Url = DummyFileHelper.GetFileWithoutHeaderUrl(Filename, size);
        bool sawNonZeroTotalOrProgress = false;
        long maxReceivedDuringTransfer = 0;
        int eventCount = 0;
        Downloader.DownloadProgressChanged += (_, e) => {
            eventCount++;
            // While the size is unknown, the total and the percentage stay 0. An update can arrive after the
            // download, when the size is known (issue #256): then its total must be the real size.
            bool wrong = e.TotalBytesToReceive == 0 ? e.ProgressPercentage != 0d : e.TotalBytesToReceive != size;
            if (wrong)
                sawNonZeroTotalOrProgress = true;
            maxReceivedDuringTransfer = Math.Max(maxReceivedDuringTransfer, e.ReceivedBytesSize);
        };

        // act
        await using Stream stream = await Downloader.DownloadFileTaskAsync(Url);
        await WaitForProgressEvents(Downloader);

        // assert
        Assert.True(eventCount > 0);
        // While the size is unknown, total stays 0 and progress never falsely reports 100%.
        Assert.False(sawNonZeroTotalOrProgress,
            "Progress must remain 0 while the total file size is unknown (issue #230)");
        // ...yet bytes were genuinely flowing through those events.
        Assert.True(maxReceivedDuringTransfer > 0);
        // The download still completes and the final size is resolved from the received bytes.
        Assert.Equal(DownloadStatus.Completed, Downloader.Package.Status);
        Assert.Equal(size, Downloader.Package.TotalFileSize);
        Assert.True(DummyData.GenerateOrderedBytes(size).AreEqual(stream));
    }

    // Regression test for issue #231: when the server ends the body before delivering the whole
    // advertised size (premature EOF with no transport error), the download must surface a failure
    // instead of silently "finishing" and leaving an unfinished .download file with no error.
    [Fact(Timeout = 30_000)]
    public async Task IncompleteChunkOnPrematureEndIsReportedAsFailureTest()
    {
        // arrange — the server advertises `size` on the range probe but the body GET delivers only
        // `actualSize` bytes and closes cleanly, leaving the chunk incomplete without any HTTP error.
        const int size = 16 * 1024;
        const int actualSize = 8 * 1024;
        Url = DummyFileHelper.GetTruncatedFileUrl(Filename, size, actualSize);
        Config.ChunkCount = 1;
        Config.MaxTryAgainOnFailure = 0; // deterministic: fail immediately instead of resuming
        AsyncCompletedEventArgs completedArgs = null;
        Downloader.DownloadFileCompleted += (_, e) => completedArgs = e;

        // act
        await Downloader.DownloadFileTaskAsync(Url, FilePath);

        // assert — the premature end must be reported, not silently treated as success (issue #231).
        Assert.NotNull(completedArgs);
        Assert.IsType<IncompleteDownloadException>(completedArgs.Error);
        Assert.Equal(DownloadStatus.Failed, Downloader.Package.Status);
        Assert.False(Downloader.Package.IsSaveComplete);
        // The unfinished download must never be promoted to its final name.
        Assert.False(File.Exists(FilePath));
    }

    /// <summary>
    /// Keeps the highest progress seen so far, safely across the chunk threads that raise the
    /// event concurrently. A plain <c>peak = Math.Max(peak, value)</c> is a read-modify-write:
    /// two chunks can read the same old value and the larger write is lost, which is how
    /// <see cref="TestStopDownloadWithCancellationToken"/> could cancel at over 10% and then
    /// assert against a recorded peak below it (seen on net11.0 CI).
    /// </summary>
    private static void RecordPeak(ref double peak, double value)
    {
        double current = Volatile.Read(ref peak);
        while (value > current)
        {
            double previous = Interlocked.CompareExchange(ref peak, value, current);
            if (previous.Equals(current))
                return;

            current = previous;
        }
    }
}