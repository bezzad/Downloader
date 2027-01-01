using Downloader;
using Downloader.DummyHttpServer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography.X509Certificates;

const int MiB = 1024 * 1024;
int FastSize = MiB * int.Parse(Environment.GetEnvironmentVariable("FAST_MIB") ?? "64");

if (args[0] == "logging")
{
    Logging.Measure();
    return;
}

if (args[0] == "pacing")
{
    await Pacing.Measure(args[1], int.Parse(args[2]));
    return;
}

if (args[0] == "serve")
{
    // Keep data generation, TLS and server CPU out of the client measurements.
    byte[] data = DummyData.GenerateOrderedBytes(FastSize);
    WebApplicationBuilder builder = WebApplication.CreateBuilder();
    builder.Logging.ClearProviders();
    using X509Certificate2 certificate = X509Certificate2.CreateFromPemFile("localhost.crt", "localhost.key");
    builder.WebHost.ConfigureKestrel(server => {
        server.Listen(IPAddress.Loopback, 5080);
        server.Listen(IPAddress.Loopback, 5443, endpoint => endpoint.UseHttps(certificate));
    });
    WebApplication app = builder.Build();
    app.MapGet("/{route}/file/{size:int}", (HttpRequest request, string route, int size) =>
        (request.Protocol == "HTTP/2") == (route == "h2")
            ? Results.Bytes(data.AsMemory(0, size), enableRangeProcessing: true)
            : Results.BadRequest());
    app.MapGet("/small/{size:int}", async (int size, HttpResponse response) => {
        response.ContentLength = size;
        for (int i = 0; i < size; i += 1024)
        {
            await response.Body.WriteAsync(data.AsMemory(i, 1024));
            await Task.Delay(1);
        }
    });
    await app.RunAsync();
    return;
}

string scenario = args[0];
int chunks = int.Parse(args[1]);
int buffer = int.Parse(args[2]) * 1024;
int bytes = scenario switch {
    "tiny" => 1024,
    "limited" => MiB,
    "small" => MiB / 2,
    "wan" => 8 * MiB,
    _ => FastSize
};
int repetitions = scenario == "tiny" ? 100 : 1;
ILogger logger = Logging.GetLogger(args.Length > 3 ? args[3] : "none");
string host = scenario == "http" ? "http://127.0.0.1:5080" : "https://127.0.0.1:5443";
string path = Path.GetTempFileName();
using X509Certificate2 pinned = X509Certificate2.CreateFromPem(File.ReadAllText("localhost.crt"));
using HttpClientHandler handler = new() {
    UseProxy = false,
    ServerCertificateCustomValidationCallback = (_, cert, _, _) => pinned.Equals(cert)
};
using HttpClient client = new(handler);
try
{
    await Fetch($"{scenario}/file", MiB, 16384, 0);
    GC.Collect();
    GC.WaitForPendingFinalizers();
    using Process process = Process.GetCurrentProcess();
    TimeSpan cpu = process.TotalProcessorTime;
    long allocated = GC.GetTotalAllocatedBytes(true);
    Stopwatch watch = Stopwatch.StartNew();
    long reads = 0;
    for (int i = 0; i < repetitions; i++)
        reads += await Fetch(scenario == "small" ? "small" : $"{scenario}/file", bytes, buffer,
            scenario == "limited" ? 4 * MiB : 0);
    bytes *= repetitions;
    watch.Stop();
    allocated = GC.GetTotalAllocatedBytes(true) - allocated;
    process.Refresh();
    cpu = process.TotalProcessorTime - cpu;
    Console.WriteLine(FormattableString.Invariant(
        $"{bytes / (MiB * watch.Elapsed.TotalSeconds):F3},{cpu.TotalMilliseconds:F3},{allocated},{process.PeakWorkingSet64},{reads},{(double)bytes / reads:F1}"));
}
finally
{
    File.Delete(path);
}

async Task<long> Fetch(string route, int size, int block, int limit)
{
    DownloadConfiguration config = new() {
        CustomHttpClientFactory = () => client,
        RequestConfiguration = { ProtocolVersion = scenario == "h2" ? HttpVersion.Version20 : HttpVersion.Version11 },
        ChunkCount = chunks,
        ParallelDownload = chunks > 1,
        BufferBlockSize = block,
        MaximumBytesPerSecond = limit,
        MaxTryAgainOnFailure = 0
    };
    await using DownloadService service = new(config);
    if (logger != null)
        service.AddLogger(logger);
    long count = 0;
    int actualChunks = 0;
    service.ChunkDownloadProgressChanged += (_, _) => {
        if (Interlocked.Increment(ref count) == 1)
            actualChunks = service.Package.Chunks.Length;
    };
    service.DownloadFileCompleted += (_, e) => {
        if (e.Error != null)
            Console.Error.WriteLine(e.Error);
    };
    await service.DownloadFileTaskAsync($"{host}/{route}/{size}", path);
    if (service.Package.Status != DownloadStatus.Completed || new FileInfo(path).Length != size ||
        actualChunks != chunks || count == 0)
        throw new InvalidOperationException("Incomplete download or unexpected chunk count.");
    return count;
}
