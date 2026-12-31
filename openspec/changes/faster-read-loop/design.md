## What a read means

`BufferBlockSize` limits the memory passed to a single read. It does not go into a header,
change the HTTP range or tell the peer how much to send. The peer may see different timing
or flow control. [ReadAsync](https://learn.microsoft.com/dotnet/api/system.io.stream.readasync)
can return short. A custom stream can still wait for more data.

- In .NET 10, [HttpClient's HTTP/1.1 connection](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Net.Http/src/System/Net/Http/SocketsHttpHandler/HttpConnection.cs#L1775-L1791)
  returns buffered bytes first, then reads directly into the caller's memory on the
  [Content-Length path](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Net.Http/src/System/Net/Http/SocketsHttpHandler/ContentLengthReadStream.cs#L57-L74).
  Its initial internal buffer is [4 KiB](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Net.Http/src/System/Net/Http/SocketsHttpHandler/HttpConnection.cs#L21-L26).
- [TLS 1.3](https://www.rfc-editor.org/rfc/rfc8446#section-5.1) limits plaintext to 16 KiB per record.
  [SslStream](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Net.Security/src/System/Net/Security/SslStream.IO.cs#L872-L966)
  needs a complete record and can combine buffered records. A slow or stalled record can still time out.
- [HTTP/2](https://www.rfc-editor.org/rfc/rfc9113#section-4.2) starts with a 16 KiB maximum frame payload.
  [.NET reads available stream data](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Net.Http/src/System/Net/Http/SocketsHttpHandler/Http2Stream.cs#L1113-L1120)
  across frame boundaries.

## Reference sizes

| Consumer | Read size |
| --- | --- |
| [curl](https://curl.se/libcurl/c/CURLOPT_BUFFERSIZE.html), [aria2](https://github.com/aria2/aria2/blob/master/src/SocketRecvBuffer.h#L72) | 16 KiB |
| [GNU Wget](https://github.com/mirror/wget/blob/master/src/retr.c#L261-L351) | Larger of BUFSIZ and 64 KiB, reduced for low limits |
| [Chromium URLLoader](https://github.com/chromium/chromium/blob/main/services/network/url_loader.cc#L1624-L1684) | Remaining writable pipe space, variable |
| [.NET Stream.CopyTo](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Private.CoreLib/src/System/IO/Stream.cs#L118-L136) | 81,920 bytes by default, usually a 128 KiB rental |
| [Downloader Desktop](https://github.com/bezzad/Downloader.Desktop/blob/0797eb94c720343cfe6b35fe3b200f80074834f2/src/Downloader.Desktop/Models/DownloadSettings.cs#L105-L168) | 8 KiB by default |
| [v2rayN](https://github.com/2dust/v2rayN/blob/fe2afb850014acefae075b6fc20d93da394b4c6f/v2rayN/ServiceLib/Helper/DownloaderHelper.cs#L31-L205) | Uses the library default. No BufferBlockSize override in this revision with Downloader 7.1.1. |

## Constraints

The shared pool rounds up to power-of-two buckets. A request over 64 KiB can therefore cross the
[85,000-byte large object threshold](https://learn.microsoft.com/dotnet/standard/garbage-collection/large-object-heap).
A short read keeps its entire rental until written. With a 256 KiB queue threshold, 64 KiB rentals and
1 KiB of payload each, the [original queue](https://github.com/bezzad/Downloader/actions/runs/52979791820)
retained 16,842,752 bytes before pausing. Sum retained capacities, including live data copies, and
subtract them on dequeue. This is a pause threshold for queued data. In-flight reads, the current
write, pool caches and the destination are outside it. Zero leaves the queue unbounded.

Keep one linked cancellation source per attempt. Arm it only for the network read. Pace actual bytes
with user cancellation after disarming it. A retry gets a new source. Limit each read to the current
configuration even when the pool rounds up or the speed per active chunk caps it.

## Measurement

Run **Measure download buffers** on Linux against the baseline SHA. The two builds use identical
clients and a separate Kestrel process. Each trial starts a fresh client, warms it with 1 MiB, then
downloads to a file with the default unlimited queue. Compare both builds at 1 KiB to isolate loop
changes, then vary the size on the candidate. Three shuffled paired trials per case report median
and range. The artifact has every sample.

- HTTP/1.1 plain and TLS, plus HTTP/2 over TLS, 64 MiB with one or eight chunks.
- HTTPS with 20 ms delay per direction and 100 Mbit/s on loopback, 8 MiB with one or eight chunks.
- HTTPS with a 4 MiB/s client limit over 1 MiB, or 512 KiB sent in paced 1 KiB writes.
- Throughput, client CPU and managed allocations cover the measured download. Peak RSS includes
  process startup and warm-up. Chunk events count nonempty reads. CPU time has limited resolution
  on short transfers. The trials do not sample real users, internet routes or slow storage.
