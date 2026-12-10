// Run after the two unprofiled trials, traced heap trial and permanent resume.
// node benchmarks/SummarizeMsuf4Profile.js artifacts/msuf4-32-profile-20261209
const fs = require('fs');
const path = require('path');
const crypto = require('crypto');
const root = path.resolve(process.argv[2]);
const read = name => JSON.parse(fs.readFileSync(path.join(root, name), 'utf8'));
const sum = values => values.reduce((a, b) => a + b, 0);
const sha = file => crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex').toUpperCase();
const modes = ['timing-1', 'timing-2', 'profiled', 'resume-g3-verified'];
const runs = modes.map(name => {
    const r = read(`${name}/result.json`);
    const samples = read(`${name}/memory.json`).filter(x => x.Phase === 'Evolution' || x.Phase.startsWith('Checkpoint'));
    return { Name: name, ...r,
        SampledPeakWorkingSetBytes: Math.max(...samples.map(x => x.WorkingSet)),
        SampledPeakPrivateBytes: Math.max(...samples.map(x => x.PrivateBytes)),
        SampledPeakGcCommittedBytes: Math.max(...samples.map(x => x.GcCommittedBytes)),
        CheckpointSeconds: sum(r.Checkpoints.map(x => x.Seconds)),
        CheckpointCpuSeconds: sum(r.Checkpoints.map(x => x.CpuSeconds)),
        CheckpointAllocatedBytes: sum(r.Checkpoints.map(x => x.AllocatedBytes)) };
});
for (const run of runs) {
    if (run.SnapshotHash !== runs[0].SnapshotHash || run.SummaryHash !== runs[0].SummaryHash)
        throw new Error(`Final state differs: ${run.Name}`);
    if (sha(path.join(root, run.Name, 'final.msgpack')) !== run.SnapshotHash)
        throw new Error(`Final payload hash differs: ${run.Name}`);
}
let filesCompared = 0;
for (const name of ['timing-2', 'profiled']) {
    for (const item of new Map(runs[0].Writes.filter(x => x.Kind !== 'Temporary').map(x => [x.Path, x])).values()) {
        const relative = path.relative(path.join(root, 'timing-1'), item.Path);
        if (sha(item.Path) !== sha(path.join(root, name, relative))) throw new Error(`Saved output differs: ${relative}`);
        filesCompared++;
    }
}
const unchanged = manifest => {
    const loaded = read(manifest);
    const entries = Array.isArray(loaded) ? loaded : [loaded];
    for (const item of entries) if (sha(item.Path) !== item.Hash) throw new Error(`Changed file: ${item.Path}`);
    return entries.length;
};
const a = read('trace/analysis-final.json');
const excluded = ['Managed/Waiting', 'Managed/Measurement', 'Managed/RuntimeMaintenance'];
const active = Object.entries(a.Samples).filter(([key]) => key.startsWith('Managed/') && !excluded.includes(key));
const total = sum(active.map(([, count]) => count));
const allocated = sum(Object.values(a.Allocations));
const result = {
    Workload: { Channels: 32, Inputs: 4194307, Grid: [16, 16], Capacity: 4, InitialMembers: 1024,
        StoredStages: 128, Generations: 6, Workers: 8, ScanDwell: 2, SnapshotInterval: 3, TemporaryInterval: 2,
        HashScope: 'Global', TrackGenealogy: true, Processor: 'AMD Ryzen 9 7945HX', Runtime: runs[0].Runtime,
        GcMode: 'Workstation', GitHead: 'd6f0abf676b85fb2509cace49f66ff74d2aac264', DirtySourceManifest: 'source-hashes.json' },
    Runs: runs,
    ActiveManagedSamples: total,
    ActiveManagedShares: active.map(([name, count]) => ({ Name: name.slice(8), Count: count, Percent: 100 * count / total })),
    SampledAllocatedBytes: allocated,
    AllocationShares: Object.entries(a.Allocations).map(([name, bytes]) => ({ Name: name, Bytes: bytes, Percent: 100 * bytes / allocated })),
    AllocationEstimateErrorPercent: 100 * (allocated / runs[2].Measurement.AllocatedBytes - 1),
    TraceQuality: { EventsLost: a.EventsLost, AllocationTicks: a.AllocationTicks,
        MissingSampleStacks: a.MissingSampleStacks, MissingAllocationStacks: a.MissingAllocationStacks },
    GcIntervals: [...new Set(a.Collections.map(x => x.Type))].map(type => ({ Type: type,
        Count: a.Collections.filter(x => x.Type === type).length,
        Seconds: sum(a.Collections.filter(x => x.Type === type).map(x => x.DurationMSec)) / 1000 })),
    Heap: read('trace/final.json'),
    Verification: { FinalSnapshotsAndSummariesMatch: true, PermanentResumeMatches: true, SavedOutputComparisons: filesCompared,
        FrozenBuildFilesUnchanged: unchanged('build-hashes.json'), InputFilesUnchanged: unchanged('input-hashes.json'),
        ProductionSourceFilesUnchanged: unchanged('source-hashes.json') },
    Limitations: [
        'EventPipe samples managed thread time; the active classification removes identifiable waits and measurement work, but is not an exact kernel CPU partition.',
        'Native GC CPU is not isolated; GC collection intervals and stop-the-world pauses are wall time and may overlap other categories.',
        'Allocation ticks estimate cumulative traffic, not retained bytes. Peak working set is sampled every 100 ms.',
        'One early-evolution scan workload, not every toroidal family, a mature population, or exhaustive 32-bit inputs.',
        'Absolute timing varies across processes; no profiler speedup or overhead estimate is inferred.',
        'Heap category counts are live reachability for the final population and original seeds. Whole-process census bytes also include validation/persistence objects.' ]
};
fs.writeFileSync(path.join(root, 'summary.json'), JSON.stringify(result, null, 2) + '\n');
console.log(JSON.stringify({ verification: result.Verification, traceQuality: result.TraceQuality, cpuShares: result.ActiveManagedShares,
    allocationShares: result.AllocationShares, runs: runs.map(r => ({ name: r.Name, seconds: r.Measurement.Seconds, cpu: r.Measurement.CpuSeconds,
        allocatedGiB: r.Measurement.AllocatedBytes / 1073741824, peakMiB: r.SampledPeakWorkingSetBytes / 1048576 })) }, null, 2));
