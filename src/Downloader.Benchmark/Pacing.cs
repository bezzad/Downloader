using System.Diagnostics;

// Same probe for both builds: the limiter is internal, but it is a Stream.
internal static class Pacing
{
    private const int Limit = 10 * 1024 * 1024;

    public static async Task Measure(string load, int blockKiB)
    {
        using CancellationTokenSource stop = new();
        StartLoad(load, stop.Token);
        Type type = typeof(Downloader.DownloadService).Assembly.GetType("Downloader.ThrottledStream", true);
        byte[] buffer = new byte[blockKiB * 1024];
        await using MemoryStream source = new(new byte[3 * Limit]);
        await using Stream stream = (Stream)type.GetConstructors()[0].Invoke(
            type.GetConstructors()[0].GetParameters().Length == 2 ? [source, (long)Limit] : [source, (long)Limit, null]);
        List<(double At, long Bytes)> steps = [(0, 0)];
        double lost = 0, longest = 0, last = 0;
        Stopwatch watch = Stopwatch.StartNew();
        while (last < 2000 && await stream.ReadAsync(buffer.AsMemory()) > 0)
        {
            double now = watch.Elapsed.TotalMilliseconds, step = now - last;
            longest = Math.Max(longest, step);
            lost += Math.Max(0, step - 50);
            last = now;
            steps.Add((now, source.Position));
        }
        stop.Cancel();

        // The worst overshoot of any 500 ms window.
        double peak = 0;
        for (int from = 0, to = 0; to < steps.Count; to++)
        {
            while (steps[to].At - steps[from].At > 500) from++;
            peak = Math.Max(peak, steps[to].Bytes - steps[from].Bytes);
        }
        Console.WriteLine(FormattableString.Invariant(
            $"{source.Position * 1000d / (last * Limit):F4},{peak / (Limit / 2d):F4},{longest:F1},{lost:F1}"));
    }

    private static void StartLoad(string load, CancellationToken stop)
    {
        int processors = Environment.ProcessorCount;
        if (load == "cpu")
            for (int i = 0; i < 2 * processors; i++)
                new Thread(() => { while (!stop.IsCancellationRequested) { } }) { IsBackground = true }.Start();
        else if (load == "pool")
            for (int i = 0; i < 2 * processors; i++)
                Block();
        else if (load == "freeze" && !OperatingSystem.IsWindows()) // what a busy virtual host does to a guest
            Process.Start("/bin/sh", ["-c", $"for i in 1 2 3 4 5 6; do sleep .3; kill -STOP {Environment.ProcessId}; sleep .15; kill -CONT {Environment.ProcessId}; done"]);

        // Keep the pool full of blocking work, as sync-over-async callers do.
        void Block() => ThreadPool.QueueUserWorkItem(_ => {
            Thread.Sleep(100);
            if (!stop.IsCancellationRequested) Block();
        });
    }
}
