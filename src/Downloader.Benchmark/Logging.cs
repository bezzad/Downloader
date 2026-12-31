using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Diagnostics;
using System.Runtime.CompilerServices;

internal sealed partial class Logging(ILogger logger)
{
    private const string Message = "Read {ReadSize} bytes of the chunk {ChunkId} stream";
    private readonly bool _enabled = logger?.IsEnabled(LogLevel.Debug) == true;
    private readonly ILogger _target = logger ?? NullLogger.Instance;

    [LoggerMessage(0, LogLevel.Debug, Message)]
    private static partial void Read(ILogger logger, int readSize, string chunkId);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Current(int size)
    {
        if (logger?.IsEnabled(LogLevel.Debug) == true)
            logger.LogDebug(Message, size, "1");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Cached(int size)
    {
        if (_enabled)
            logger.LogDebug(Message, size, "1");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Generated(int size) => Read(_target, size, "1");

    public static void Measure()
    {
        const int calls = 500_000;
        Console.WriteLine("logger,method,trial,ns/call,B/call");
        foreach (string mode in new[] { "none", "disabled", "enabled" })
        {
            Logging log = new(GetLogger(mode));
            Action<int>[] methods = [log.Current, log.Cached, log.Generated];
            for (int trial = 0; trial <= 6; trial++)
            {
                for (int i = 0; i < methods.Length; i++)
                {
                    Action<int> call = methods[(i + trial) % methods.Length];
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    long start = Stopwatch.GetTimestamp();
                    for (int n = 0; n < calls; n++)
                        call(n);
                    double ns = Stopwatch.GetElapsedTime(start).TotalNanoseconds / calls;
                    double bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / (double)calls;
                    if (trial > 0)
                        Console.WriteLine(FormattableString.Invariant($"{mode},{call.Method.Name},{trial},{ns:F2},{bytes:F2}"));
                }
            }
        }
    }

    public static ILogger GetLogger(string mode) => mode == "none" ? null : new Sink(mode == "enabled");

    // Consume structured events without measuring text formatting or console I/O.
    private sealed class Sink(bool enabled) : ILogger
    {
        private int _events;
        public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => enabled;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception error,
            Func<TState, Exception, string> formatter) => Interlocked.Increment(ref _events);
    }
}
