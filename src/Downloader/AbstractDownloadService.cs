using Downloader.Serializer;
using Microsoft.Extensions.Logging;
using System.ComponentModel;
using System.Diagnostics;

namespace Downloader;

/// <summary>
/// Abstract base class for download services implementing <see cref="IDownloadService"/> and <see cref="IDisposable"/>.
/// </summary>
public abstract class AbstractDownloadService : IDownloadService, IDisposable, IAsyncDisposable
{
    private long _lastPackageUpdateTick = 0;
    private static readonly long OneSecondTicks = Stopwatch.Frequency; // ticks per second

    /// <summary>
    /// Logger instance for logging messages.
    /// </summary>
    protected ILogger Logger;

    /// <summary>
    /// Semaphore to control parallel downloads.
    /// </summary>
    protected SemaphoreSlim ParallelSemaphore;

    /// <summary>
    /// Semaphore to ensure single instance operations.
    /// </summary>
    protected readonly SemaphoreSlim SingleInstanceSemaphore = new(1, 1);

    /// <summary>
    /// Global cancellation token source for managing download cancellation.
    /// </summary>
    protected CancellationTokenSource GlobalCancellationTokenSource;

    /// <summary>
    /// The original cancellation token provided by the caller. Checked directly because
    /// CancelAsync() sets IsCancellationRequested synchronously but propagates to linked
    /// sources (GlobalCancellationTokenSource) only via async callbacks.
    /// </summary>
    private CancellationToken _userCancellationToken;

    /// <summary>
    /// Task completion source for managing asynchronous operations.
    /// </summary>
    private TaskCompletionSource<AsyncCompletedEventArgs> _taskCompletion;

    /// <summary>
    /// Pause token source for managing download pausing.
    /// </summary>
    protected readonly PauseTokenSource PauseTokenSource;

    /// <summary>
    /// Chunk hub for managing download chunks.
    /// </summary>
    protected ChunkHub ChunkHub;

    /// <summary>
    /// List of request instances for download operations.
    /// </summary>
    protected List<Request> RequestInstances;

    /// <summary>
    /// Bandwidth tracker for download speed calculations.
    /// </summary>
    private readonly Bandwidth _bandwidth;

    /// <summary>
    /// Raises <see cref="DownloadProgressChanged"/> one call at a time, for the bytes the storage has written.
    /// </summary>
    private readonly ProgressOutbox _progress;

    /// <summary>
    /// Configuration options for the download service.
    /// </summary>
    protected DownloadConfiguration Options { get; set; }

    /// <summary>
    /// The chunk and range values this download really uses (the caller's <see cref="Options"/> stay as given).
    /// </summary>
    internal DownloadPlan Plan { get; private set; }

    /// <summary>
    /// Expose the Downloader inner binary serializer which is used to keep Package data at end of downloading file.
    /// You can use this serializer to serialize Package at another place.
    /// </summary>
    public IBinarySerializer Serializer { get; protected set; } = new JsonBinarySerializer();

    /// <summary>
    /// Indicates whether the download service is currently busy.
    /// </summary>
    public bool IsBusy => Status == DownloadStatus.Running;

    /// <summary>
    /// Indicates whether the download operation has been canceled.
    /// </summary>
    public bool IsCancelled => GlobalCancellationTokenSource?.IsCancellationRequested == true ||
                               _userCancellationToken.IsCancellationRequested;

    /// <summary>
    /// Indicates whether the download operation is paused.
    /// </summary>
    public bool IsPaused => PauseTokenSource.IsPaused;

    /// <summary>
    /// The download package containing the necessary information for the download.
    /// </summary>
    public DownloadPackage Package { get; private set; }

    /// <summary>
    /// Get the current status of the download operation.
    /// </summary>
    public DownloadStatus Status => Package?.Status ?? DownloadStatus.None;

    /// <summary>
    /// The Socket client for the download service.
    /// </summary>
    protected SocketClient Client { get; private set; }

    /// <summary>
    /// Event triggered when the download file operation is completed.
    /// </summary>
    public event EventHandler<AsyncCompletedEventArgs> DownloadFileCompleted;

    /// <summary>
    /// Event triggered when the download progress changes. It is raised one call at a time and in order,
    /// and the download never waits for it (see <see cref="IDownloadService.DownloadProgressChanged"/>).
    /// </summary>
    public event EventHandler<DownloadProgressChangedEventArgs> DownloadProgressChanged;

    /// <summary>
    /// Event triggered when the progress of a chunk download changes.
    /// </summary>
    public event EventHandler<DownloadProgressChangedEventArgs> ChunkDownloadProgressChanged;

    /// <summary>
    /// Event triggered when the download operation starts.
    /// </summary>
    public event EventHandler<DownloadStartedEventArgs> DownloadStarted;

    /// <summary>
    /// Initializes a new instance of the <see cref="AbstractDownloadService"/> class with the specified options.
    /// </summary>
    /// <param name="options">The configuration options for the download service.</param>
    protected AbstractDownloadService(DownloadConfiguration options)
    {
        PauseTokenSource = new PauseTokenSource();
        _bandwidth = new Bandwidth();
        _progress = new ProgressOutbox(RaiseDownloadProgressChanged, () => DownloadProgressChanged is not null);
        Options = options ?? new DownloadConfiguration();
        Package = new DownloadPackage();
    }

    /// <summary>
    /// Downloads a file asynchronously using the specified <paramref name="package"/> and optional <paramref name="cancellationToken"/>.
    /// </summary>
    /// <param name="package">The download package containing the necessary information for the download.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the download.</param>
    /// <returns>A task that represents the asynchronous download operation. The task result contains the downloaded stream.</returns>
    public Task<Stream> DownloadFileTaskAsync(DownloadPackage package, CancellationToken cancellationToken = default)
    {
        return DownloadFileTaskAsync(package, package.Urls, cancellationToken);
    }

    /// <summary>
    /// Downloads a file asynchronously using the specified <paramref name="package"/> and <paramref name="address"/>, with an optional <paramref name="cancellationToken"/>.
    /// </summary>
    /// <param name="package">The download package containing the necessary information for the download.</param>
    /// <param name="address">The URL address of the file to download.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the download.</param>
    /// <returns>A task that represents the asynchronous download operation. The task result contains the downloaded stream.</returns>
    public Task<Stream> DownloadFileTaskAsync(DownloadPackage package, string address,
        CancellationToken cancellationToken = default)
    {
        return DownloadFileTaskAsync(package, [address], cancellationToken);
    }

    /// <summary>
    /// Downloads a file asynchronously using the specified <paramref name="package"/> and <paramref name="urls"/>, with an optional <paramref name="cancellationToken"/>.
    /// </summary>
    /// <param name="package">The download package containing the necessary information for the download.</param>
    /// <param name="urls">The array of URL addresses of the file to download.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the download.</param>
    /// <returns>A task that represents the asynchronous download operation. The task result contains the downloaded stream.</returns>
    public virtual async Task<Stream> DownloadFileTaskAsync(DownloadPackage package, string[] urls,
        CancellationToken cancellationToken = default)
    {
        Package = package;
        await InitialDownloader(cancellationToken, urls).ConfigureAwait(false);
        return await StartDownload(false).ConfigureAwait(false);
    }

    /// <summary>
    /// Downloads a file asynchronously using the specified <paramref name="address"/> and optional <paramref name="cancellationToken"/>.
    /// </summary>
    /// <param name="address">The URL address of the file to download.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the download.</param>
    /// <returns>A task that represents the asynchronous download operation. The task result contains the downloaded stream.</returns>
    public Task<Stream> DownloadFileTaskAsync(string address, CancellationToken cancellationToken = default)
    {
        return DownloadFileTaskAsync([address], cancellationToken);
    }

    /// <summary>
    /// Downloads a file asynchronously using the specified <paramref name="urls"/> and optional <paramref name="cancellationToken"/>.
    /// </summary>
    /// <param name="urls">The array of URL addresses of the file to download.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the download.</param>
    /// <returns>A task that represents the asynchronous download operation. The task result contains the downloaded stream.</returns>
    public virtual async Task<Stream> DownloadFileTaskAsync(string[] urls,
        CancellationToken cancellationToken = default)
    {
        await InitialDownloader(cancellationToken, urls).ConfigureAwait(false);
        return await StartDownload().ConfigureAwait(false);
    }

    /// <summary>
    /// Downloads a file asynchronously using the specified <paramref name="address"/> and saves it to the specified <paramref name="fileName"/>, with an optional <paramref name="cancellationToken"/>.
    /// </summary>
    /// <param name="address">The URL address of the file to download.</param>
    /// <param name="fileName">The name of the file to save the download as.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the download.</param>
    /// <returns>A task that represents the asynchronous download operation.</returns>
    public Task DownloadFileTaskAsync(string address, string fileName, CancellationToken cancellationToken = default)
    {
        return DownloadFileTaskAsync([address], fileName, cancellationToken);
    }

    /// <summary>
    /// Downloads a file asynchronously using the specified <paramref name="urls"/> and saves it to the specified <paramref name="fileName"/>, with an optional <paramref name="cancellationToken"/>.
    /// </summary>
    /// <param name="urls">The array of URL addresses of the file to download.</param>
    /// <param name="fileName">The name of the file to save the download as.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the download.</param>
    /// <returns>A task that represents the asynchronous download operation.</returns>
    public virtual async Task DownloadFileTaskAsync(string[] urls, string fileName,
        CancellationToken cancellationToken = default)
    {
        await InitialDownloader(cancellationToken, urls).ConfigureAwait(false);
        await StartDownload(true, fileName).ConfigureAwait(false);
    }

    /// <summary>
    /// Downloads a file asynchronously using the specified <paramref name="address"/> and saves it to the specified <paramref name="folder"/>, with an optional <paramref name="cancellationToken"/>.
    /// </summary>
    /// <param name="address">The URL address of the file to download.</param>
    /// <param name="folder">The directory to save the downloaded file in.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the download.</param>
    /// <returns>A task that represents the asynchronous download operation.</returns>
    public Task DownloadFileTaskAsync(string address, DirectoryInfo folder,
        CancellationToken cancellationToken = default)
    {
        return DownloadFileTaskAsync([address], folder, cancellationToken);
    }

    /// <summary>
    /// Downloads a file asynchronously using the specified <paramref name="urls"/> and saves it to the specified <paramref name="folder"/>, with an optional <paramref name="cancellationToken"/>.
    /// </summary>
    /// <param name="urls">The array of URL addresses of the file to download.</param>
    /// <param name="folder">The directory to save the downloaded file in.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the download.</param>
    /// <returns>A task that represents the asynchronous download operation.</returns>
    public virtual async Task DownloadFileTaskAsync(string[] urls, DirectoryInfo folder,
        CancellationToken cancellationToken = default)
    {
        await InitialDownloader(cancellationToken, urls).ConfigureAwait(false);
        string name = await Client.SetRequestFileNameAsync(RequestInstances.First(), cancellationToken).ConfigureAwait(false);
        string filename = Path.GetFullPath(Path.Combine(folder.FullName, name));
        string folderPath = Path.TrimEndingDirectorySeparator(folder.FullName) + Path.DirectorySeparatorChar;
        if (!filename.StartsWith(folderPath, StringComparison.Ordinal))
            throw new InvalidOperationException($"The file name `{name}` points outside the folder `{folder.FullName}`.");

        await StartDownload(true, filename).ConfigureAwait(false);
    }

    /// <summary>
    /// Resolves a remote file's metadata (name, size, range support, final address) without
    /// starting a download, using this service's <see cref="Options"/> for the probe. Runs on a
    /// throwaway client, so it never disturbs a download in progress on this service.
    /// </summary>
    /// <param name="address">The download URL to probe.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the probe.</param>
    /// <returns>A task whose result describes the remote file.</returns>
    public Task<RemoteFileInfo> GetFileInfoAsync(string address, CancellationToken cancellationToken = default)
    {
        return RemoteFileResolver.GetFileInfoAsync(address, Options, cancellationToken);
    }

    /// <summary>
    /// Cancels the current download operation.
    /// </summary>
    public void CancelAsync()
    {
        // Cancel(false): run every registered cancellation callback even if one throws,
        // instead of aborting the rest on the first exception (Cancel(true)).
        GlobalCancellationTokenSource?.Cancel(false);
        // Let paused chunks see the cancel. The status is not changed here: the download sets it when it ends.
        PauseTokenSource.Resume();
    }

    /// <summary>
    /// Cancels the current download operation asynchronously.
    /// </summary>
    /// <returns>A task that represents the asynchronous cancellation operation.</returns>
    public async Task CancelTaskAsync()
    {
        CancelAsync();
        if (_taskCompletion != null)
            await _taskCompletion.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// Resumes the paused download operation.
    /// </summary>
    public virtual void Resume()
    {
        if (!IsFinished) // a finished download keeps its status
            Package.SetState(DownloadStatus.Running);

        // Always: the download may have finished after Pause(), and IsPaused must not stay true.
        PauseTokenSource.Resume();
    }

    /// <summary>
    /// Pauses the current download operation.
    /// </summary>
    public virtual void Pause()
    {
        if (IsFinished)
            return; // a finished download keeps its status

        PauseTokenSource.Pause();
        Package.SetState(DownloadStatus.Paused);
    }

    // Only a FINISHED download ignores Pause/Resume. A download that is still starting (None/Created,
    // for example while the server is asked for the size) must take a pause, or the pause is lost.
    private bool IsFinished => Status is DownloadStatus.Completed or DownloadStatus.Failed or DownloadStatus.Stopped;

    /// <summary>
    /// Clears the current download operation, including cancellation and disposal of resources.
    /// </summary>
    /// <returns>A task that represents the asynchronous clear operation.</returns>
    public virtual async Task Clear()
    {
        bool hasSemaphore = false;
        try
        {
            // Created too: the first header probe runs in that state, and StartDownload holds the
            // semaphore until the download ends.
            if (Status is DownloadStatus.Created || IsBusy || IsPaused)
                await CancelTaskAsync().ConfigureAwait(false);

            await SingleInstanceSemaphore.WaitAsync().ConfigureAwait(false);
            hasSemaphore = true;

            ParallelSemaphore?.Dispose();
            GlobalCancellationTokenSource?.Dispose();
            _bandwidth.Reset();
            RequestInstances = null;
            Client?.Dispose();

            if (_taskCompletion != null)
            {
                if (!_taskCompletion.Task.IsCompleted)
                    _taskCompletion.TrySetCanceled();

                _taskCompletion = null;
            }
            // Note: don't clear package from `DownloadService.Dispose()`.
            // Because maybe it will be used at another time.
        }
        finally
        {
            if (hasSemaphore)
                SingleInstanceSemaphore.Release();
        }
    }

    /// <summary>
    /// Initializes the downloader with the specified <paramref name="cancellationToken"/> and <paramref name="addresses"/>.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the download.</param>
    /// <param name="addresses">The array of URL addresses of the file to download.</param>
    /// <returns>A task that represents the asynchronous initialization operation.</returns>
    private async Task InitialDownloader(CancellationToken cancellationToken,
        params string[] addresses)
    {
        await Clear().ConfigureAwait(false);
        Package.SetState(DownloadStatus.Created);
        _userCancellationToken = cancellationToken;
        GlobalCancellationTokenSource = cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : new CancellationTokenSource();
        // RunContinuationsAsynchronously: a CancelTaskAsync() caller must not resume on the download thread.
        _taskCompletion = new TaskCompletionSource<AsyncCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Client = new SocketClient(Options);
            RequestInstances = addresses.Select(url => new Request(url, Options.RequestConfiguration)).ToList();
            Package.Urls = RequestInstances.Select(req => req.Address.OriginalString).ToArray();
            Plan = DownloadPlan.From(Options);
            ChunkHub = new ChunkHub(Options, Plan);
            ParallelSemaphore = new SemaphoreSlim(Plan.ParallelCount, Plan.ParallelCount);
        }
        catch (Exception exp)
        {
            // The download never started (a bad header, or a client factory that throws). The caller
            // gets the exception, but the status must leave Created and the completion task must end:
            // else Clear(), Dispose() and the next download wait for ever for a download that never runs.
            Package.SetState(DownloadStatus.Failed);
            _taskCompletion.TrySetResult(new AsyncCompletedEventArgs(exp, false, Package));
            throw;
        }
    }

    /// <summary>
    /// Recreates <see cref="GlobalCancellationTokenSource"/> (re-linked to the original caller's
    /// cancellation token) after it has been cancelled, so the download can make a fresh attempt —
    /// for example the single-connection fallback after a failed parallel attempt (issue #231).
    /// </summary>
    protected void RenewGlobalCancellationTokenSource()
    {
        GlobalCancellationTokenSource?.Dispose();
        GlobalCancellationTokenSource = _userCancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(_userCancellationToken)
            : new CancellationTokenSource();
    }

    /// <summary>
    /// Starts the download operation.
    /// </summary>
    /// <returns>A task that represents the asynchronous download operation. The task result contains the downloaded stream.</returns>
    protected abstract Task<Stream> StartDownload(bool forceBuildStorage = true, string filename = null);

    /// <summary>
    /// Raises the <see cref="DownloadStarted"/> event.
    /// </summary>
    /// <param name="e">The event arguments for the download started event.</param>
    protected void OnDownloadStarted(DownloadStartedEventArgs e)
    {
        Package.SetState(DownloadStatus.Running);
        DownloadStarted?.Invoke(this, e);
    }

    /// <summary>
    /// Raises the <see cref="DownloadFileCompleted"/> event.
    /// </summary>
    /// <param name="e">The event arguments for the download file completed event.</param>
    protected void OnDownloadFileCompleted(AsyncCompletedEventArgs e)
    {
        // Clear() (i.e. Dispose) nulls _taskCompletion, and a consumer that releases its engine as
        // soon as a download ends can run that concurrently with this very signal. Telling the
        // caller the download is over must never depend on that field still being there — throwing
        // here swallowed the completion event entirely.
        _taskCompletion?.TrySetResult(e);
        DownloadFileCompleted?.Invoke(this, e);
    }

    /// <summary>
    /// Raises the <see cref="ChunkDownloadProgressChanged"/> event. It runs on the chunk's own thread, so the
    /// chunk events of a parallel download can run at the same time. <see cref="DownloadProgressChanged"/>
    /// is raised by the storage writer instead (see <see cref="OnDataWritten"/>).
    /// </summary>
    /// <param name="e">The event arguments for the chunk progress changed event.</param>
    private void RaiseProgressChangedEvents(DownloadProgressChangedEventArgs e)
    {
        // Only grow a *known* total size when the server under-reported Content-Length.
        // When the size is unknown (server omitted Content-Length, TotalFileSize == 0),
        // keep it at 0 so ProgressPercentage stays 0 instead of falsely reporting 100%
        // after the first received chunk (issue #230).
        if (Package.TotalFileSize > 0 && e.ReceivedBytesSize > Package.TotalFileSize)
            Package.TotalFileSize = e.ReceivedBytesSize;
        Options.ActiveChunks = CountActiveChunks();
        e.ActiveChunks = Options.ActiveChunks;
        ChunkDownloadProgressChanged?.Invoke(this, e);
    }

    /// <summary>
    /// Connects the storage writer to <see cref="DownloadProgressChanged"/> for a download run.
    /// Call it after the storage and the chunks are ready, before any chunk starts.
    /// </summary>
    /// <param name="newFile">True for a new file, false for a resume of the same file.</param>
    private protected void StartProgress(bool newFile)
    {
        Package.Storage.DataWritten = OnDataWritten;
        _progress.Start(Package.ReceivedBytesSize, Plan.LiveStreaming, Options.MaximumMemoryBufferBytes, newFile);
    }

    /// <summary>
    /// The pause token a live-streaming chunk waits on while the handler is behind.
    /// </summary>
    private protected PauseToken StreamRoom => _progress.StreamRoom;

    /// <summary>
    /// True when every <see cref="DownloadProgressChanged"/> update so far has been raised.
    /// </summary>
    internal bool IsProgressDelivered => _progress.IsIdle;

    /// <summary>
    /// Runs on the storage writer thread after it wrote a data block. Never waits for the handler.
    /// </summary>
    private void OnDataWritten(int length, Memory<byte> liveData)
    {
        // Save the progress first, so an event never reports more than the package has saved.
        long total = Package.TotalFileSize;
        Package.SaveProgress = total == 0 ? 0 : (_progress.Written + length) * 100.0 / total;
        _progress.OnWritten(length, liveData);
    }

    /// <summary>
    /// Raises <see cref="DownloadProgressChanged"/>. Only the one deliverer of <see cref="_progress"/> calls
    /// it, so the calls never overlap and come in order (issue #256).
    /// </summary>
    private void RaiseDownloadProgressChanged(long progressedBytes, long receivedBytes, Memory<byte> liveData)
    {
        _bandwidth.CalculateSpeed(progressedBytes);
        DownloadProgressChangedEventArgs e = new(nameof(DownloadService)) {
            TotalBytesToReceive = Package.TotalFileSize,
            ReceivedBytesSize = receivedBytes,
            BytesPerSecondSpeed = _bandwidth.Speed,
            AverageBytesPerSecondSpeed = _bandwidth.AverageSpeed,
            ProgressedByteSize = progressedBytes,
            ReceivedBytes = liveData,
            ActiveChunks = Options.ActiveChunks
        };

        try
        {
            DownloadProgressChanged?.Invoke(this, e);
        }
        catch (Exception ex)
        {
            // The handler runs on a thread-pool thread: an exception left here would end the process.
            Logger?.LogError(ex, "A DownloadProgressChanged handler threw: {ErrorMessage}", ex.Message);
        }
    }

    /// <summary>
    /// How many chunks are downloading right now. Reached from the same late progress event as
    /// <see cref="UpdatePackage"/>, so it must survive a semaphore that <see cref="Clear"/> has
    /// already disposed: a torn-down download reports no active chunks rather than throwing into
    /// the chunk that asked.
    /// </summary>
    private int CountActiveChunks()
    {
        SemaphoreSlim semaphore = ParallelSemaphore;
        if (semaphore is null)
            return 0;

        try
        {
            return Plan.ParallelCount - semaphore.CurrentCount;
        }
        catch (ObjectDisposedException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Handles a chunk's progress: raises <see cref="ChunkDownloadProgressChanged"/> and saves the resume metadata.
    /// </summary>
    /// <param name="sender">The sender of the event.</param>
    /// <param name="e">The event arguments for the download progress changed event.</param>
    protected void OnChunkDownloadProgressChanged(object sender, DownloadProgressChangedEventArgs e)
    {
        RaiseProgressChangedEvents(e);
        UpdatePackage(e);
    }

    private void UpdatePackage(DownloadProgressChangedEventArgs e)
    {
        if (Options.EnableAutoResumeDownload && Package.IsFileStream &&
            Package.IsSupportDownloadInRange && e.ProgressPercentage < 100)
        {
            long now = Stopwatch.GetTimestamp();
            long last = Interlocked.Read(ref _lastPackageUpdateTick);

            // Check if >= 1 second has passed AND atomically claim this update
            if (now - last >= OneSecondTicks &&
                Interlocked.CompareExchange(ref _lastPackageUpdateTick, now, last) == last)
            {
                // Read the storage ONCE, and only write through a storage that is still open.
                // A chunk can still be inside its read loop and raise a progress event after a Stop,
                // while StartDownload has already run the terminal path, which closes the storage and
                // sets Package.Storage to null. Writing
                // through the property here threw a NullReferenceException out of the abandoned chunk
                // — surfacing to the consumer as a failed download that had in fact finished.
                // Resume metadata for a download that is over is worthless, so skip it instead.
                ConcurrentStream storage = Package.Storage;
                if (storage is null || storage.IsDisposed)
                    return;

                PackageInfo resumeMetadata = Package.CreateResumeMetadataSnapshot();
                byte[] pack = ResumeMetadata.Pack(Serializer.Serialize(resumeMetadata));
                try
                {
                    storage.Write(Package.TotalFileSize, pack, pack.Length, false);
                }
                catch (ObjectDisposedException)
                {
                    // The storage was torn down between the check above and this write. The metadata
                    // is a best-effort resume aid — never a reason to fail the download itself.
                }
            }
        }
    }

    /// <summary>
    /// Adds a logger to the download service.
    /// </summary>
    /// <param name="logger">The logger instance to add.</param>
    public void AddLogger(ILogger logger)
    {
        Logger = logger;
    }

    /// <summary>
    /// Disposes of the download service, including clearing the current download operation.
    /// </summary>
    public void Dispose()
    {
        Clear().Wait();
        _progress.DropUndelivered();
    }

    /// <summary>
    /// Disposes asynchronously of the download service, including clearing the current download operation.
    /// </summary>
    public virtual async ValueTask DisposeAsync()
    {
        await Clear().ConfigureAwait(false);
        _progress.DropUndelivered();
    }
}