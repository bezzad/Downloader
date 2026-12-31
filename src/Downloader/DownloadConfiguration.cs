using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Downloader;

/// <summary>
/// Represents the configuration settings for a download operation.
/// </summary>
public class DownloadConfiguration : ICloneable, INotifyPropertyChanged
{
    /// <summary>
    /// To bind view models to fire changes in MVVM pattern
    /// </summary>
    public event PropertyChangedEventHandler PropertyChanged = delegate { };

    /// <summary>
    /// Notify every change of configuration properties
    /// </summary>
    private void OnPropertyChanged<T>(ref T field, T newValue, [CallerMemberName] string name = null)
    {
        if (field.Equals(newValue))
            return;

        field = newValue;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    // Issue #247: the properties set through SetShared are read by the chunk/throttle loops on download
    // threads while another thread (the caller's UI, or another chunk) may change them, so their field
    // accesses are atomic and visible across threads. The value is swapped atomically, so concurrent
    // writers raise exactly one PropertyChanged per actual change.
    private void SetShared(ref int field, int newValue, [CallerMemberName] string name = null)
    {
        if (Interlocked.Exchange(ref field, newValue) != newValue)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private void SetShared(ref long field, long newValue, [CallerMemberName] string name = null)
    {
        if (Interlocked.Exchange(ref field, newValue) != newValue)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// Gets the number of active chunks.
    /// </summary>
    public int ActiveChunks
    {
        get => Volatile.Read(ref field);
        internal set => SetShared(ref field, value);
    } = 1;

    private int _bufferBlockSize = 32 * 1024;

    /// <summary>
    /// Maximum bytes requested per network read, from 1 to 1,048,576 (default 32,768).
    /// The per-chunk speed limit caps the request, with a minimum of one byte. Reads can return fewer bytes.
    /// Larger values can reduce progress event frequency and increase memory per queued block.
    /// </summary>
    public int BufferBlockSize
    {
        get => GetReadSettings().Size;
        set
        {
            if (value is < 1 or > 1048576) // 1MB = 1024 * 1024 bytes
                throw new ArgumentOutOfRangeException(nameof(BufferBlockSize),
                    "Buffer block size must be between 1 byte and 1024KB");
            SetShared(ref _bufferBlockSize, value);
        }
    }

    // Use the same cap for sizing and pacing even if the caller changes it during a read.
    internal (int Size, double Limit) GetReadSettings()
    {
        long limit = MaximumBytesPerSecond;
        int size = Volatile.Read(ref _bufferBlockSize);
        if (limit == ThrottledStream.Infinite)
            return (size, limit);

        // A fractional share still has to read one byte, then pay for it at the real rate.
        double share = (double)limit / SpeedDivisor;
        return ((int)Math.Clamp(share, 1, size), share);
    }

    /// <summary>
    /// Gets or sets a value indicating whether to check the disk available size for the download file before starting the download.
    /// </summary>
    public bool CheckDiskSizeBeforeDownload
    {
        get;
        set => OnPropertyChanged(ref field, value);
    } = true;

    /// <summary>
    /// Gets or sets the file chunking parts count.
    /// </summary>
    public int ChunkCount
    {
        get;
        set
        {
            if (value < 1)
                throw new ArgumentOutOfRangeException(nameof(ChunkCount), "Chunk count must be greater than 0");
            OnPropertyChanged(ref field, Math.Max(1, value));
        }
    } = 1;

    /// <summary>
    /// Gets or sets the maximum bytes per second that can be transferred through the base stream.
    /// A value of 0 (or less) means unlimited; the getter then returns <see cref="long.MaxValue"/>.
    /// It is safe to change from any thread while a download is running; the new limit applies to the
    /// chunks that are downloading.
    /// </summary>
    public long MaximumBytesPerSecond
    {
        get => Interlocked.Read(ref field);
        set
        {
            if (value < 0)
                value = 0;
            SetShared(ref field, value <= 0 ? long.MaxValue : value);
        }
    } = ThrottledStream.Infinite;

    /// <summary>
    /// Gets the maximum bytes per second that can be transferred through the base stream at each chunk downloader.
    /// This property is read-only.
    /// </summary>
    public long MaximumSpeedPerChunk => MaximumBytesPerSecond / SpeedDivisor;

    private int SpeedDivisor => Math.Max(Math.Min(Math.Min(ChunkCount, ParallelCount), ActiveChunks), 1);

    /// <summary>
    /// Gets or sets the maximum number of times to try again to download each chunk on failure.
    /// The default value is <see cref="int.MaxValue"/>, which means retry without a limit.
    /// </summary>
    public int MaxTryAgainOnFailure
    {
        get;
        set => OnPropertyChanged(ref field, value);
    } = int.MaxValue;

    /// <summary>
    /// Gets or sets a value indicating whether to download file chunks in parallel or serially.
    /// </summary>
    public bool ParallelDownload
    {
        get;
        set => OnPropertyChanged(ref field, value);
    }

    /// <summary>
    /// Gets or sets the count of chunks to download in parallel.
    /// If ParallelCount is less than or equal to 0, then ParallelCount is equal to ChunkCount.
    /// </summary>
    public int ParallelCount
    {
        get => field <= 0 ? ChunkCount : field;
        set => OnPropertyChanged(ref field, value);
    }

    /// <summary>
    /// Gets or sets a value indicating whether to download a range of bytes.
    /// </summary>
    public bool RangeDownload
    {
        get;
        set => OnPropertyChanged(ref field, value);
    }

    /// <summary>
    /// Gets or sets the first byte index (inclusive) for ranged download. It must be smaller than the file size.
    /// </summary>
    public long RangeLow
    {
        get;
        set => OnPropertyChanged(ref field, value);
    }

    /// <summary>
    /// Gets or sets the last byte index (inclusive) for ranged download. A value past the end of the file
    /// means the last byte. It must not be smaller than <see cref="RangeLow"/>.
    /// </summary>
    public long RangeHigh
    {
        get;
        set
        {
            if (value < 0)
                throw new ArgumentOutOfRangeException(nameof(RangeHigh),
                    "Range high cannot be negative");
            OnPropertyChanged(ref field, value);
        }
    }

    /// <summary>
    /// Gets or sets the custom body of your requests.
    /// </summary>
    public RequestConfiguration RequestConfiguration { get; set; } = new(); // default requests configuration

    /// <summary>
    /// Timeout in milliseconds for one network read. Pauses, storage waits and intentional
    /// bandwidth delays are excluded. The default
    /// is deliberately generous (5 s) because throttled/bursty servers (e.g. video CDNs) routinely
    /// pause more than a second between bursts on a perfectly healthy connection; a too-small value
    /// turns those normal pauses into spurious "timeout" failures.
    /// </summary>
    public int BlockTimeout
    {
        get;
        set
        {
            if (value < 100)
                throw new ArgumentOutOfRangeException(nameof(BlockTimeout),
                    "Timeout must be at least 100 milliseconds");
            OnPropertyChanged(ref field, value);
        }
    } = 5000;

    /// <summary>
    /// Gets or sets the timeout for the HTTPClient in Milliseconds
    /// </summary>
    public int HttpClientTimeout
    {
        get;
        set
        {
            if (value < 1000)
                throw new ArgumentOutOfRangeException(nameof(HttpClientTimeout),
                    "Timeout must be at least 1000 milliseconds");
            OnPropertyChanged(ref field, value);
        }
    } = 100 * 1000;

    /// <summary>
    /// Gets or sets a value indicating whether to clear the package and downloaded data when the download completes with failure.
    /// </summary>
    public bool ClearPackageOnCompletionWithFailure
    {
        get;
        set => OnPropertyChanged(ref field, value);
    }

    /// <summary>
    /// Gets or sets the minimum size of file to enable chunking and multiple part downloading.
    /// </summary>
    public long MinimumSizeOfChunking
    {
        get;
        set => OnPropertyChanged(ref field, value);
    } = 512;

    /// <summary>
    /// Gets or sets the minimum size of a single chunk.
    /// A positive value reduces the initial chunk count when necessary and also allows an idle
    /// parallel worker to split the largest active unfinished tail, provided both resulting tails
    /// remain at least this size. A value of 0 keeps the initial static chunk layout.
    /// Keeps <see cref="ChunkCount"/> as the initial maximum.
    /// Default value is 0.
    /// </summary>
    public long MinimumChunkSize
    {
        get;
        set => OnPropertyChanged(ref field, value);
    }

    /// <summary>
    /// Pauses producers when the write queue reaches this many bytes of buffer capacity,
    /// including unused space in rented arrays and live data copies. Concurrent operations can
    /// exceed this threshold. It excludes in-flight buffers, pool caches and the destination.
    /// The default value is 0, which indicates unlimited buffering.
    /// 
    /// This setting is particularly useful when:
    /// 1. Downloading large files on systems with limited memory
    /// 2. Preventing out-of-memory exceptions during parallel downloads
    /// 3. Optimizing memory usage for long-running download operations
    /// 
    /// Recommended values:
    /// - For systems with 4GB RAM: 256MB (268435456 bytes)
    /// - For systems with 8GB RAM: 512MB (536870912 bytes)
    /// - For systems with 16GB RAM: 1GB (1073741824 bytes)
    /// 
    /// Note: Setting this value too low may impact download performance due to frequent disk I/O operations.
    /// </summary>
    /// <example>
    /// The following example sets the maximum memory buffer to 50 MB:
    /// <code>
    /// MaximumMemoryBufferBytes = 1024 * 1024 * 50
    /// </code>
    /// </example>
    public long MaximumMemoryBufferBytes
    {
        get;
        set
        {
            if (value < 0)
                throw new ArgumentOutOfRangeException(nameof(MaximumMemoryBufferBytes),
                    "Maximum memory buffer bytes cannot be negative");
            OnPropertyChanged(ref field, value);
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether live-streaming is enabled or not. If it's enabled, get the on-demand downloaded data
    /// with ReceivedBytes on the downloadProgressChanged event.
    /// 
    /// Important considerations:
    /// 1. A live-streaming download uses ONE chunk and one connection, so the blocks arrive in file order.
    /// 2. Every block reaches the DownloadProgressChanged handler, in order, one call at a time. The handler must
    ///    take the blocks fast: while the blocks waiting for it pass MaximumMemoryBufferBytes, the download waits.
    ///    With MaximumMemoryBufferBytes = 0 there is no limit, and the waiting blocks can use as much memory as the file.
    /// 3. The DownloadFileCompleted event does not wait for the handler, so the last blocks can arrive after it.
    ///    The last block is the one whose ReceivedBytesSize equals TotalBytesToReceive.
    /// 4. The value is read when a download starts. Changing it while a download runs throws an
    ///    <see cref="InvalidOperationException"/>.
    /// 
    /// Default value is false.
    /// </summary>
    /// <exception cref="InvalidOperationException">The value is changed while a download that uses this configuration runs.</exception>
    public bool EnableLiveStreaming
    {
        // Backed by an int because Interlocked has no bool overload on every target framework.
        get => Volatile.Read(ref _enableLiveStreaming) != 0;
        set
        {
            if (value != EnableLiveStreaming && Volatile.Read(ref _runningDownloads) > 0)
                throw new InvalidOperationException(
                    $"{nameof(EnableLiveStreaming)} cannot change while a download runs. Set it before the download starts.");

            SetShared(ref _enableLiveStreaming, value ? 1 : 0);
        }
    }

    private int _enableLiveStreaming;

    // How many downloads use this configuration right now (one configuration can be shared by several services).
    private int _runningDownloads;

    /// <summary>
    /// Marks the start of a download that uses this configuration.
    /// </summary>
    internal void EnterDownload() => Interlocked.Increment(ref _runningDownloads);

    /// <summary>
    /// Marks the end of a download that uses this configuration.
    /// </summary>
    internal void ExitDownload() => Interlocked.Decrement(ref _runningDownloads);

    /// <summary>
    /// Determine what to do when initializing a download session.
    /// <seealso cref="FileExistPolicy"/>
    /// Default value is Delete. (Preserving older version behavior)
    /// </summary>
    public FileExistPolicy FileExistPolicy { get; set; } = FileExistPolicy.Delete;

    /// <summary>
    /// Resume download from previous position if the file was downloaded before and is continuable.
    /// This option must be enabled during initializing the download session, otherwise the download will start from the beginning of the file.
    /// The download package metadata will be added to end of the file with the extension specified in <see cref="DownloadFileExtension"/> property. 
    /// So, if the file is downloaded before and the metadata is found, the download will resume from previous position.
    /// </summary>
    public bool EnableAutoResumeDownload { get; set; } = false;

    /// <summary>
    /// The extension of in-progress downloading file. Default value is ".download"
    /// </summary>
    public string DownloadFileExtension
    {
        get => field;
        set
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException("DownloadFileExtension cannot be empty");

            OnPropertyChanged(ref field, '.' + value.Replace(" ", "").Trim('.', ',').ToLowerInvariant());
        }
    } = ".download";

    [Obsolete("This option has no affect on downloading and all downloads pre-allocate space before start. Unless, the file hasn't length header from server-side.")]
    public bool ReserveStorageSpaceBeforeStartingDownload { get; set; } = true;

    /// <summary>
    /// Gets or sets a factory delegate that provides a fully custom <see cref="HttpClient"/> instance.
    /// When set, the Downloader bypasses all internal handler and header configuration and uses 
    /// the returned <see cref="HttpClient"/> directly.
    /// This is useful for reusing an <see cref="HttpClient"/> from an <c>IHttpClientFactory</c> or 
    /// any externally managed client with a custom connection pool.
    /// </summary>
    /// <remarks>
    /// <para>
    /// When this property is set, <see cref="CustomHttpMessageHandlerFactory"/> and all 
    /// <see cref="RequestConfiguration"/> handler-level settings are ignored.
    /// The caller is responsible for configuring headers, timeouts, and handler options on the returned client.
    /// </para>
    /// <para>
    /// <b>Ownership:</b> The Downloader does <b>not</b> dispose the returned <see cref="HttpClient"/>.
    /// The caller retains full ownership and is responsible for managing its lifecycle and disposal.
    /// </para>
    /// </remarks>
    public Func<HttpClient> CustomHttpClientFactory { get; set; }

    /// <summary>
    /// Gets or sets a factory delegate that provides a custom <see cref="HttpMessageHandler"/>.
    /// When set, the Downloader uses the returned handler instead of creating a default <see cref="System.Net.Http.SocketsHttpHandler"/>,
    /// but still configures the <see cref="HttpClient"/> default request headers and timeout from the download configuration.
    /// This is useful for wrapping handlers (e.g., adding HTTP caching via a <c>DelegatingHandler</c>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// If <see cref="CustomHttpClientFactory"/> is also set, it takes precedence and this property is ignored.
    /// </para>
    /// <para>
    /// <b>Ownership:</b> The Downloader does <b>not</b> dispose the returned <see cref="HttpMessageHandler"/>.
    /// The caller retains full ownership and is responsible for managing its lifecycle and disposal.
    /// </para>
    /// </remarks>
    public Func<HttpMessageHandler> CustomHttpMessageHandlerFactory { get; set; }

    /// <summary>
    /// Creates a copy of the current object. The <see cref="RequestConfiguration"/> is copied too
    /// (see <see cref="Downloader.RequestConfiguration.Clone"/>), so changing the copy's headers does not
    /// change this configuration.
    /// </summary>
    /// <returns>A copy of the current object.</returns>
    public object Clone()
    {
        DownloadConfiguration copy = (DownloadConfiguration)MemberwiseClone();
        copy._runningDownloads = 0; // no download uses the copy yet
        copy.RequestConfiguration = (RequestConfiguration)RequestConfiguration?.Clone();
        return copy;
    }
}