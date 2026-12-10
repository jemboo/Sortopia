using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Text.Json;

namespace Sortopia.ProfileBench;

[EventSource(Name = "Sortopia-Msuf4Profile")]
public sealed class Markers : EventSource
{
    public static readonly Markers Log = new();
    [Event(1)] public void Begin(string phase) => WriteEvent(1, phase);
    [Event(2)] public void End(string phase) => WriteEvent(2, phase);
}

public sealed record Measurement(string Phase, double Seconds, double CpuSeconds, long AllocatedBytes,
    double GcPauseSeconds, int[] Collections, long ManagedBytesBefore, long ManagedBytesAfter);

public sealed class Interval : IDisposable
{
    private readonly string phase;
    private readonly Process process = Process.GetCurrentProcess();
    private readonly long bytes, live;
    private readonly TimeSpan cpu, pause;
    private readonly int[] collections;
    private readonly Stopwatch watch;
    public Measurement Result { get; private set; } = null!;
    public Interval(string name)
    {
        phase = name;
        Markers.Log.Begin(phase);
        live = GC.GetTotalMemory(false);
        collections = Enumerable.Range(0, 3).Select(GC.CollectionCount).ToArray();
        bytes = GC.GetTotalAllocatedBytes(true);
        pause = GC.GetTotalPauseDuration();
        cpu = process.TotalProcessorTime;
        watch = Stopwatch.StartNew();
    }
    public void Dispose()
    {
        if (Result != null) return;
        watch.Stop();
        Result = new(phase, watch.Elapsed.TotalSeconds, (process.TotalProcessorTime - cpu).TotalSeconds,
            GC.GetTotalAllocatedBytes(true) - bytes, (GC.GetTotalPauseDuration() - pause).TotalSeconds,
            Enumerable.Range(0, 3).Select(i => GC.CollectionCount(i) - collections[i]).ToArray(),
            live, GC.GetTotalMemory(false));
        Markers.Log.End(phase);
        process.Dispose();
    }
}

public sealed record MemorySample(double Seconds, string Phase, long WorkingSet, long PrivateBytes,
    long ManagedBytes, long HeapSize, long Fragmentation, long GcCommittedBytes, long AllocatedBytes,
    double CpuSeconds, double GcPauseSeconds);

public sealed class MemoryMonitor : IDisposable
{
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly List<MemorySample> samples = new();
    private readonly Timer timer;
    public string Phase = "Preparation";
    public MemoryMonitor() => timer = new(_ => Sample(), null, 0, 100);
    public void Sample()
    {
        lock (samples)
        {
            using var p = Process.GetCurrentProcess();
            var gc = GC.GetGCMemoryInfo();
            samples.Add(new(clock.Elapsed.TotalSeconds, Phase, p.WorkingSet64, p.PrivateMemorySize64,
                GC.GetTotalMemory(false), gc.HeapSizeBytes, gc.FragmentedBytes, gc.TotalCommittedBytes,
                GC.GetTotalAllocatedBytes(false), p.TotalProcessorTime.TotalSeconds, GC.GetTotalPauseDuration().TotalSeconds));
        }
    }
    public void Save(string path)
    {
        lock (samples) File.WriteAllText(path, JsonSerializer.Serialize(samples));
    }
    public void Dispose() { timer.Dispose(); }
}
