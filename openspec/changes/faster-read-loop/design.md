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

## Decision

[The first 540 trials](https://github.com/bezzad/Downloader/actions/runs/52980258983)
compared `0ceb03e` with `7839428` on .NET 10. Median throughput in MiB/s on fast links follows.
The number after each protocol is the chunk count. TLS uses HTTP/1.1 and H2 uses TLS.

| KiB | HTTP 1 | HTTP 8 | TLS 1 | TLS 8 | H2 1 | H2 8 |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Original 1 | 126.9 | 133.6 | 124.5 | 116.8 | 140.1 | 139.3 |
| 1 | 140.3 | 144.3 | 141.4 | 125.4 | 143.6 | 144.4 |
| 4 | 167.4 | 167.0 | 161.6 | 157.1 | 166.3 | 169.6 |
| 8 | 178.9 | 176.5 | 180.8 | 158.5 | 170.1 | 179.9 |
| **16** | 190.0 | 195.4 | 185.2 | 168.5 | 188.9 | 181.7 |
| 32 | 199.2 | 205.2 | 186.4 | 171.7 | 176.9 | 180.9 |
| 64 | 197.3 | 198.2 | 187.8 | 165.2 | 174.5 | 179.5 |
| 128 | 204.4 | 198.8 | 187.7 | 182.3 | 172.3 | 183.9 |
| 256 | 204.5 | 209.4 | 186.4 | 170.6 | 175.5 | 179.1 |
| 1024 | 202.1 | 199.6 | 197.5 | 173.3 | 168.8 | 179.5 |

16 KiB was the first size within 10% of the best median in each fast case. The one-chunk
HTTPS runs at 16 KiB spanned 182–196 MiB/s, overlapping 32 KiB (185–196) and 64 KiB
(187–195). Median client CPU time fell from 755 to 145 ms, allocated memory from 56 to
3.3 MiB and peak RSS from 131 to 71 MiB. At eight chunks, HTTPS allocated 53 MiB at
16 KiB, 49 at 32 KiB and 123 at 64 KiB. Large buffers can still help plain HTTP.

With 16 KiB, mean nonempty reads on one chunk were 16,368 B for HTTP, 14,321 for HTTPS,
16,380 for H2 and 1,036 for paced writes. At 64 KiB the first three means were 64,280,
28,091 and 28,557 B. With the 4 MiB/s cap and a 64 KiB buffer, throughput rose from 1.67
to 3.90 MiB/s. Paced transfers stayed near 0.86 MiB/s. Shaped single-chunk HTTPS was
noisy (2.32–8.64 MiB/s at 32 KiB), so it cannot establish a typical internet speedup.
