using System.Diagnostics;
using WidgetRail.PerformanceTelemetry;

internal static class FrameCsvTests
{
    private const string Header = "Application,ProcessID,SwapChainAddress,MsBetweenPresents,QPCTime";

    public static Task Fields()
    {
        var frames = new PresentFrameAccumulator();
        Check(frames.Observe("application,QPCTime,Other,\"swapchainaddress\",PROCESSID,msbetweenpresents", 0));
        Check(frames.Observe("\"foo, \"\"bar\"\"\",0,,\"a,\"\"b\",123,\"10.0\"", 0));
        Check(frames.Observe("foo,0,,\"a,\"\"b\",123,10", 0));
        Check(frames.Observe("foo,0,,\"A,\"\"b\",123,50", 0));
        var rate = frames.Snapshot(0).Single();
        Check(rate.ProcessId == 123 && rate.SampleCount == 2 && rate.FramesPerSecond == 100);

        Check(frames.Observe(Header, 0));
        var chain = new string('x', 32);
        Check(frames.Observe($"game,1,{chain},10,0", 0));
        Check(!frames.Observe($"game,1,{chain}x,10,0", 0));
        Check(!frames.Observe("game,1,,10,0", 0));
        Check(!frames.Observe("game,1,id,10,0,\"broken", 0));
        Check(frames.Observe(new string('a', 700) + ",1,\"chain\",10,0", 0));
        foreach (var name in new[] { "app", "\"a,b\"" })
        {
            var full = name + ",2,id,10,0" + new string(',', 123);
            Check(frames.Observe(full, 0));
            Check(!frames.Observe(full + ",", 0));
        }
        Check(!frames.Observe("Application,ProcessID,QPCTime", 0));
        Check(!frames.Observe("game,1,id,10,0", 0));
        Check(frames.Snapshot(0).Count == 0);
        return Task.CompletedTask;
    }

    public static async Task BufferedReader()
    {
        foreach (var chunk in new[] { 1, 2, 17, 1024, 8192, 8193 })
        {
            var runner = new PresentMonRunner("unused");
            var suffix = ",7,chain,10," + Stopwatch.GetTimestamp();
            var exact = new string('a', PresentFrameAccumulator.MaximumRowLength - suffix.Length) + suffix;
            var csv = Header + "\r\n" + exact + "\r" + exact + "x\n" +
                new string('z', 3 * 8193) + "valid-looking" + suffix + "\r\n" +
                "\"quoted,name\"" + suffix + "\n\n" + "last" + suffix;
            using var reader = new ChunkReader(csv, chunk);
            await runner.ReadFramesAsync(reader, default);
            var frames = runner.Read().Processes.Single();
            Check(frames.ProcessId == 7 && frames.SampleCount == 3 && frames.FramesPerSecond == 100);
        }

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        using var input = new StringReader(Header);
        try { await new PresentMonRunner("unused").ReadFramesAsync(input, canceled.Token); }
        catch (OperationCanceledException) { return; }
        throw new Exception("Canceled reader continued");
    }

    public static Task Allocation()
    {
        var frames = new PresentFrameAccumulator();
        Check(frames.Observe(Header, 0));
        const string plain = "a,1,0x0000000000000001,10,0";
        const string quoted = "\"b,c\",2,\"0x0000000000000002\",10,0";
        // Grow both queues to capacity 512, then measure within that capacity.
        for (var i = 0; i < 600; i++)
            Check(frames.Observe(i % 2 == 0 ? plain : quoted, 0));
        var start = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 400; i++)
            Check(frames.Observe(i % 2 == 0 ? plain : quoted, 0));
        var bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        if (bytes > 1024) throw new Exception($"Allocated {bytes} bytes for 400 warmed rows");
        return Task.CompletedTask;
    }

    private static void Check(bool condition, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!condition) throw new Exception($"CSV assertion failed at line {line}");
    }

    private sealed class ChunkReader(string content, int chunk) : StringReader(content)
    {
        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken token = default) =>
            base.ReadAsync(buffer[..Math.Min(chunk, buffer.Length)], token);
    }
}
