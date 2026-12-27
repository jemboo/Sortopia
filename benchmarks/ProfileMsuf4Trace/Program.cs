// EventPipe attribution is sampled managed thread time, not kernel CPU profiling.
// Allocation ticks are estimates. Process CPU/allocation counters are authoritative totals.
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;
using System.Text.Json;

using var log = new TraceLog(TraceLog.CreateFromEventPipeDataFile(args[0]));
var samples = new Dictionary<string, long>();
var allocations = new Dictionary<string, long>();
var sampleStacks = new Dictionary<string, long>();
var allocationStacks = new Dictionary<string, long>();
var allocationTypes = new Dictionary<string, long>();
var providers = new Dictionary<string, long>();
var examples = new Dictionary<string, object>();
var pauses = new List<object>();
var collections = new List<object>();
var gcStarts = new Dictionary<int, (double Time, int Depth, string Type)>();
var gcThreads = new HashSet<int>();
var gcThreadSamples = new Dictionary<int, long>();
double? start = null, end = null, suspended = null;
string reason = "";
bool checkpoint = false;
int checkpointThread = 0;
long ticks = 0, missingAllocationStack = 0, missingSampleStack = 0;
void Add(Dictionary<string, long> values, string key, long amount) => values[key] = values.GetValueOrDefault(key) + amount;
string[] Stack(TraceEvent e)
{
    var names = new List<string>();
    for (var frame = e.CallStack(); frame != null; frame = frame.Caller) names.Add(frame.CodeAddress.FullMethodName);
    return names.ToArray();
}
string Category(TraceEvent e, string[] names, bool sample)
{
    string stack = string.Join("\n", names);
    // Some transitions into native waits are labelled Managed by SampleProfiler.
    // Keep these separate rather than presenting idle thread time as CPU work.
    if (sample && (stack.Contains("LowLevelLifoSemaphore.WaitForSignal") || stack.Contains("WaitHandle.WaitOneNoCheck") || stack.Contains("GetQueuedCompletionStatus") || stack.Contains("System.GC.RunFinalizers"))) return "Waiting";
    if (checkpoint && e.ThreadID == checkpointThread) return "Checkpoint";
    if (stack.Contains("MemoryMonitor.Sample")) return "Measurement";
    if (sample && (stack.Contains("TimerQueue.TimerThread") || stack.Contains("GateThread.GateThreadStart"))) return "RuntimeMaintenance";
    if (stack.Contains("Msuf4RandMutate") || stack.Contains("msuf4RandMutate") || stack.Contains("MapStages") || stack.Contains("MapSteps") || stack.Contains("makeMutantSorterModel")) return "Mutation";
    if (stack.Contains("MakeSuffix") || stack.Contains("MakePerm_Si") || stack.Contains("TwoOrbitUf") || stack.Contains("twoOrbitUf")) return "StageExpansion";
    if (stack.Contains("ModelPrefix.") || stack.Contains("SorterEncodingModel.makeSorter") || stack.Contains("SorterSetEval+sorters@")) return "Materialization";
    if (stack.Contains("CeBlockOpsBitv512") || stack.Contains("SimdBatch") || stack.Contains("SorterEval.") || stack.Contains("SorterEvalFunctions.") || stack.Contains("SorterSetEval.evaluateSorters")) return "Evaluation";
    return "Other";
}
foreach (var e in log.Events)
{
    if (e.ProviderName == "Sortopia-Msuf4Profile")
    {
        var phase = e.PayloadString(0);
        Console.WriteLine($"{e.TimeStampRelativeMSec:F3} {e.EventName} {phase}");
        if (phase == "Evolution") { if ((int)e.ID == 1) start = e.TimeStampRelativeMSec; else end = e.TimeStampRelativeMSec; }
        if (phase.StartsWith("Checkpoint")) { checkpoint = (int)e.ID == 1; checkpointThread = e.ThreadID; }
    }
    if (start == null || end != null) continue;
    string eventKey = e.ProviderName + "/" + e.EventName;
    Add(providers, eventKey, 1);
    if ((e.ProviderName.Contains("SampleProfiler") || e.EventName.Contains("GCJoin") || e.EventName.Contains("GlobalHeapHistory")) && !examples.ContainsKey(eventKey))
        examples[eventKey] = e.PayloadNames.ToDictionary(n => n, n => e.PayloadByName(n)?.ToString());
    if (e.ProviderName.Contains("SampleProfiler"))
    {
        string type = e.PayloadNames.Contains("Type") ? e.PayloadByName("Type").ToString()! : "unknown";
        var stack = Stack(e);
        if (stack.Length == 0) missingSampleStack++;
        Add(samples, type + "/" + Category(e, stack, true), 1);
        Add(sampleStacks, type + "\n" + string.Join("\n", stack), 1);
        gcThreadSamples[e.ThreadID] = gcThreadSamples.GetValueOrDefault(e.ThreadID) + 1;
    }
    if (e is GCAllocationTickTraceData allocation)
    {
        ticks++;
        var stack = Stack(e);
        if (stack.Length == 0) missingAllocationStack++;
        Add(allocations, Category(e, stack, false), allocation.AllocationAmount64);
        Add(allocationStacks, string.Join("\n", stack), allocation.AllocationAmount64);
        Add(allocationTypes, allocation.TypeName ?? "unknown", allocation.AllocationAmount64);
    }
    if (e.ProviderName != "Microsoft-Windows-DotNETRuntime") continue;
    if (e is GCStartTraceData gcStart) gcStarts[gcStart.Count] = (e.TimeStampRelativeMSec, gcStart.Depth, gcStart.Type.ToString());
    if (e is GCEndTraceData gcEnd && gcStarts.Remove(gcEnd.Count, out var began))
        collections.Add(new { Number = gcEnd.Count, Generation = began.Depth, Type = began.Type, DurationMSec = e.TimeStampRelativeMSec - began.Time });
    if (e.EventName.Contains("GC/Join") || e.EventName.Contains("GCJoin")) gcThreads.Add(e.ThreadID);
    if (e.EventName == "GC/SuspendEEStart") { suspended = e.TimeStampRelativeMSec; reason = e.PayloadByName("Reason")?.ToString() ?? "unknown"; }
    if (e.EventName == "GC/RestartEEStop" && suspended.HasValue)
    {
        pauses.Add(new { StartMSec = suspended.Value, DurationMSec = e.TimeStampRelativeMSec - suspended.Value, Reason = reason });
        suspended = null;
    }
}
if (start == null || end == null) throw new InvalidOperationException("Missing evolution phase markers.");
object Top(Dictionary<string, long> rows, int n) => rows.OrderByDescending(x => x.Value).Take(n).Select(x => new { Name = x.Key, Value = x.Value });
var result = new { EventsLost = log.EventsLost, StartMSec = start, EndMSec = end, Samples = samples, Allocations = allocations,
    AllocationTicks = ticks, MissingSampleStacks = missingSampleStack, MissingAllocationStacks = missingAllocationStack,
    Pauses = pauses, Collections = collections, UnfinishedCollections = gcStarts.Keys, Events = providers, Examples = examples, GcThreads = gcThreads, ThreadSamples = gcThreadSamples,
    SampleStacks = Top(sampleStacks, 100), AllocationStacks = Top(allocationStacks, 80), AllocationTypes = Top(allocationTypes, 30) };
File.WriteAllText(args[1], JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine(JsonSerializer.Serialize(new { samples, allocations, ticks, EventsLost = log.EventsLost }));
