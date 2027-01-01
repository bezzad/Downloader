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

[Run A](https://github.com/bezzad/Downloader/actions/runs/52980258983) tested the first loop fix
(`7839428`). [Run B](https://github.com/bezzad/Downloader/actions/runs/52982439626) included the
one-second pacing correction (`11b6b00`). Both compared against `0ceb03e` on .NET 10, with 540
trials each. The runners had very different baseline speeds. Compare medians within a run.

The table shows fast-link MiB/s on run B. TLS is HTTPS over HTTP/1.1 and H2 uses TLS. The
number after each protocol is the chunk count. The last column averages the fraction of peak
speed across both runs. For each of the 12 fast cases (six per runner), divide the median by
the fastest candidate median for that case, then give each case equal weight.

| KiB | HTTP 1 | HTTP 8 | TLS 1 | TLS 8 | H2 1 | H2 8 | Mean of relative speeds |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Original 1 | 268.5 | 308.5 | 237.4 | 230.2 | 265.1 | 245.7 | — |
| 1 | 275.2 | 327.5 | 269.4 | 296.0 | 298.3 | 307.1 | 55.8% |
| 4 | 503.8 | 505.2 | 428.3 | 392.8 | 452.8 | 481.4 | 72.9% |
| 8 | 724.5 | 497.7 | 538.0 | 379.5 | 543.3 | 594.7 | 80.8% |
| 16 | 789.5 | 650.4 | 618.6 | 495.5 | 578.6 | 660.4 | 88.9% |
| **32** | 991.4 | 769.7 | 682.9 | 573.2 | 560.8 | 647.9 | 93.1% |
| 64 | 979.3 | 800.7 | 654.4 | 554.8 | 585.6 | 607.3 | 91.8% |
| 128 | 1052.7 | 1020.5 | 641.2 | 572.1 | 560.7 | 608.7 | 94.9% |
| 256 | 1072.0 | 1038.2 | 636.5 | 670.7 | 517.1 | 593.1 | 95.3% |
| 1024 | 1080.3 | 1091.5 | 650.5 | 587.3 | 541.3 | 578.3 | 94.9% |

Run A suggested 16 KiB, within 10% of the fastest median in all six fast cases on that runner.
On run B moving from 16 to 32 KiB improved HTTP and HTTPS by 10–26% while H2 lost 2–3%.
32 KiB is the smallest size above 90% on average. 64 KiB did no better overall and more
than doubled eight-chunk HTTPS allocations on both runners (49 to 123 MiB and 50 to 106 MiB).
Larger sizes can help very fast plain HTTP. This comparison cannot predict how many users benefit.

On run B, single-chunk HTTPS rose from 237 (226–238) to 683 (666–719) MiB/s. Client CPU fell
from 782 to 158 ms, managed allocations from 55.9 to 2.7 MiB and peak RSS from 130 to 70 MiB.
Run A went from 124 to 186 MiB/s. With 32 KiB on run B, mean nonempty reads were 32,625 B for
HTTP, 28,209 for HTTPS, 20,694 for H2 and 1,034 for paced writes. At a 4 MiB/s limit with
a 64 KiB buffer throughput rose from 1.55 to 3.94 MiB/s. Paced transfers stayed near
0.86 MiB/s. Shaped single-chunk HTTPS was noisy (2.33–8.94 MiB/s at 32 KiB).

### Paired runs

The eight-chunk medians above come from three trials and looked slower than the original at equal
sizes. [Run C](https://github.com/bezzad/Downloader/actions/runs/53115055870) (`25b1deb`) repeated
them with 30 shuffled pairs per case. The table gives the median ratio of new to original MiB/s with
a bootstrap 95% interval. Above 1 is faster.

| Link, chunks, MiB | 16 KiB | 32 KiB | 64 KiB |
| --- | ---: | ---: | ---: |
| HTTP, 8, 64 | 1.010 (0.968–1.111) | 1.031 (1.002–1.087) | 1.022 (0.872–1.161) |
| HTTP, 8, 256 | 0.993 (0.969–1.013) | 1.017 (0.987–1.039) | 1.008 (0.986–1.026) |
| HTTPS, 8, 64 | 0.974 (0.935–1.038) | 1.012 (0.936–1.071) | 0.994 (0.973–1.059) |
| HTTPS, 8, 256 | 1.028 (1.010–1.058) | 1.008 (0.974–1.032) | 1.033 (0.990–1.092) |
| H2, 8, 64 | 1.008 (1.001–1.018) | 1.001 (0.992–1.010) | 0.998 (0.984–1.007) |
| H2, 8, 256 | 1.001 (0.996–1.014) | 1.001 (0.994–1.010) | 1.004 (0.999–1.014) |

No interval lies below 1, so the earlier gap was noise. At equal sizes the new loop is not
measurably faster either. The gain comes from the larger default. The 256 MiB intervals leave room
for a loss of at most about 3%. The short 64 MiB HTTP and HTTPS runs are noisier, up to 13%.
[Run D](https://github.com/bezzad/Downloader/actions/runs/53117175095) repeated all of this on the
final library code (`c46bb4c`). The eight-chunk ratios were 0.994–1.047, again with no interval below 1.

The same pairs compare 32 KiB with its neighbours on the new code (median ratio, 32 KiB / other).

| Link, chunks, MiB | Speed vs 16 | CPU vs 16 | Allocated vs 16 | Speed vs 64 | CPU vs 64 | Allocated vs 64 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| HTTP, 1, 64 | 1.05 | 0.77 | 0.89 | 0.97 | 1.29 | 1.35 |
| HTTP, 8, 64 | 1.18 | 0.77 | 0.99 | 0.81 | 1.23 | 1.03 |
| HTTP, 8, 256 | 1.18 | 0.69 | 0.81 | 0.89 | 1.39 | 1.36 |
| HTTPS, 1, 64 | 0.99 | 0.83 | 0.96 | 1.00 | 1.00 | 0.78 |
| HTTPS, 8, 64 | 1.21 | 0.79 | 0.91 | 1.18 | 0.87 | 0.49 |
| HTTPS, 8, 256 | 1.05 | 0.81 | 0.92 | 1.05 | 0.76 | 0.46 |
| H2, 1, 64 | 1.00 | 0.95 | 1.32 | 0.99 | 1.05 | 0.66 |
| H2, 8, 64 | 1.01 | 0.91 | 1.39 | 1.00 | 1.03 | 0.78 |
| H2, 8, 256 | 1.00 | 0.98 | 1.16 | 1.00 | 1.01 | 0.80 |

Keep 32 KiB. In run C it used less CPU than 16 KiB in every case and was 5–21% faster with eight HTTP or HTTPS
chunks. 64 KiB was better only on plain HTTP. With eight HTTPS chunks it was slower and allocated twice
as much. These are loopback links on shared runners. They say nothing about the share of real sites
that benefit, because a slower network hides the difference.

## Small files and progress

[Issue 95](https://github.com/bezzad/Downloader/issues/95) compared one request with 16 chunks for
a 3 KiB file. Extra requests were slower. [4046f75](https://github.com/bezzad/Downloader/commit/4046f7518d68228c42a74e9ee570965965079264)
added `MinimumSizeOfChunking` for that reason. Its default remains 512 bytes.
[Issue 84](https://github.com/bezzad/Downloader/issues/84) reported zero percent on a short download.
The server omitted Content-Length. With an unknown length, count bytes and read until EOF.
Neither issue identified the buffer rental as its cause.

The tiny-file benchmark times 100 successive 1 KiB HTTPS downloads per sample with one
shared HTTP client. Each file gets a new DownloadService and the same destination path.
Compare the original 1 KiB and candidate 32 KiB defaults. Counts and bytes cover the batch.
This includes file creation, metadata requests and flushing. Unit tests inspect the exact
read slice and underlying pool bucket independently of elapsed time.

[Run 53027772688](https://github.com/bezzad/Downloader/actions/runs/53027772688) took 0.720 and 0.721
MiB/s for these batches, 143.6 and 143.8 ms CPU and 5.98 and 5.90 MB allocated. Tiny files neither
gain nor lose.

## Speed limit on a busy computer

The first version forgave every gap above 50 ms, also when the limiter's own delay ended late. That
time was lost for good. `SustainsLimitAcrossTimerTicks` then reached 73% and 80% of the limit on
AppVeyor and 36% on macOS, where the runner stopped for 1.1 s. The original repays up to one second.

Separate the two kinds of gap. Repay a late wake-up from our own delay, up to one second, because the
computer can sleep during it. Time outside that delay (network, pause, storage) keeps at most 50 ms,
and a longer gap also ends what was left to repay. `ThrottleCatchUpTest` checks this with its own
clock. Late wake-ups of 100 and 400 ms gave 51% and 13% of the limit
[before](https://github.com/bezzad/Downloader/actions/runs/53116823449) and at least 99%
[after](https://github.com/bezzad/Downloader/actions/runs/53117175095).

`SustainsLimitAcrossTimerTicks` uses the real clock. It still failed twice on AppVeyor at 63% and 69%,
because the server stopped for 0.97 and 0.87 s in the last step and left no time to repay. The test now
measures up to the start of its last step, and the allowed range is unchanged. We
[stopped the process](https://github.com/bezzad/Downloader/actions/runs/53199937269) for 0.9 s at random
moments. Of 180 cases each, the old test failed 48 and the new one 0. With the first version of the
limiter the new test still failed 79.

The `pacing` probe reads from memory at 10 MiB/s for two seconds, 15 pairs per case. The cells give
the median share of the limit with 1 KiB / 32 KiB reads. The first version is from run C.

| Load | Original | First version | Now |
| --- | ---: | ---: | ---: |
| Linux, idle | 100% / 100% | 100% / 100% | 100% / 100% |
| Linux, all cores busy | 100% / 100% | 100% / 100% | 100% / 100% |
| Linux, thread pool full | 95% / 91% | 49% / 51% | 99% / 95% |
| Linux, process stopped for 150 ms at a time | 100% / 100% | 79% / 80% | 100% / 100% |
| Windows, idle | 98% / 99% | 100% / 100% | 99% / 99% |
| Windows, all cores busy | 93% / 95% | 64% / 66% | 97% / 98% |
| Windows, thread pool full | 96% / 95% | 81% / 83% | 98% / 98% |

Repaying means a short burst after a stall. In the busiest 500 ms window, 150 ms stops reached 130% of
the limit and a busy Windows runner 179%, both as in the original (131% and 181%). No median average
passed the limit. A stall during the read itself looks like a slow network and is not repaid.

## Debug logging

[Run 53027772688](https://github.com/bezzad/Downloader/actions/runs/53027772688) also compared three ways to skip debug messages. Medians of six trials.

| Logger | Original check | Cached flag | Generated (`LoggerMessage`) |
| --- | ---: | ---: | ---: |
| None | 2.2 ns | 2.4 ns | 3.3 ns |
| Debug off | 3.5 ns | 2.4 ns | 3.6 ns |
| Debug on | 45.0 ns, 64 B | 44.0 ns, 64 B | 14.8 ns, 0 B |

Seven paired HTTPS downloads showed no clear winner with debug off (713 and 701 MiB/s at 32 KiB,
cached and generated). Keep the generated methods. They also follow a level changed at run time.
