# Evaluation performance

For WPF memory and playback measurements, see the [Grid viewer benchmark](GridPlayback/README.md).

## MaxPaths on the 20-channel MSUF_K grid at generation 500

The Diffuse replay used `Ls_cc-20 / Evo-MaxPaths / GridSize_128-c / pramsA`,
work item `94a37807-8645-9603-cb9d-24275d4ac555`. The saved generation-500
snapshot had 16,371 members in 16,384 pools. The run used Repl 0, one child
per parent, Lifespan 0, 329 suffix stages and MinPathCount 80.

Each trial ran in a fresh .NET 10 Release process with eight workers and
workstation GC. Both builds used the same dependencies and saved inputs.
The control used the model sources at `0a6c6a1`. The optimized build used
cached CE masks and copied active CEs only up to the evaluation cutoff.
Three pairs ran serially, alternating which build went first. Each process
resumed the saved snapshot through generation 506 without writing checkpoints.

| Measurement | Before | After | Reduction |
| --- | ---: | ---: | ---: |
| Wall time per generation | 15.24 s | 8.01 s | 47.4% |
| Wall time per parent | 931 µs | 489 µs | 47.4% |
| GC pauses per generation | 2.49 s | 0.39 s | 84.5% |
| Managed allocations per generation | 8.51 GB | 3.05 GB | 64.1% |
| Peak working set including load | 210.7 MiB | 189.0 MiB | 10.3% |

Per-generation measurements are the median of three trial averages for
generations 502–506. Generation 501 includes warm-up and the scheduled CE
cutoff adjustment. Including that step, median time for all six transitions
was 96.96 s before and 50.12 s after. Peak working set is the median process
high-water mark through generation 506. Allocation totals include memory
reclaimed during the generation.

| Pair | Before (s/generation) | After (s/generation) | Before peak (MiB) | After peak (MiB) |
| --- | ---: | ---: | ---: | ---: |
| 1 | 15.24 | 8.01 | 209.9 | 189.0 |
| 2 | 14.67 | 11.00 | 210.7 | 189.2 |
| 3 | 15.67 | 7.71 | 210.8 | 188.6 |

The optimized build was faster in each pair. Absolute times varied
substantially across sessions, so use these numbers for the paired comparison.
In separate verification runs the serialized populations and summaries
matched byte for byte at each generation from 501 through 504. Both builds
wrote identical temporary checkpoints at generation 502. The optimized
build resumed both checkpoints and reproduced the uninterrupted output
at generations 503 and 504.

## MSUF_K at generation 5,000 on Ls_cc-20

The mature-grid test uses the same work item and evolution settings as
the sparse-grid test below. It resumes the saved Diffuse population for
four generations, with one member per pool at capacity. Standard and Scan
use this same starting population and generation with their own schedules.
Standard migrates one member every two generations. Scan has dwell time two.
Diffuse keeps the saved seed of zero. The first step includes the scheduled
CE cutoff adjustment. There are no checkpoint writes in the timed interval.

### Results

The comparison uses the original reader and checkpoint before the change,
and the updated reader with a verified packed copy afterward. The table
reports medians of five trials. Time changes compare the two medians.

| Mode | Seconds before → packed | µs per member per generation before → packed | Time change | Packed faster in paired trials |
| --- | ---: | ---: | ---: | ---: |
| Standard | 32.95 → 15.18 | 577.4 → 266.0 | −53.9% | 5 of 5 |
| Scan | 11.16 → 13.24 | 173.2 → 205.4 | +18.6% | 2 of 5 |
| Diffuse | 12.42 → 14.10 | 192.7 → 218.8 | +13.6% | 3 of 5 |

Standard was faster in each pair. The size of that gain varied. The other
two modes showed mixed results. The timing ranges below make a long-run
speed estimate unreliable, particularly for Scan and Diffuse. No trials
were removed. The original three rounds were extended to five because the
same unchanged build varied by several times between runs.

| Mode | Original range (µs) | Packed range (µs) | Peak including load (MiB), original → packed | Sampled evolution peak (MiB), original → packed |
| --- | ---: | ---: | ---: | ---: |
| Standard | 254.3–1,012.8 | 213.8–445.8 | 2,742.6 → 178.4 | 2,630.2 → 149.6 |
| Scan | 154.4–207.5 | 109.1–370.7 | 2,736.8 → 178.3 | 2,612.6 → 156.9 |
| Diffuse | 141.2–731.8 | 122.1–413.0 | 2,731.1 → 178.4 | 2,612.6 → 157.7 |

Peak resident memory including load dropped by about 93.5% in each mode.
The live managed heap after loading and collection fell from about 903 MiB
to 22.6 MiB. In three additional compatibility runs the **updated build
reading the original checkpoint** peaked at 1,941.0 MiB (Standard),
1,941.2 MiB (Scan) and 1,938.2 MiB (Diffuse). The expansion of older
payloads during loading accounts for much of this difference. Only the
benchmark copy was re-encoded. The workspace checkpoint was unchanged.

All 33 runs agreed within their respective modes on each generation's
member count and the final summary digest. The first pair for each mode
also matched on the complete normalized final population, including the
lattice, evaluations and every stored model stage. These checks ran after
timing and memory capture.

### How to interpret the measurements

Each build ran once per mode in each of five rounds on a Ryzen 9 7945HX,
using fresh Release processes, eight workers and workstation GC. Mode order
rotated each round and build order alternated between pairs. Each trial
times the evolution call including validation, scheduling, first-use
expansion and member counting. Checkpoint input, pre-run GC, and verification
are excluded. Time per member is wall time divided by the sum of the four
starting population counts, independent of the number of children evaluated
or migrants reevaluated.

| Mode | 5,000 | 5,001 | 5,002 | 5,003 | 5,004 | Starting members summed across steps |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Standard | 16,140 | 16,139 | 12,393 | 12,391 | 10,572 | 57,063 |
| Scan | 16,140 | 16,008 | 16,123 | 16,165 | 16,143 | 64,436 |
| Diffuse | 16,140 | 16,008 | 16,112 | 16,175 | 16,168 | 64,435 |

The process peak is the Windows working-set high-water mark through the
end of evolution. The evolution-only peak is sampled every 10 ms, including
both endpoints, after a compacting collection clears temporary loading
objects. The working set can still contain pages retained from loading.
Sampling can miss very brief peaks. Live managed bytes and cumulative
allocations are separate measurements. All memory units use powers of two.

### Repeating the mature-grid benchmark

Use the two driver paths, work item and original snapshot from the
reproduction section below. The updated driver saves the same population
to a fresh benchmark directory and checks the round trip using normalized
model data. No workspace migration is needed.

```powershell
$out = "$root/matureRepeat"
dotnet $after $item encode-snapshot $snapshot "$out/compact"
$packed = (Get-ChildItem "$out/compact/Source/data/results/SorterPoolSet" -Filter "*.msgpack").FullName
$modes = "Standard", "Scan", "Diffuse"
foreach ($round in 0..4) {
    foreach ($offset in 0..2) {
        $mode = $modes[($round + $offset) % 3]
        $order = if (($round + $offset) % 2) { "New", "Old" } else { "Old", "New" }
        foreach ($version in $order) {
            $driver = if ($version -eq "New") { $after } else { $before }
            $file = if ($version -eq "New") { $packed } else { $snapshot }
            $check = @(if ($round -eq 0) { "check" })
            dotnet $driver $item measure-resume $mode $file 4 "$out/$($round+1)-$mode-$version.json" @check
            if ($LASTEXITCODE) { throw "Benchmark failed" }
        }
    }
}
foreach ($mode in $modes) {
    dotnet $after $item measure-resume $mode $snapshot 4 "$out/$mode-original-file.json"
}
```

## Compact 20-channel MSUF_K stages on Ls_cc-20

[MeasureMsufKPacked20.fs](MeasureMsufKPacked20.fs) reads the run parameters
and their exact setup outputs. These measurements used a copy of
`Ls_cc-20/Evo/GridSize_128/pramsA`, work item
`bf0539ac-d188-1307-f228-68af63da3343`. The 128×128 lattice started with
2,048 members, 329 suffix stages per member, and 59,049 sortable inputs.
The run uses capacity one, unlimited lifespan, MutationMod 0, Global
distinctness, no genealogy, and LCG with V2 mutation. Both modification
probabilities are 0.03. Each group of weights is 1, 0.1, 1.

The driver keeps the saved Diffuse seed of zero. For the other modes it uses
the same source and evolution parameters, with migration of one member every
two generations for Standard and dwell time two for Scan. Each Release
process uses eight workers and workstation GC. After two warmup generations
of Scan, it rotates the order of the three modes over three trials. Each
trial starts from the same input and runs six generations. The medians
exclude input loading, cache warmup, verification and checkpoint I/O.

| Mode | Elapsed seconds, old → packed | Time saved | CPU seconds, old → packed | Allocated MiB, old → packed |
| --- | ---: | ---: | ---: | ---: |
| Standard | 15.089 → 10.646 | 29.4% | 103.53 → 78.67 | 50,738 → 12,349 |
| Scan | 7.453 → 5.456 | 26.8% | 48.67 → 40.42 | 19,467 → 5,321 |
| Diffuse | 6.842 → 5.019 | 26.6% | 46.38 → 35.91 | 18,528 → 5,075 |

Allocated MiB measures cumulative managed allocations across workers.
These trials cover the initial sparse lattice. The separate generation
5,000 replay below checks correctness on a nearly full lattice.

Deserializing a second copy of the initial population added 116.61 MiB of
live managed data before packing and 4.86 MiB afterward, a reduction of 95.8%.
Its uncompressed MessagePack size fell from 67.94 MiB to 3.04 MiB. This
measurement excludes the shared 1.50 MiB comparator table and other process
memory. Reading the original expanded setup still has a conversion cost.
That first load allocated 624.7 MiB in the updated build and 587.3 MiB in
the original build. The updated reader can use compact payloads directly
on subsequent reads of newly saved data.

### Correctness checks

[ToroidalPacking.fs](ToroidalPacking.fs) compares each generation after
converting packed models to the original expanded DTO. This includes every
stored decision, even past the active CE cutoff. It separately compares the
encoded summary rows. The driver writes generation 2 through the temporary
snapshot API with pending summary rows and generation 3 through the permanent
database API. It then resumes from both builds' checkpoints using four workers
for temporary snapshots and one worker for permanent snapshots.

All 21 generation comparisons and 12 resumes matched, including the pending
summary rows. The checkpoint files have different encodings. The updated
reader accepts both, while older builds require the original format.

| Mode | Generation 2 temporary bytes, old → packed | Generation 3 permanent bytes, old → packed |
| --- | ---: | ---: |
| Standard | 10,869,169 → 4,959,947 | 8,602,875 → 2,688,149 |
| Scan | 11,625,419 → 4,929,924 | 10,283,664 → 2,897,849 |
| Diffuse | 11,653,984 → 4,938,085 | 9,254,477 → 2,591,828 |

An additional check used the actual generation 5,000 Diffuse checkpoint
`a44737cf-0fca-eab1-c974-a4ae10508c15.msgpack`. Both builds loaded 16,140
members and advanced to 16,008 members at generation 5,001. Population and
summary hashes matched at both generations. This check hashes the lattice
and batches of 256 pools to limit memory during the comparison.

### Reproduction with saved inputs

Use a copy of the project folder with the project definition, run parameters,
referenced setup outputs and the generation 5,000 snapshot. Keep the earlier
CLI Release output in `artifacts/CompactK20/old` and use fresh verification
directories. Each TIME line reports seconds elapsed, CPU seconds and total
allocated MiB.

```powershell
$root = "artifacts/CompactK20"
$project = "benchmarks/MsufKPacked20Benchmark.fsproj"
$item = "$root/fixture/runParameters/bf0539ac-d188-1307-f228-68af63da3343.msgpack"
$snapshot = "$root/fixture/data/results/SorterPoolSet/a44737cf-0fca-eab1-c974-a4ae10508c15.msgpack"
$old = (Resolve-Path "$root/old").Path
dotnet build $project -c Release "-p:ReferenceBuild=$old" -o "$root/driverOld"
dotnet build $project -c Release -o "$root/driverNew"
$before = "$root/driverOld/MsufKPacked20Benchmark.dll"
$after = "$root/driverNew/MsufKPacked20Benchmark.dll"
dotnet $before $item verify "$root/oldReplay"
dotnet $after $item verify "$root/packedReplay" "$root/oldReplay"
$oldFrames = dotnet $before $item replay-diffuse $snapshot
$newFrames = dotnet $after $item replay-diffuse $snapshot
Compare-Object $oldFrames $newFrames
dotnet $before $item measure
dotnet $after $item measure
```

## Packed 32-channel MSUF4 stages and expansion caching

[MeasureMsuf4Packed32.fs](MeasureMsuf4Packed32.fs) compares the three toroidal
evolution modes on the same deterministic 8×8 lattice with four members per
pool. The source has 256 models, 512 stored suffix stages each, and the 32-channel
four-stage PrefixA with 28,224 distinct outputs in Bitv512 tests. The stage
count is specific to this benchmark. It leaves application defaults unchanged.

The fixture uses LCG, weights 2.5/1/0.05, V2 mutation with both modification
probabilities at 0.03, MutationMod 1, Global distinctness, genealogy tracking,
and one child per parent. Standard migrates one member every two generations,
Scan uses dwell time two, and Diffuse uses seed 1770. The CE cutoff adjusts
every three generations. The earlier CPU profile below uses 4,194,307 inputs
and 128 stages. Evaluation costs a much larger fraction of time in that case.

### Evolution measurements

Release builds ran on a Ryzen 9 7945HX with eight workers and workstation GC.
Each process warmed up with two Scan generations and rotated the order of the
three modes over three trials. The table reports medians over six trials per
build and mode, using separate processes in baseline, packed, packed, baseline
order. Each trial runs six generations, excluding source creation, checkpoint
I/O and verification. Allocations measure cumulative managed allocation traffic.

| Mode | Elapsed seconds, old → packed | Time reduction | CPU seconds, old → packed | Allocated MiB, old → packed |
| --- | ---: | ---: | ---: | ---: |
| Standard | 4.694 → 3.497 | 25.5% | 29.71 → 22.82 | 18,688 → 3,929 |
| Scan | 3.233 → 2.311 | 28.5% | 20.13 → 15.63 | 10,148 → 2,365 |
| Diffuse | 2.935 → 2.031 | 30.8% | 18.54 → 13.88 | 10,114 → 2,356 |

Elapsed times varied considerably. For example, baseline Standard ranged
from 4.27 to 18.90 seconds, while packed Standard ranged from 2.98 to 4.02.
All samples are included. An earlier six-trial comparison before the display
and activator changes gave reductions of 42%, 37%, and 39% respectively.
Allocation reductions were consistent across both comparisons, at 79% for
Standard and 77% for Scan and Diffuse.

Deserializing a second copy of the starting population added approximately
46.24 MiB of live managed data before packing and 0.62 MiB afterward. Its
uncompressed MessagePack representation fell from 19.59 to 0.46 MiB. These
figures exclude the shared expansion cache, transient buffers, and other
process memory. The cache holds up to 262,144 expansions (about 48 MiB when
full on x64), with separate small tables for unfolding choices.

On a full 512×512 lattice with four members per pool and 512 stored stages,
the packed stage bytes alone would occupy 1.50 GiB per population. This
benchmark does not establish the peak RAM of that run. Peak usage also
depends on overlapping populations, genealogy, evaluation and checkpoint I/O.

### Checkpoints and replay

The driver compares generation 0 through 6 for every mode. It converts only
the genotype representation back to the expanded DTO for comparison, then
hashes the complete population and separately encoded summary rows. All 21
generation comparisons matched the baseline, including IDs, inactive stages,
evaluations, pool ordering, cutoffs, lineage and lattice positions.

For each mode, both the old and new files resumed through generation 6.
Generation 2 used a temporary checkpoint with pending summaries and four
workers. Generation 3 used a permanent checkpoint and one worker. All 12
resumes reproduced every remaining generation and the pending rows matched.
The new format requires an updated reader. The existing files stay readable.

| Mode | Generation 2 temporary bytes, old → packed | Generation 3 permanent bytes, old → packed |
| --- | ---: | ---: |
| Standard | 3,516,112 → 344,362 | 3,892,418 → 346,061 |
| Scan | 3,911,506 → 424,194 | 3,902,082 → 436,212 |
| Diffuse | 3,910,655 → 425,108 | 3,897,881 → 394,257 |

### Reproduction

Run from the repository root. Place the unmodified Release CLI output from
commit `af3a4a6` in `artifacts/Compact32/old` before building the candidate.
Use fresh verification directories. The comparison reads the baseline files.
Each TIME line gives elapsed seconds, CPU seconds, and allocated MiB.

```powershell
$root = "artifacts/Compact32"
$project = "benchmarks/Msuf4Packed32Benchmark.fsproj"
$old = (Resolve-Path "$root/old").Path
dotnet build $project -c Release "-p:ReferenceBuild=$old" -o "$root/driverOld"
dotnet build $project -c Release -o "$root/driverNew"
$before = "$root/driverOld/Msuf4Packed32Benchmark.dll"
$after = "$root/driverNew/Msuf4Packed32Benchmark.dll"
dotnet $before verify "$root/baseline"
dotnet $after verify "$root/candidate" "$root/baseline"
foreach ($driver in $before, $after, $after, $before) {
    dotnet $driver measure
}
```

## Toroidal pool scheduling, selection, and directional caches (2026-12-09)

Toroidal-standard now evolves pools concurrently when the pool count is at least
the configured worker count. Both local evolution and migration destinations
hold one CPU lease per phase, with sequential inner evaluation and a full join
before global filtering or observation. A few pools retain inner parallelism.
Scan and diffuse retain their existing pool scheduling.

The shared selection code uses one ranked candidate buffer, cached scores, and
direct oldest-hash representative selection. Tiny pools avoid a local dictionary;
larger pools use hash-to-slot lookup. A run reuses its global hash dictionary,
clears member references after each pass, and reuses unchanged survivor arrays.
Oldest selection remains birthday then member ID; survivor ranking remains
recovery count, score, mutation cursor priority, then ID. Pool ID still breaks
global-copy ties. Parent and migration export ordering remains score then ID.

Scan/diffuse precompute both directions on every axis. Four 64×64 index arrays
contain **64 KiB** of index data, plus array headers. The engine selects an
existing array when direction changes; public helpers return independent copies.
These optimizations share the existing engine and cover both MSUF4 and MSRS.

### Full evolution benchmark

The baseline already includes 16-channel MSUF4 stage sharing and expansion
caching from the preceding benchmark below. Only `Sortopia.Evaluation.dll` and
its symbols differ between the frozen builds. This comparison isolates the
incremental scheduling, selection, and neighbor-cache changes.

The saved 16-channel MSUF4 fixture has a 64×64 grid, capacity four, and 12,507
initial members. Each run evolves generations 900–906 with eight workers,
Global hash filtering, genealogy enabled, mutation mod one, one child per parent,
parent fraction one, and cutoff adjustment every ten generations. Scan uses
dwell ten; diffuse uses LCG/seed 42; standard migrates one member every five
generations, exercising the exchange at generation 905. Standard and diffuse
use the same saved population as controlled comparison workloads.

The host has 32 logical processors and .NET 10.0.14. Three alternating pairs per
mode run in fresh Release processes, each warming one generation. Timed evolution
includes run preparation such as neighbor precomputation, but excludes fixture
loading, input preparation, warmup, verification, and checkpoint serialization.
Peak working set is the process peak through the end of evolution, including
loading/warmup, sampled before final result serialization.

Medians (before → after):

| Mode | Elapsed seconds | Process CPU seconds | Allocated MiB | Peak working set MiB |
| --- | ---: | ---: | ---: | ---: |
| Standard | 18.87 → 9.49 | 59.13 → 58.17 | 32,872 → 31,159 | 3,276 → 3,276 |
| Scan | 6.15 → 6.23 | 36.36 → 36.58 | 26,145 → 26,072 | 3,276 → 3,292 |
| Diffuse | 8.92 → 6.74 | 54.11 → 40.03 | 26,133 → 26,059 | 3,276 → 3,276 |

| Mode | Before elapsed range | After elapsed range |
| --- | ---: | ---: |
| Standard | 14.67–18.96 s | 7.18–10.20 s |
| Scan | 5.54–12.24 s | 6.03–10.18 s |
| Diffuse | 6.22–10.98 s | 5.76–9.10 s |

Standard is **1.99× faster at the median**, with **49.7% lower elapsed time**,
**5.21% less allocation**, and essentially unchanged CPU time and peak memory.
Every paired standard trial improves. This supports better CPU utilization from
pool scheduling, rather than substantially less evaluation work. Scan and diffuse
do not show a consistent runtime improvement: their ranges overlap, and two of
three diffuse pairs are slightly slower despite the lower aggregate median.
Their allocation savings are consistent at **73.6–74.1 MiB**, about **0.28%**.
These measurements describe this many-small-pool, 16-channel workload; they do not
establish a speedup for the evaluation-heavy 32-channel workload below.

### Selection and direction lookup in isolation

`MeasureToroidalSelection.fs` runs 100,000 prunes per case and 2,000 direction
changes on a 64×64 grid, using identical harnesses with the frozen assemblies.
Selection uses fixed four-channel evaluations with duplicate hashes, birthday,
score, and cursor ties, with capacity four. The 8/64 counts below include all
candidates before eligibility filtering. All selected IDs, their order, and
neighbor checksums match across three alternating pairs.

| Selection case | Before bytes/prune | After bytes/prune | Reduction |
| --- | ---: | ---: | ---: |
| 8 candidates, Local | 1,064 | 464 | 56.4% |
| 8 candidates, None | 2,016 | 552 | 72.6% |
| 64 candidates, Local | 17,144 | 3,024 | 82.4% |
| 8 candidates, Local recovery | 2,784 | 544 | 80.5% |

These allocation figures use the `micro-fixedjit` cohort, with tiered compilation
disabled for both microbenchmark processes. The initial default-tiering cohort
is retained in `micro-comparison`; its recovery timings varied substantially,
while allocation reductions were consistent. Neither microbenchmark setting is
applied to production or the full evolution benchmark.

An internal direction change previously allocated **147,480 bytes**. The cached
lookup has no per-call allocation after preparation; the entire 2,000-call loop
allocates only the fixed measurement overhead. Precomputation is excluded from
this isolated lookup measurement and included in full evolution timings. The
six-generation scan workload does not cross its next axis switch at 910; the
isolated measurement and direction tests cover changes across all four directions.

### Compatibility verification and reproduction

All **75 per-generation state/summary comparisons**, including **12 fresh-process
checkpoint resumes**, pass. Each mode compares every generation with the frozen
baseline and complete serialized snapshots at generations 902, 903, and 906.
The candidate resumes both baseline and candidate permanent-boundary (903) and
mid-interval (902) payloads; candidate-origin resumes use one worker instead of
eight. All **18 timed final snapshots and summaries** also match. These comparisons
include evaluations, member order, cursors, model identities, and genealogy.

The Release evaluation suite passes **306/306**, including 360 randomized
selection-policy comparisons, all hash scopes, recovery/ties, unequal cutoffs,
worker budgets, cancellation, migration joins, and public neighbor-array isolation.
The FileDb suite passes **385/385**, covering persisted contracts and checkpoint
handling. The normal Release CLI builds without warnings; its evaluation DLL
matches the measured candidate. All 13 fixture files and both 75-file frozen
build manifests were rehashed unchanged after the benchmark.

Artifacts are in `artifacts/toroidal-pool-optimization-20261209`: `summary.json`,
`comparison/measurements.json`, `comparison/verified.json`, logs and checkpoint
payloads, frozen builds and hash manifests, `integrity.json`, and both microbenchmark
cohorts. `Analyze.js`, `RunMicro.ps1`, and `AnalyzeMicro.js` reproduce the summaries
and isolated comparisons. Reproduce full evolution with a fresh output directory:

```powershell
./benchmarks/BenchmarkToroidalStages.ps1 `
  -Baseline artifacts/toroidal-pool-optimization-20261209/baseline `
  -Candidate artifacts/toroidal-pool-optimization-20261209/candidate `
  -Fixture artifacts/toroidal-scan-parallel-20261205/fixture-latest `
  -WorkItem 4031e6f2-39e4-7839-4c08-98b815305a54 `
  -Output artifacts/toroidal-pool-optimization-20261209/repeat `
  -Workers 8 -Generations 6 -Repetitions 3
```

## 32-channel MSUF4 toroidal CPU and memory profile (2026-12-09)

Evaluation dominates this workload: **99.35% of active managed samples**. Stage
expansion contributes **0.40% of those samples but 58.18% of allocation traffic**.
Expansion caching therefore primarily targets allocation churn here. Substantial
execution-time improvements would require improving evaluation. This profile
does not introduce any production implementation changes.

### Workload and measurements

The representative workload is toroidal **scan**, with a 16×16 lattice, four
members per pool, 1,024 initial models, 128 stored MSUF4 stages, and eight workers.
It evaluates 4,194,307 fixed binary inputs in 8,193 Bitv512 blocks, including a
partial final block. These are distinct outputs of an adjacent-pair prefix,
reused from the model-independent 32-channel input fixture in
`artifacts/msrs-inputs-20261127/fixtures/cc-32`. They are a subset, not exhaustive
32-bit inputs. The 16-comparator prefix is attached to every model and already
applied to the inputs.

Generation uses deterministic IDs, LCG, and normalized Ortho:Para:Self weights
2.5:1:0.05. Mutation uses V2, seed/modification rates 0.03, the same weights,
mutation mod 1, one child per parent, parent fraction 1, and new-mutant priority.
Hash scope is Global; genealogy is enabled. CE-stage selection uses stage weight
1.1, filters unsorted candidates, and disables reflection/crossing penalties.
The cutoff adjusts every two generations at sorted fraction 0.99. Scan dwell is
two generations. Permanent checkpoints and summary batches occur at generations
0, 3, and 6; temporary checkpoints occur at 2 and 4. All writes use the production
`EvolutionSampler`, `FileRunDatabase`, and `TemporarySnapshots` implementation.

This is an early-evolution workload, not an evolved saved 32-channel population.
Membership changes from 1,024 to 706; final raw CE cutoffs range from 1,199 to
2,063. The host is an AMD Ryzen 9 7945HX, 32 logical processors, .NET 10.0.14,
workstation GC. Each process warms one generation. Input loading, initial
population evaluation, warmup, verification hashes, and the diagnostic heap walk
are outside the measured evolution interval. That interval includes checkpoint
serialization, compression, validation, file flushes, and final sampler completion.

| Trial | Elapsed seconds | Process CPU seconds | Allocated GiB | GC pause seconds | Sampled peak working set MiB |
| --- | ---: | ---: | ---: | ---: | ---: |
| Unprofiled 1 | 363.76 | 2,632.56 | 11.587 | 1.478 | 441.91 |
| Unprofiled 2 | 241.04 | 1,709.47 | 11.582 | 0.985 | 535.29 |
| Profiled | 238.22 | 1,583.25 | 11.582 | 1.045 | 409.41 |

Absolute timings vary substantially across fresh processes. All trials are
retained; no profiler speedup or overhead estimate is inferred from this order.
The initial population was prepared separately in 61.03 elapsed / 489.23 CPU
seconds, allocating 2.28 GiB with 0.242 seconds of GC pauses.

### Execution and allocation attribution

| Component | Active managed samples | Sampled allocated GiB | Allocation share |
| --- | ---: | ---: | ---: |
| Evaluation, preparation and metric construction | 99.355% | 2.054 | 17.65% |
| MSUF4 stage expansion | 0.405% | 6.769 | 58.18% |
| Mutation, including mutant IDs | 0.029% | 0.218 | 1.88% |
| Remaining sorter materialization and identity hashing | 0.105% | 1.268 | 10.90% |
| Checkpointing | 0.030% | 1.145 | 9.84% |
| Other evolution/runtime work | 0.076% | 0.171 | 1.47% |
| Measurement sampler | excluded | 0.010 | 0.09% |

These are **managed thread-time sample shares, not an exact kernel CPU partition**.
Identifiable waits, the memory sampler, and timer/gate maintenance are excluded
from the active denominator. Evaluation is 98.08% even before those exclusions.
The dominant stack is `CeBlockOpsBitv512.evaluateNetworks`; expansion allocations
come from uncached unfolding, permutation/orbit construction, and suffix iteration.
The classifier assigns each sample/allocation to one category, checks mutation
before expansion, and restricts checkpoint attribution to its marked thread.
Materialization outside the expansion iterator is shown separately.

The trace has 298,276 active managed samples and 108,244 allocation ticks, with
**zero lost events and zero missing sample/allocation stacks**. Allocation ticks
estimate 11.635 GiB, 0.46% above the process allocation counter; their category
figures are estimates of cumulative traffic, not simultaneous resident memory.
Native CPU work is not resolved by this managed sampling method. In particular,
native GC CPU cannot be isolated accurately from these samples.

Checkpoint callbacks were also measured directly with process CPU and allocation
counters. Across the unprofiled runs they consumed **2.06–2.23 CPU seconds**,
**1.46–1.60 elapsed seconds**, and **1.145 GiB allocated**. This includes summary
files, temporary checkpoints, and the sampler's final cached-output validation.
Thus managed checkpoint samples alone understate total checkpoint cost. The
compressed generation-six snapshot is 2.65 MiB.

GC pauses total **0.985–1.478 seconds**, approximately **0.41% of elapsed time** in
the unprofiled runs. The traced run has 677 nonconcurrent collection intervals
totaling 0.924 seconds, three foreground intervals totaling 0.047 seconds, and
nine background intervals totaling 0.504 seconds. These are wall-time intervals,
not CPU seconds; background work and checkpoint costs can overlap. The additional
12.03 seconds of `SuspendOther` in the trace are kept separate from GC pauses.
GC is a small cost in this workload despite high allocation volume.

### Retained and peak memory

A suspended-process ClrMD walk counts each reachable object once, without
invoking array-copying getters. The final live population retains:

| Reachable content | MiB |
| --- | ---: |
| Models and their shared stages | 7.826 |
| Compact evaluation records | 0.070 |
| Population metadata, lattice and genealogy | 0.162 |
| **Final population total** | **8.059** |
| Additional original seed models still held by the driver | 42.591 |
| Additional original seed evaluations | 0.136 |

The final models have 90,368 stage references but only 28,920 distinct stage
objects: ordinary ancestry sharing already applies to unchanged 32-channel
stages. The prepared inputs contain approximately 16 MiB of bit data, plus
block/array overhead. The loaded managed heap after warmup/full GC is 85.8 MiB.
The census's whole-process managed total also includes persistence and final
verification objects; it is not used as the population size above.

Across unprofiled runs, sampled resident memory peaks at **442–535 MiB**, private
bytes at **410–514 MiB**, and committed managed heap at **379–479 MiB**. The
100 ms sampler can miss brief peaks. GC heap commitment includes space available
for reuse, not just reachable objects. Checkpoint allocations are temporary
traffic and are already included in the process totals.

### Verification and reproduction

The two unprofiled runs and the traced run produce identical complete final
MessagePack payloads and summary hashes. All six permanent saved outputs match
byte-for-byte across those runs. A fresh process resumes the production generation
three checkpoint in an isolated copy of its completed output set; its final
snapshot and summary match the uninterrupted runs. Each run also verifies
the final snapshot serialization round trip. Frozen production assemblies,
source files and input files are checked against their SHA-256 manifests.

Artifacts are in `artifacts/msuf4-32-profile-20261209`: `summary.json`, each trial's
`result.json`/`memory.json`, `trace/profile.nettrace`, `trace/analysis-final.json`,
`trace/final.json`, frozen binaries/source, and manifests. The initial exploratory
resume directory contains a failed harness setup with no completed measurement;
the verified continuation is `resume-g3-verified`.

Build `benchmarks/Msuf4Profile.fsproj` in Release. Run its executable from the
repository root with `fixture <fresh-fixture-folder> <same-folder>`, then
`measure <fresh-output-folder> <fixture-folder>`. For resume, use
`resume <fresh-output-folder> <fixture-folder> <saved-production-checkpoint>`;
the driver copies only earlier completed outputs into the new folder.

`benchmarks/Msuf4HeapInspector.csproj` builds the external collector. Its arguments
are `<benchmark-exe> unused <trace-output-folder> final <arguments.json> trace`.
The JSON argument array is `["heap", "<fresh-profile-output>", "<fixture>"]`.
It starts the child suspended for EventPipe attachment, captures CLR allocation/
GC events and managed samples, and stops tracing before the heap census.
`DiagnosticsToolPath` can point to another local dotnet-dump tool directory.

Build `benchmarks/ProfileMsuf4Trace/ProfileMsuf4Trace.csproj` (its `TraceToolPath`
can point to another local dotnet-trace tool directory), then pass the trace path
and an output JSON path to its executable. Finally run
`node benchmarks/SummarizeMsuf4Profile.js <artifact-root>` to verify hashes and
produce the consolidated report for the named trial directories.

## Bounded 16-channel MSUF4 stage sharing and expansion caching (2026-12-09)

Implemented the bounded-stage prototype in production for conventional 16-channel
MSUF4 models. A collision-free base-three index addresses at most 2,187 immutable
stage values. Model construction, including checkpoint loading, shares equal
stages; mutation consumes the original random draws before sharing changed stages.
Unchanged stages keep their existing reference without another cache lookup.
Each cached stage expands lazily once, with thread-safe publication and private
comparator arrays. Other widths and nonstandard unfolding shapes retain ordinary
expansion. Model identities, prefixes, comparator order, selection, genealogy,
function versions, and serialized formats are unchanged.

### Toroidal measurements

The final comparison uses the frozen 64×64 scan fixture from 2026-12-05, work item
`4031e6f2-39e4-7839-4c08-98b815305a54`: 4,096 pools, capacity four, 12,507 starting
members, 16 channels, and generations 900–920. The same saved population, tests,
mutation settings, Global hash filtering, and genealogy tracking feed each family.
There is one child per parent, parent fraction 1, mutation mod 1, and cutoff
adjustment every ten generations. Scan uses dwell time 10; standard uses migration
interval 5/count 1; diffuse uses LCG with grid seed 42. Standard and diffuse are
controlled workloads using this common starting population, rather than separate
saved project configurations.

Each family has three alternating baseline/candidate pairs in fresh Release
processes, with eight workers on 32 logical processors and .NET 10.0.14. Both builds
warm one generation. The harness DLL is identical; only the permutation and sorting
model assemblies differ. No task-initiated build, test, profiler, or other benchmark
runs alongside the measured trials. Values below are medians of all three trials.

| Toroidal MSUF4 mode | Evolution seconds, before → after | Time reduction | Cumulative allocated GiB, before → after | Peak working set GiB, before → after |
| --- | ---: | ---: | ---: | ---: |
| standard | 70.08 → 49.94 | 28.7% | 171.96 → 88.01 | 5.85 → 3.20 |
| scan | 36.70 → 18.64 | 49.2% | 144.88 → 83.98 | 5.85 → 3.20 |
| diffuse | 31.88 → 18.85 | 40.9% | 144.70 → 83.85 | 5.85 → 3.20 |

| Mode | Before seconds, min–max | After seconds, min–max | Median CPU seconds, before → after |
| --- | ---: | ---: | ---: |
| standard | 67.71–84.10 | 40.59–67.05 | 175.33 → 149.08 |
| scan | 36.28–36.96 | 17.43–18.82 | 169.63 → 115.31 |
| diffuse | 31.83–35.98 | 17.63–19.10 | 151.13 → 114.00 |

Standard has substantial runtime variation. These three-trial medians describe
this workload; they are not a universal speedup estimate. Every optimized trial
finished faster than its paired baseline and produced the expected final hashes.

The loaded live managed heap, measured after a full diagnostic GC and before
warmup, falls from approximately **2,569.9 MiB to 93.9 MiB (96.3%)**. This includes
the loaded population and prepared inputs, not an exclusive model-object census.

Evolution timing excludes file loading, SIMD preparation, warmup, verification,
and final serialization. The timed observer does no reporting I/O. Peak working
set is sampled **before final serialization** and includes loading and warmup;
it is not a bound on complete jobs with checkpoint writes. Allocation totals are
traffic over twenty generations, not resident memory. Serialization still writes
the complete unchanged model values, so its transient memory is not eliminated by
stage sharing. Long-run behavior, other grid sizes, and overlapping jobs were not
benchmarked here.

### Results and checkpoint verification

All three families match at every generation: **63 generation-state and summary
comparisons**, including member/model IDs, mutation cursors, scores, cutoffs,
lattice state, and genealogy. Complete MessagePack snapshot payloads at generation
909 (between permanent boundaries), 910, and 920 have identical SHA-256 hashes
between builds. All **18 timed runs** also match their expected final snapshot
and summary hashes.

All **12 fresh-process restart checks** pass. For each family, the optimized build
loads both pre-change and newly saved checkpoints at generations 909 and 910 and
continues to 920. Pre-change checkpoints resume with eight workers; newly saved
checkpoints resume with one. Every resumed state and summary matches the
uninterrupted baseline, including the permanent boundary and final snapshot:
**138 resumed-generation comparisons**, or **201 comparisons** including the
full-run checks. Temporary-boundary checks persist the population payload directly;
they test unre-based history across a boundary. Production checkpoint envelopes
and temporary-file handling are also covered by the file-storage test suite.

The Release solution build passes with no warnings or errors. **977 tests pass**:
206 model, 93 permutation, 293 evaluation, and 385 file-storage tests. New model
tests exhaust all 2,187 stages across nine prefix/cutoff cases, verify sharing
after serialization and mutation, exercise concurrent publication and immutable
public accessors, and check ordinary expansion at 4/8/32 channels and unusual
step shapes. The concurrent-publication case also passes alone in a fresh process.

The frozen fixture is read-only; no existing workspace results or checkpoints are
rewritten. Before/after fixture hashes and frozen build manifests are retained
with the benchmark artifacts.

### Artifacts and reproduction

Artifacts are under `artifacts/msuf4-stage-cache-20261209`. The final comparison is
`comparison-v2`, using `baseline` and `candidate-v2`; `summary.json` contains
medians, ranges, CPU time, allocations, memory, and verification counts. Raw logs,
measurements, checkpoint payloads, build hashes, fixture hashes, and test results
are retained. An exploratory earlier candidate and its completed measurements
remain separately in `candidate`/`comparison`; the final cohort above uses only
the refined build that skips unchanged-stage lookups.

Re-run the frozen builds with a fresh output directory:

```powershell
./benchmarks/BenchmarkToroidalStages.ps1 `
  -Baseline artifacts/msuf4-stage-cache-20261209/baseline `
  -Candidate artifacts/msuf4-stage-cache-20261209/candidate-v2 `
  -Fixture artifacts/toroidal-scan-parallel-20261205/fixture-latest `
  -WorkItem 4031e6f2-39e4-7839-4c08-98b815305a54 `
  -Output artifacts/msuf4-stage-cache-repeat `
  -Workers 8 -Generations 20 -Repetitions 3
```

## Optimized genealogy with temporary checkpoints every 100 generations

Retested on 2026-11-29 using the unchanged optimized Release assemblies from the
serialization comparison below. Every workload now runs **1,000 generations**,
with temporary recovery checkpoints scheduled every **100** generations. The saved
interval sweep is **50, 100, 200, 500, 1,000**, with tracking both off and on.

For a schedule with distinct temporary and saved checkpoints, **start with a saved
interval of 200 generations**. Among tested intervals, 100 has the lowest measured
checkpoint/reporting cost for independent lineages, but makes every scheduled
checkpoint permanent. At 200, that cost is only about 60 ms higher per 1,000
generations. Whole-run variation prevents identifying a precise universal optimum;
the recommendation balances checkpoint work and permanent snapshot count.

### Optimized genealogy on/off comparison

These are pooled medians at saved interval 100. There are three samples per mode
for each workload, plus four confirmation samples per mode for independent MSRS
at intervals 100 and 200. All **88 measured runs** are retained; none are excluded.
The two cohorts remain separately available as well as in the combined report.

| Workload | Samples per mode | Total seconds, off → on | Checkpoint/reporting ms, off → on | Cumulative allocated MB, off → on |
| --- | ---: | ---: | ---: | ---: |
| Branching MSRS | 3 | 4.579 → 4.632 | 182 → 192 | 3,274.6 → 3,284.5 |
| Independent MSRS | 7 | 8.306 → 8.283 | 311 → 472 | 5,237.3 → 5,425.4 |
| Independent MSUF4 | 3 | 8.175 → 8.402 | 315 → 462 | 6,555.0 → 6,743.5 |
| Larger test set | 3 | 28.510 → 28.917 | 252 → 268 | 5,774.6 → 5,784.1 |

The small whole-run differences are noisy, not precise estimates of tracking's
slowdown. In particular, independent MSRS initially measured 8.117 → 8.489 seconds,
but the confirmation measured 9.186 → 8.122. Across both cohorts its ranges are
7.325–13.944 seconds off and 7.896–10.124 on; the pooled near-zero difference does
**not** imply that genealogy accelerates evolution. Checkpoint cost and allocation
show its extra work more clearly: about 162 ms and 188.1 MB of cumulative allocation
at interval 100 for independent MSRS. Allocation is traffic over the entire run,
not resident or peak RAM.

### Optimized saved snapshot interval sweep

Independent MSRS retains 128 distinct lineages. Medians below include the
confirmation at 100 and 200; the other intervals have three samples per mode.
Written MB includes permanent snapshots, summaries, and each temporary overwrite.

| Saved interval | Total seconds, off → on | Checkpoint/reporting seconds, off → on | Written MB, tracking on | Permanent / temporary snapshot writes |
| --- | ---: | ---: | ---: | ---: |
| 50 | 7.954 → 8.060 | 0.537 → 0.660 | 10.15 | 21 / 0 |
| 100 | 8.306 → 8.283 | 0.311 → 0.472 | 9.81 | 11 / 0 |
| 200 | 7.932 → 8.574 | 0.283 → 0.531 | 14.51 | 6 / 5 |
| 500 | 7.612 → 8.377 | 0.318 → 0.817 | 28.51 | 3 / 8 |
| 1,000 | 7.627 → 8.807 | 0.325 → 1.244 | 51.78 | 2 / 9 |

The independent confirmation preserves the checkpoint trend: tracked medians are
0.449 seconds at 100 and 0.508 at 200, versus 0.472 and 0.531 in the initial sweep.
The lowest whole-run median happens to be at 50, but its checkpoint cost is higher
and the runtime variation is too large to establish a throughput optimum. At
500/1,000, repeatedly serializing long surviving histories clearly increases
checkpoint work and write traffic. Tracking off removes this history growth;
its checkpoint cost is broadly flat over 100–1,000.

Branching MSRS discards most branches, so its genealogy grows much more slowly:

| Saved interval | Total seconds, off → on | Checkpoint/reporting seconds, tracking on | Written MB, tracking on |
| --- | ---: | ---: | ---: |
| 50 | 4.804 → 4.759 | 0.331 | 0.435 |
| 100 | 4.579 → 4.632 | 0.192 | 0.272 |
| 200 | 4.568 → 4.551 | 0.170 | 0.308 |
| 500 | 4.675 → 4.538 | 0.177 | 0.397 |
| 1,000 | 4.584 → 4.525 | 0.157 | 0.521 |

For branching, 200–1,000 are close: the tracked total medians differ by only 26 ms,
and their observed ranges overlap. Saving every 500 or 1,000 can be reasonable
when reducing permanent file count matters more than inspection granularity.
There is no evidence here for a single exact interval that optimizes all workloads.

At all tested saved intervals of at least 100, exactly 11 snapshots are written
over the run, including generation zero. Longer saved intervals replace permanent
writes with temporary writes; they do not reduce that count. Temporary writes
retain ancestry from the previous permanent snapshot. For the independent case,
the final history has `128 * savedInterval` nodes: 0.410 MB of nodes at 100,
0.819 MB at 200, 2.048 MB at 500, and 4.096 MB at 1,000 (32 bytes per node).
These exclude member fields, models, and transient serialization buffers. Live-heap
difference estimates were noisy, sometimes negative, so they are not used to
claim measured peak-memory changes.

Thus **100 is the measured checkpoint-cost minimum for independent lineages;
200 is the practical starting point when the saved interval must exceed the
100-generation recovery interval**. With tracking off, or with strongly shared
ancestry, choose a longer interval if fewer permanent files are more valuable.
Application defaults and existing run settings are unchanged.

### Method, verification, and reproduction

The fixtures use seed 42, mutation mod 17, one evaluation worker, no retained
parents, and no distinct-hash filtering. Branching MSRS has eight channels, 32
members, three children per parent, six stages, and 256 exhaustive test inputs.
Independent MSRS and MSUF4 have 128 members and one child, otherwise the same size.
The larger-test MSRS case has 16 channels, 32 members, three children, 12 stages,
and 65,536 exhaustive inputs. Only the two MSRS eight-channel fixtures have a full
interval sweep; the other two are interval-100 on/off controls.

Each case runs in its own process on .NET 10.0.14 with server GC, four visible
processors, `DOTNET_TieredCompilation=0`, and
`DOTNET_GCDynamicAdaptationMode=0`. These are benchmark-only settings. All paths
are warmed up; configuration order reverses on alternate trials. The confirmation
uses a fresh process and four trials. No task-initiated build, test, profiler, or
other benchmark runs concurrently. All allocation counters were valid.

Timing includes evolution, validation, production `EvolutionSampler` observation,
and completion. Actual `FileRunDatabase`/`TemporarySnapshots` writes use compression,
checksums, atomic publication, and disk flushes. Checkpoint/reporting timing also
includes summary sampling every generation, summary writes, and final-result
verification; it is not an isolated serialization microbenchmark. Input/model
preparation, seed evaluation, and the additional correctness checks are outside
measured timing. Earlier populations are not retained in measured runs.

Warmup verifies every observed population and permanent ancestry anchor for every
configuration. Every permanent checkpoint is loaded and checked; the penultimate
permanent checkpoint and latest temporary checkpoint, when present, resume to
identical full final snapshot bytes. Every temporary write during warmup round-trips
with its pending summaries. Every measured run checks the final population and exact
temporary-write count; final snapshot hashes agree across repetitions and cohorts.
A separate small smoke run checks non-aligned intervals (temporary 2, saved 2/3/6).

All measured DLLs match the previously validated optimized build and the current
CLI output, before and after measurement. No production code or snapshot format
changed in this retest. The preceding Release build and 376 unit tests were not
rerun; this task changes the benchmark harness and documentation only.

Artifacts are under `artifacts/genealogy-temp100-20261129`: `runs` contains the
72-sample sweep, `confirmation` the 16 additional samples, and `combined` the full
88-sample measurements and summary. The original per-cohort reports, logs,
checkpoint files, frozen DLLs, hashes, source copies, and `final-verification.json`
are retained. Reproduce with a fresh output folder:

```powershell
./benchmarks/BenchmarkGenealogyIntervals.ps1 `
  -AssemblyFolder artifacts/genealogy-temp100-20261129/optimized `
  -Output artifacts/genealogy-temp100-repeat

./benchmarks/BenchmarkGenealogyIntervals.ps1 `
  -AssemblyFolder artifacts/genealogy-temp100-20261129/optimized `
  -Output artifacts/genealogy-temp100-confirm-repeat `
  -SavedIntervals 100,200 -Repetitions 4 `
  -SweepCases independent-msrs -ComparisonCases ''
```

## Genealogy serialization optimization

Measured on 2026-11-29 against frozen copies of the preceding configurable-tracking
build. Only `Sortopia.Evaluation.dll` and `Sortopia.Evaluation.Serialization.dll`
differ between the two measured builds; all other DLL hashes match. Both builds
track survivor ancestry from the preceding **permanent saved snapshot**. Temporary
checkpoints overwrite the recovery file without rebasing that ancestry.

The optimization preserves member IDs, root/birth ordering, MessagePack fields,
snapshot version 3, compression, and output identities. Member-ID regeneration
uses the original 39 canonical bytes and SHA-256, with stack buffers instead of
boxed lists, streams, and allocated byte arrays. Traversal indexes point into one
birth buffer; sorting compares fields directly instead of allocating tuple keys;
birth DTOs are value records with the same wire encoding. There is no persistent
serialization cache, added history field, or retention of discarded branches.

### Serialization measurements

These measurements repeatedly encode an already-built final snapshot through the
production `SorterPoolSetDto.fromDomain` and MessagePack serializer. They include
validation, history flattening, DTO conversion, and encoding; they exclude model
evolution, compression, and I/O. Each build has six timed samples across two fresh
processes, with 20–1,000 encodes per sample according to history size. The table
shows medians; MB denotes decimal MB of cumulative allocation **per encode**, not
resident or peak RAM.

| Workload | Saved interval | Births | Encoding ms, before → after | Time reduction | Allocated MB, before → after |
| --- | ---: | ---: | ---: | ---: | ---: |
| Branching MSRS | 100 | 343 | 0.580 → 0.217 | 62.6% | 0.758 → 0.210 |
| Independent MSRS | 100 | 12,800 | 27.732 → 7.440 | 73.2% | 35.613 → 6.209 |
| Independent MSRS | 400 | 51,200 | 116.534 → 31.489 | 73.0% | 149.112 → 24.781 |
| Independent MSUF4 | 100 | 12,800 | 28.423 → 8.248 | 71.0% | 35.735 → 6.284 |
| Larger test set, fixed GC configuration | 100 | 302 | 0.455 → 0.184 | 59.5% | 0.715 → 0.242 |

The independent-lineage cases reduce serialization allocation by 82.4–83.4%.
Histories remain shared 32-byte nodes; the optimization changes transient work,
not the retained genealogy representation. No claim of lower process peak RAM is
made. Small live-heap differences were noisy, including negative before/after
estimates as unrelated objects were collected. The 51,200-birth result's live-heap
estimate was 1.769 MB in both builds.

### Actual checkpoint writes

The same fixtures and storage path described in the on/off section below are used:
one evaluation worker, .NET 10.0.14 server GC, four visible processors, tiered
compilation disabled, and temporary checkpoints every **10** generations. The
target remains 400 generations for these cases. Preparation is outside timing.
Each build has four measured runs per configuration, across two processes; the
build order is baseline/optimized, then optimized/baseline. No task-initiated build,
test, or profiler overlaps a measured run.

Checkpoint/reporting time includes the production observer, summary sampling and
writes, temporary and permanent checkpoint writes, and final-result verification.
Actual compressed, checksummed files are atomically published and flushed to disk.

| Workload | Saved interval | Total seconds, before → after | Total reduction | Checkpoint/reporting seconds, before → after | Cumulative allocated MB, before → after |
| --- | ---: | ---: | ---: | ---: | ---: |
| Branching MSRS | 100 | 2.463 → 2.333 | 5.3% | 0.324 → 0.302 | 1,379.4 → 1,329.4 |
| Independent MSRS | 100 | 4.524 → 3.950 | 12.7% | 1.207 → 0.706 | 3,254.0 → 2,477.4 |
| Independent MSRS | 400 | 6.724 → 4.823 | 28.3% | 3.489 → 1.397 | 6,405.5 → 3,453.5 |
| Independent MSUF4 | 100 | 4.970 → 4.299 | 13.5% | 1.210 → 0.644 | 3,788.6 → 3,011.4 |

Checkpoint/reporting time falls 41.5%, 60.0%, and 46.8% in the three independent
lineage configurations. Their elapsed ranges before/after are 4.455–4.659 /
3.807–4.057 seconds, 6.518–7.101 / 4.704–4.933 seconds, and 4.731–5.161 /
4.154–4.376 seconds. Total process CPU medians fall from 5.055 to 4.539 seconds,
8.922 to 6.242 seconds, and 5.297 to 4.945 seconds. Branching has a much smaller
absolute checkpoint cost; small percentage differences should not be generalized.

Evolution-only elapsed medians before/after are 1.957 / 1.985 seconds (branching),
3.332 / 3.231 (independent MSRS), and 3.627 / 3.556 (MSUF4). Member-ID generation
also uses the fast path during evolution, but the principal measured benefit is
checkpoint encoding. Allocations without I/O decrease by about 2–3%.

Byte-for-byte compatibility means file sizes and total bytes written are unchanged.
Independent MSRS still writes 22.08 MB across permanent and temporary files at
interval 100, and 78.10 MB at interval 400. Temporary files are counted each time
they are overwritten. Long intervals can therefore still increase write traffic;
this optimization does not establish a new universally optimal interval. The
earlier 10–400 interval sweep below predates the optimization.

### Counter anomalies and the larger-test control

The original longer-lived benchmark processes eventually returned nonmonotonic
`GC.GetTotalAllocatedBytes(true)` values in the larger-test fixture, in both builds.
That entire case/cohort is excluded from the primary aggregate, including its
apparently valid samples. Raw samples and `ExcludedCohorts` remain in the artifacts.
A fresh-process retry also encountered an invalid counter. The harness now rejects
negative allocation deltas immediately and launches each workload separately.

The final larger-test rerun used identical fixed server-GC settings for both builds:
`DOTNET_GCDynamicAdaptationMode=0`, four visible processors. This setting disables
DATAS ([Microsoft GC configuration documentation](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/garbage-collector#dynamic-adaptation-to-application-sizes-datas)).
This is a benchmark-only setting; application GC settings are unchanged. Counters
were valid in the completed rerun. The cause of the earlier counter anomaly is
not established.

Larger-test whole-run timings remained unstable: baseline disk runs ranged from
1.855 to 3.380 seconds, optimized from 1.854 to 3.539 seconds. The same variation
appeared without checkpoint I/O. No reliable whole-run speedup is claimed for this
case. Its repeated fixed-snapshot serialization improvement is shown separately
above; allocation decreases from 0.715 to 0.242 MB per encode. All correctness and
byte-comparison checks passed, including in the discarded timing cohort.

### Compatibility, tests, and reproduction

All **195 distinct permanent, temporary, and summary checkpoint/report files** in
the primary fixtures compare byte-for-byte across builds and repeated processes.
Temporary files are checked before replacement. Every observed generation matches
the untracked reference population; genealogy anchors are checked independently
against the permanent interval. Temporary checkpoints round-trip with pending
summaries and resume to identical final snapshot bytes. Permanent checkpoints also
round-trip and resume correctly. A reference-record DTO test verifies both encoding
and decoding compatibility with the new value-record birth DTO. Canonical member
hashing is checked across 1,024 randomized/edge-case inputs.

The Release solution build and **376 tests** passed: 116 evaluation, 255 file
database, and 5 snapshot-inspector tests. Existing tests cover legacy snapshots,
malformed genealogies, all model families, long chains, discarded branches,
immutable sharing, and interrupted recovery with tracking on and off.

`artifacts/genealogy-serialization-20261129` contains frozen baseline/optimized
assemblies and their hashes, baseline sources, build/test logs, primary runs under
`paired`, discarded/incomplete retries under `heavy-isolated`, and completed
fixed-GC controls under `heavy-fixed-gc`. `paired/summary.json` excludes the invalid
case/cohort and uses the fixed-GC replacement for the larger-test case. It retains
the wide ranges; those total-runtime medians are not used in the improvement table.

Use fresh output directories when reproducing. The runner rejects unrelated DLL
differences. Its current version isolates each case in a separate process and
records runtime GC configuration:

```powershell
./benchmarks/BenchmarkGenealogySerialization.ps1 `
  -BuildRoot artifacts/genealogy-serialization-20261129 `
  -Output artifacts/genealogy-serialization-repeat `
  -Cases branching-msrs,independent-msrs,independent-uf4

./benchmarks/BenchmarkGenealogySerialization.ps1 `
  -BuildRoot artifacts/genealogy-serialization-20261129 `
  -Output artifacts/genealogy-serialization-heavy-repeat `
  -Cases evaluation-heavy -FixedGcHeaps
```

## Configurable genealogy: on/off performance

Measured on 2026-11-29 with `GenealogyTracking.fsx`, before the serialization optimization above:
.NET 10.0.14, server GC, four visible processors, one evaluation worker, tiered
compilation disabled. Each configuration is warmed up, then measured three times;
configuration order reverses on alternate trials. Builds and tests finish before
timing starts. All results below are medians. Timings include evolution and final
validation; source generation, test preparation, and seed evaluation are excluded.

The disk mode uses the production `EvolutionSampler`, `FileRunDatabase`,
`SortopiaFileDb`, and `TemporarySnapshots`: actual compressed/checksummed files,
atomic publication, disk flushes, summary batches, and final-result verification.
Permanent snapshots are 100 generations apart in this comparison; temporary
recovery checkpoints are 10 generations apart, with summaries every generation.
These are synthetic prepared workloads with minimal benchmark output keys, not
whole CLI jobs including setup loading. Measured runs retain no earlier population.

The branching MSRS case uses 32 members, three children per member, eight channels,
256 exhaustive inputs, and 400 generations. The two independent-lineage cases use
128 members, one child per member, the same channels/inputs, and 400 generations.
All three use six stored stages. The larger-test case uses MSRS, 16 channels,
32 members, three children, 12 stages, 65,536 exhaustive inputs, and 100 generations.
All parents are replaced in these fixtures. Independent lineages therefore cannot
coalesce; the branching case repeatedly discards ancestry. These cases bracket
different genealogy shapes but do not cover every real population policy.

| Workload | Tracking off, seconds | Tracking on, seconds | Elapsed change | Process CPU, off → on seconds | Allocated MB, off → on |
| --- | ---: | ---: | ---: | ---: | ---: |
| Branching MSRS | 2.273 | 2.410 | +6.0% | 2.281 → 2.266 | 1,350.6 → 1,379.3 |
| Independent MSRS | 3.524 | 4.505 | +27.8% | 3.547 → 5.047 | 2,157.9 → 3,254.0 |
| Independent MSUF4 | 3.923 | 4.687 | +19.5% | 4.094 → 5.188 | 2,690.5 → 3,788.5 |
| Larger test set | 2.033 | 2.038 | +0.3% | 1.922 → 1.984 | 684.2 → 692.3 |

Allocation is cumulative allocation traffic, **not peak or resident RAM**. The
managed live-result estimate for independent MSRS increases from 0.131 to 0.540 MB
at interval 100; its 12,800 live history nodes account for about 0.410 MB. Turning
tracking off leaves the empty in-member history field but allocates no history nodes.

Without disk checkpointing, elapsed medians off → on are 1.992 → 2.001 seconds
(branching), 3.227 → 3.219 (independent MSRS), 3.613 → 3.579 (independent MSUF4),
and 1.900 → 1.996 (larger tests). Allocation rises only 0.24%, 1.28%, 1.02%, and
0.16%, respectively. The small runtime differences have overlapping trial ranges
and do not establish a precise evolution-only speed penalty or speedup. Snapshot
conversion is the main additional cost in the independent-lineage cases: their
checkpoint observer medians increase from 0.344 to 1.209 seconds (MSRS) and 0.336
to 1.132 seconds (MSUF4).

The three-trial elapsed ranges with disk checkpoints are 2.245–2.346 versus
2.295–2.416 seconds for branching, 3.477–3.636 versus 4.258–4.675 for independent
MSRS, 3.886–4.668 versus 4.581–4.959 for MSUF4, and 2.007–2.086 versus
1.937–2.051 for larger tests. Treat small percentage differences cautiously;
the branching elapsed increase is not corroborated by its CPU medians.

## Permanent snapshot interval comparison

Both MSRS cases keep the target fixed at 400 generations and temporary checkpoints
at 10. Adjusting the permanent interval also adjusts SnapshotCount. All timings
include the same production storage path described above.

| Permanent interval | Branching off, seconds | Branching on, seconds | Independent off, seconds | Independent on, seconds | Independent on, total written MB |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 10 | 2.482 | 2.505 | 3.840 | 4.033 | 5.18 |
| 20 | 2.418 | 2.419 | 3.585 | 3.983 | 7.04 |
| 50 | 2.315 | 2.365 | 3.664 | 4.035 | 12.68 |
| 100 | 2.273 | 2.410 | 3.524 | 4.505 | 22.08 |
| 200 | 2.269 | 2.407 | 3.703 | 5.214 | 40.91 |
| 400 | 2.328 | 2.447 | 3.601 | 6.907 | 78.10 |

Total written bytes include temporary snapshots that are subsequently replaced or
deleted; this is not final retained disk space. The permanent snapshot counts are
41, 21, 9, 5, 3, and 2. Temporary checkpoint writes are 0, 20, 32, 36, 38, and 39.
Longer intervals make those temporary snapshots repeatedly flatten longer histories.
For independent MSRS, live-result estimates at intervals 10/20/50/100/200/400 are
0.171/0.212/0.335/0.540/0.950/1.769 MB. Cumulative tracked allocations at intervals
100 and 400 are 3.254 and 6.405 GB; untracked allocations stay near 2.16 GB.

There is no workload-independent optimum. With tracking enabled, **50 generations
is a reasonable starting point for similar small workloads**; try **20** when many
independent lineages survive. The independent case's best median was 20, but 10,
20, and 50 were within 1.4% and their timing ranges overlap. The branching case's
best median was 50; 50–400 were within 3.5%. With tracking disabled, **100** is a
reasonable starting point: it was fastest for independent lineages and essentially
tied with 200 for branching. Existing application defaults and saved intervals are
unchanged. Large evaluation workloads and different storage can have different optima.

Keep the permanent interval separate from recovery policy. With temporary interval
10, up to about ten generations since the last completed checkpoint may need replay
after interruption, regardless of a larger permanent interval. Choose that recovery
interval based on acceptable lost wall time and measured save cost; long generations
may justify a smaller value. Permanent intervals also control historical inspection
granularity and how far one ancestor-view request must replay.

### Verification and reproduction

Untimed checks compare ordered population/model/evaluation/cursor payloads every
generation for the interval-100 paths. Every measured final population matches the
untracked reference at every interval. Permanent checkpoints round-trip and resume
to the same final population; temporary checkpoints round-trip with their pending
summaries. Unit tests additionally cover interrupted temporary resume in both modes,
mode changes in direct library continuation, snapshot version 3, distinct output
identities, and the parameter editor. The Release solution build passed; evaluation
(113), file-database (255), and workspace persistence (122) tests passed, along with
the affected UI checks after updating their required-parameter fixture.

`artifacts/genealogy-tracking-20261129` contains 108 measured runs, raw measurements,
medians/ranges in `summary.json`, assembly hashes, and actual checkpoint files.
The sibling `.log` records warmups and completed verification. To repeat, use a fresh
output directory and finish other builds/tests before starting:

```powershell
dotnet build Sortopia.sln -c Release --no-restore -m:1
./benchmarks/BenchmarkGenealogyTracking.ps1 -Output artifacts/genealogy-tracking-repeat -Repetitions 3
```

## Shared survivor histories

`SharedGenealogy.fsx` runs the actual Release `StandardSgd` implementation against
preserved assembly folders. `BenchmarkSharedGenealogy.ps1` alternates baseline and
shared-history processes, rejects differences in unrelated Sortopia assemblies,
and combines repeated measurements. The fixtures cover MSRS selection, short and
long independent lineages, a larger test set, and long MSUF4 lineages. Both variants
use the same seeds, mutation settings, one evaluation worker, and snapshot schedule.
Tiered compilation is disabled and the process sees four processors for consistent
GC configuration. Preparation is outside the timed region; final validation is
included. The second mode also includes snapshot DTO conversion and MessagePack
encoding at every permanent boundary, but excludes envelope compression and disk I/O.

Every fixture compares full snapshot payload bytes across builds, loads and
reserializes the baseline checkpoint, and compares the next generation after resume.
Only immutable bytes are retained by these checks; measured runs retain their final
population. Allocation is cumulative managed allocation. `RetainedResultBytes` is an
approximate managed live-memory delta after full GC with the result kept alive; it
includes models and is susceptible to GC/cache noise. It is not peak process RAM.
`SharedHistoryMemory.fsx` separately measures the exact allocation of 100,000 flat
births and shared list nodes, and the size of the per-member history struct.

```powershell
./benchmarks/BenchmarkSharedGenealogy.ps1 `
  -Baseline artifacts/shared-history-20261129/baseline-fresh `
  -Shared artifacts/shared-history-20261129/shared `
  -Output artifacts/shared-history-repeat `
  -Rounds 2 -Repetitions 3

dotnet fsi --optimize+ --lib:artifacts/shared-history-20261129/shared `
  --exec benchmarks/SharedHistoryMemory.fsx artifacts/shared-history-memory.json
```

Use a fresh output folder. Preserve or rebuild the baseline from its original
sources, using the same compiler and dependencies as the candidate; copying stale
test output directories can introduce unrelated performance differences. The
2026-11-29 comparison uses a rebuilt baseline from the preserved pre-change source.
Its primary measurements, assembly hashes, and identical snapshot fixtures are in
`artifacts/shared-history-20261129/paired-final`; `memory.json` in the parent folder
contains the structure allocation measurement. Initial exploratory files outside
`paired-final` are excluded from the final comparison.

### Shared-history results, 2026-11-29

The structure probe measured 4,000,024 bytes for 100,000 flat birth records and
3,200,000 bytes for 100,000 shared list nodes. The list saves 20% per birth, with
24 additional bytes inside each surviving member. For 128 independent lineages
and 25,600 births, retained result memory decreased from 1,167,672 to 963,832 bytes
for MSRS. This is the result population and genealogy, not the whole process.

Elapsed time in the full matrix varied substantially between rounds. Focused
follow-ups therefore also recorded process CPU time, with six measured samples
per variant and the same alternating order. The following medians **include
snapshot serialization**, but exclude disk I/O. Allocations are decimal MB.

| Fixture | Interval | Elapsed baseline → shared | CPU baseline → shared | Allocated baseline → shared |
| --- | ---: | ---: | ---: | ---: |
| MSRS, 32 members, 100 generations, 3 children | 20 | 494 → 537 ms | 516 → 484 ms | 340.70 → 339.60 MB |
| MSRS, 128 members, 200 generations, 1 child | 20 | 1,694 → 1,737 ms | 1,688 → 1,703 ms | 1,137.55 → 1,134.99 MB |
| MSRS, 128 members, 200 generations, 1 child | 200 | 2,014 → 1,718 ms | 2,523 → 1,703 ms | 1,686.05 → 1,161.08 MB |
| MSUF4, 128 members, 200 generations, 1 child | 200 | 2,225 → 1,939 ms | 2,781 → 1,875 ms | 1,950.13 → 1,425.17 MB |

All rows use eight channels and 256 Boolean test inputs. The long-interval cases
save 27–31% of cumulative allocation and about 33% of process CPU time, with
13–15% lower elapsed medians. Without snapshot serialization, their allocation
reduction is 30–35%. Frequent snapshots regenerate ancestor IDs and sort the flat
birth table, so short-history savings are much smaller; these runs showed small
elapsed regressions and do not establish a universal speedup. The initial matrix's
larger elapsed regressions were not reproduced in the focused checks, and timing
noise remains a limitation.

Raw focused results are in `artifacts/shared-history-20261129/cpu-check` and
`short-cpu-check`, alongside their assembly manifests and byte-identical snapshot
fixtures. Reproduce the focused runs with `-Cases 'selection,long-interval,uf4-long-interval'`
or `-Cases 'short-interval'`. Full snapshot encoding, baseline-file loading, and
the next resumed generation matched byte for byte for both builds. The Release
solution build and 411 related evaluation, storage, and desktop tests passed.

## Network evaluation

`Evaluation.fsx` compares Boolean, Bitv512, Uint8v256 and Uint8v512 evaluation with 1, 2, 4, 8 and 16 workers. It reads the initial SGD project's copied inputs and completed pool result. It measures the 32 starting networks, the 32 final networks at their final CE cutoff, and one network against a larger test set. Run the same script against a preserved CLI build and the new Release build, sequentially on an otherwise idle machine.

```powershell
$env:DOTNET_GCHeapHardLimit = '0x400000000'
$env:DOTNET_PROCESSOR_COUNT = '16'
dotnet fsi --lib:src/Sortopia.Cli/bin/Release/net10.0 benchmarks/Evaluation.fsx -- --project C:\GuiSpace\SorterSgd\Simple_msuf4-cc16-prefix\standard --output artifacts/evaluation-network-final.json --label network
```

The script checks every candidate's full comparator-use array and failure count against scalar evaluation before timing. Timed evaluations exclude these correctness checks, file loading, conversion and network construction. Each configuration is warmed up and measured three times; the JSON records the median elapsed sample, process CPU time and managed bytes allocated per batch. Loading, input conversion, materialization and mutation have separate diagnostic timings. Allocation is total managed allocation, not peak resident memory. These are workload measurements, not universal speedup guarantees; OS scheduling, JIT compilation, GC and CPU frequency affect the results.

## Scheduling and ownership

- Scalar formats distribute independent networks across the supplied worker budget.
- SIMD evaluation uses network ownership when there are at least as many networks as test blocks, or when one worker is requested. Otherwise it retains block parallelism. This conservative rule keeps the existing block strategy for the byte-vector formats' larger block counts; merely having enough networks to occupy all workers did not consistently improve those cases in the measurements.
- Each network owner accumulates ordinary integer counters and reuses its work buffer across blocks. Input vectors are snapshotted once and shared read-only. No atomic counter merge is needed on this path.
- The block fallback retains its existing worker-local counters and atomic final reduction. It remains useful for a single network against many inputs.
- SGD mutations, network materialization and evaluation are separate bounded parallel phases. The sequence of generations and stable output order are unchanged.
- Repeated SGD count-only evaluation prepares sufficiently large Boolean sources as Bitv512 once, preserving IDs, ordering, duplicates and the persisted source format.

## Whole-run validation, 2026-11-17

The same saved cc16 Simple MSUF4 inputs, source combination, 32 seeds and 100 generations were executed in two isolated project copies. Both processes had a 16-logical-processor budget and a 16 GiB managed heap limit. Existing outputs were absent in each copy, so the comparison includes preflight, input loading, evolution and final publication.

| Build | Elapsed |
| --- | ---: |
| Preserved implementation | 89.54 s |
| Optimized implementation | 20.07 s |

This single end-to-end comparison was about 4.46 times faster. The complete saved `SorterPoolSet` file, containing all final models/evaluations and all 101 generation summaries, was byte-for-byte identical in both copies and in the original workspace. Its SHA-256 was `4F43B0325F074B7AD6081EFC806125BB2E74E83916021A062FA084591BD2B933`. All three optimized result files passed the normal integrity check.

The improvement includes more than scheduling: single-file execution reuses the already validated setup snapshot, and bounded MSUF4 materialization stops unfolding when it reaches the requested suffix length. The latter uses a lazy sequence to avoid constructing discarded stages. Initial diagnostics allocated about 8 GB while loading the 10,000-model source, and about 329 MB while materializing the final 32 networks using the previous full-unfold-then-truncate path. These costs justified eliminating redundant work before introducing additional counter pooling. Work buffers already live across all test blocks for a network; no global mutable buffer cache was added.

Function names, versions, serialized formats and cache identities are unchanged. The original workspace's generated files and results were not replaced by the validation runs.

## Dynamic batch CPU allocation

`PrepareSweeps.fsx` and `BenchmarkSweeps.ps1` compare a preserved CLI build with the dynamic scheduler using isolated copies of saved MSUF4 inputs. The input preparation script retains the model sets, tests, population sizes and mutation parameters. Only copied run identities, generation targets and checkpoint intervals change. The source workspace is read-only throughout.

The three scenarios exercise a fresh source-by-OrthoRate grid, four files with unequal generation targets, and four selected files with three already complete. The last scenario creates its completed results outside the timed trials. Each CLI process uses the requested CPU percentage and memory setting, uses Auto parallel files, and includes startup, preflight, shared preparation, evolution and checkpoint publication in its elapsed time. In the current CLI, `-Memory` selects a soft target; `-HardMemoryCap` optionally adds an explicit cap to the candidate. Older baselines interpret `-Memory` as a hard cap. Job metrics record the actual target and cap separately; only an explicit cap is checked against the measured peak. Trials alternate build order. The harness records process CPU time and samples private memory every 25 ms; this sampling is confined to the benchmark harness. Every persisted result is SHA-256 checked against the first trial of that scenario, including snapshots and summary sets.

Preserve the old Release output before changing the scheduler, then build the candidate in Release. For example, from the repository root:

```powershell
dotnet fsi --lib:artifacts/dynamic-cpu-benchmark/baseline/net10.0 benchmarks/PrepareSweeps.fsx -- `
  'C:\GuiSpace\Evo\Small\Simple\pfx-1\msuf4\cc-16\sym-0.05' `
  artifacts/dynamic-cpu-benchmark/templates20 20

./benchmarks/BenchmarkSweeps.ps1 `
  -Baseline artifacts/dynamic-cpu-benchmark/baseline/net10.0/sortopia.exe `
  -Candidate src/Sortopia.Cli/bin/Release/net10.0/sortopia.exe `
  -Templates artifacts/dynamic-cpu-benchmark/templates20 `
  -Output artifacts/dynamic-cpu-benchmark/measured `
  -CpuPercent 50 -Memory 8GiB -Repetitions 2
```

Both scripts require new output directories and preserve previous measurements. The optional final argument to input preparation selects the fresh grid's generation count (a multiple of 20, default 100). Permanent snapshots are every 20 generations and temporary snapshots every 10. These bounded sweeps exercise the same populations as the source, but their timing should not be extrapolated directly to a full 1,000-generation run. Input preparation and serialization can dominate short runs, and adding workers does not accelerate every phase.

### Measurements, 2026-11-26

The source was `C:\GuiSpace\Evo\Small\Simple\pfx-1\msuf4\cc-16\sym-0.05`: three copied model sets crossed with OrthoRate 1.5, 2.5 and 3.5, retaining two pools of 128 sorters per invocation. The Windows machine exposed 32 logical processors. Both builds used a 50% CPU hard cap, a 16-worker allowance, an 8 GiB committed-memory cap and at most four simultaneous files. No builds or tests ran alongside the measured trials.

Each number below is the mean of two fresh CLI process executions, with build order baseline/dynamic then dynamic/baseline. The nine-file grid ran to generation 20. The uneven batch used targets 20, 20, 20 and 100. The mostly-complete batch reused the first three completed 20-generation files and executed the remaining file to generation 100; its preparation is excluded from timing.

| Sweep | Fixed allocation | Dynamic allocation | Elapsed reduction | Process CPU seconds, fixed → dynamic |
| --- | ---: | ---: | ---: | ---: |
| Fresh nine-file grid | 220.98 s | 200.22 s | 9.4% | 816.60 → 925.28 |
| Uneven four-file batch | 166.52 s | 142.12 s | 14.7% | 537.60 → 628.30 |
| Three complete, one pending | 106.29 s | 87.27 s | 17.9% | 285.23 → 380.35 |

Individual elapsed samples were 223.03/218.93 s versus 210.22/190.22 s for the grid, 169.18/163.86 s versus 142.13/142.12 s for the uneven batch, and 107.97/104.60 s versus 86.89/87.64 s for the mostly-complete batch. Two trials per case establish these observations, not a universal speedup or statistical confidence interval. CPU time increased by 13.3%, 16.9% and 33.4%, respectively: shorter elapsed times came with higher total computational cost.

Every persisted result matched byte-for-byte across both builds and both repetitions: 36 files per grid trial and 24 per trial of each other scenario, including the complete snapshot and summary payloads. The largest sampled private-memory peak was 5.025 GiB, below the 8 GiB hard cap. Initial 4 GiB and 6 GiB pilots encountered allocation or admission-headroom failures and were excluded; the measured comparisons all used 8 GiB.

Raw measurements, per-trial logs, resource samples and result hashes are retained under `artifacts/dynamic-cpu-benchmark/measured`. Aggregate results are in `artifacts/dynamic-cpu-benchmark/summary.json`, and hashes of the preserved baseline and candidate assemblies are in `artifacts/dynamic-cpu-benchmark/builds.json`.

Validation passed: 86 evaluation tests, 164 prepared-execution/resource-allocation tests, the native Windows hard-limit test, and all 1,455 WPF tests. The WPF suite required a serial rerun after one parallel run hit an intermittent XAML-loading failure. The solution and Release CLI build succeeded; the solution rebuild retained the unrelated existing xUnit2031 analyzer warning in `WorkspaceImportFunctionTests.cs`.

## CPU overhead investigation, 2026-11-26

The earlier 13–33% increase measured total process CPU time, including execution, parallel-loop coordination and garbage collection. It did not isolate the allocation coordinator's own cost. The follow-up keeps the dynamic coordinator enabled and changes worker count and GC configuration independently.

`Sortopia.CpuBench` uses the same prepared-file executor and Windows hard-limit implementation as the CLI. Each trial runs in a new Release process with a 50% CPU cap and an 8 GiB committed-memory cap. The source is the prepared mostly-complete scenario above: three completed files and one pending 100-generation MSUF4 invocation, with two pools of 128 sorters. Timings include executor preflight, preparation, evolution and persistence, and exclude process startup, copying the template and hashing results. These timings should therefore be compared within this experiment, rather than directly substituted into the earlier whole-process table.

Two trials per configuration produced these means. The worker sweep used 4/8/16 then 16/8/4 workers. Server GC tests used heap limits 4/8 then 8/4 with 16 computation workers, followed by two trials with 8 computation workers and a heap limit of 8. GC settings were supplied only to the benchmark child processes; production defaults were not changed.

| GC configuration | Computation workers | Elapsed | Total CPU | GC pause time |
| --- | ---: | ---: | ---: | ---: |
| Workstation, current CLI default | 4 | 114.72 s | 278.41 s | 28.12 s |
| Workstation | 8 | 92.43 s | 303.03 s | 29.26 s |
| Workstation | 16 | 86.11 s | 378.11 s | 32.63 s |
| Server, heap limit 4 | 16 | 54.48 s | 354.24 s | 16.11 s |
| Server, heap limit 8 | 16 | 45.09 s | 356.29 s | 8.98 s |
| Server, heap limit 8 | 8 | 50.92 s | 258.06 s | 8.69 s |

All configurations allocated approximately 277 GiB cumulatively during execution; this is allocation volume, not simultaneously live memory. Every trial produced the same 24 persisted result files byte-for-byte. Workstation GC at 16 workers completed about 9,856 thread-pool work items, versus 4,623 at 8 workers, while allocating nearly the same number of bytes. It also spent longer paused for GC. This supports excessive parallel-loop/runtime overhead as a contributor. These counters cannot apportion the remaining CPU difference among user-mode synchronization, cache effects, and GC; a CPU stack profile would be needed for that attribution. GC pause time is elapsed time during suspension, not GC CPU time.

Reducing workers alone is a tradeoff: 8 workers used 19.9% less CPU than 16 but took 7.3% longer on average. The two 8-worker samples were 85.62 and 99.24 s, so the first sample alone would have overstated the case for a worker cap. Combining 8 computation workers with server GC capped at 8 heaps gave 50.93/50.90 s elapsed and 258.50/257.62 CPU-seconds. Relative to the current 16-worker/workstation configuration, that is **40.9% less elapsed time and 31.7% less CPU time**. Server GC with 16 computation workers was faster still, but used more CPU than the 8-worker candidate.

This investigation motivated the automatic policy described below. These results are specific to this machine and workload. Reducing temporary allocations and combining small parallel phases are further candidates; their benefit has not been measured here.

Reproduction, after preparing the sweep templates and completed-file fixture above:

```powershell
dotnet build benchmarks/Sortopia.CpuBench/Sortopia.CpuBench.fsproj -c Release

./benchmarks/CpuWorkerScaling.ps1 `
  -Template artifacts/dynamic-cpu-benchmark/measured/mostly-complete-prepared `
  -Output artifacts/cpu-worker-scaling-processes

./benchmarks/CpuGcScaling.ps1 `
  -Template artifacts/dynamic-cpu-benchmark/measured/mostly-complete-prepared `
  -Output artifacts/cpu-gc-scaling `
  -ExpectedHashes artifacts/cpu-worker-scaling-processes/round-1-workers-16/result-hashes.json

./benchmarks/CpuGcScaling.ps1 `
  -Template artifacts/dynamic-cpu-benchmark/measured/mostly-complete-prepared `
  -Output artifacts/cpu-gc-scaling-workers8 -Workers 8 -HeapLimits 8 `
  -ExpectedHashes artifacts/cpu-worker-scaling-processes/round-1-workers-16/result-hashes.json
```

The scripts require new output folders. Raw metrics and hashes are retained in those three artifact folders; combined means are in `artifacts/cpu-overhead-summary.json`. An earlier interactive F# probe is excluded because its runtime and retained heap state were unsuitable for this comparison. The standalone benchmark build succeeded using cached dependencies, with an NU1900 warning because the NuGet vulnerability service was unavailable.

Runtime interpretation follows Microsoft's documentation on [parallel-loop overhead](https://learn.microsoft.com/en-us/dotnet/standard/parallel-programming/potential-pitfalls-in-data-and-task-parallelism), [GC configuration and startup requirements](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/garbage-collector), and [GC pause-time metrics](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/built-in-metrics-runtime).

## Historical worker and GC policy (superseded 2026-11-27)

The measurements below describe the earlier launcher/worker and fixed-heap implementation. The whole-job memory investigation at the end of this document supersedes that runtime policy; these trials remain here as historical evidence.

Bounded terminal execution now starts a worker with its GC settings configured before CLR startup. One Windows Job Object covers both launcher and worker; inherited CPU and memory limits are verified by the worker before it reads inputs. CPU workers and percentage-based memory are resolved once. Launcher memory is reserved from the selected total, with a minimum 64 MiB reserve. The remaining worker allowance supplies both admission control and a 75% managed-heap limit.

The per-file ceiling is `min(8, CPU workers)`. Dynamic sharing still lets simultaneous files use the full batch worker budget. GC uses at most `min(8, floor(CPU workers / 2), floor(worker memory / 512 MiB))` heaps, with a minimum of one. A one-heap configuration uses workstation GC. Thus a 16-worker CPU budget with 7 GiB total memory uses at most eight server heaps and eight evaluation workers per file; an eight-worker budget with 2 GiB total memory uses at most three server heaps after reserving launcher memory. These are conservative workload-based limits, not a universal optimum.

Memory admission and checkpoint headroom checks request an aggressive full collection before refusing work, asking GC to decommit unused regions. This is restricted to memory-pressure paths; ordinary phases do not force collections. The 80% admission threshold and Windows hard caps are unchanged. An initial ordinary-collection implementation incorrectly refused a later file in the nine-file sweep because server GC retained reusable committed memory.

Larger populations also require larger reservations when their source is shared: SGD admission now takes the larger of the unshared-source estimate and `pool count × sorters per pool × (1 + children per parent) × 512 KiB`, with the existing 64 MiB minimum. The per-member allowance is a conservative heuristic calibrated to these 16-channel sweeps, not a bound on arbitrary inputs. At 6 GiB the old 64 MiB shared-source reservation admitted too many large populations at once; reducing GC heaps from eight to four alone still failed. The population-aware reservation fixed the case while preserving the same hard cap. Oversized estimates saturate safely and are rejected without arithmetic wraparound.

`BenchmarkSweeps.ps1 -CandidateJobMetrics` reads the candidate's optional `--execution-metrics` output. Candidate CPU time and peak committed memory include both processes, including a terminated worker. The previous single-process baseline still uses process CPU time and 25 ms memory samples. Neither diagnostics nor benchmark sampling introduces polling into the Results page. Windows job accounting and child inheritance follow [Microsoft's Job Object documentation](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects).

Integration coverage compares three-file batches against serial execution at 0.25, 0.5 and 2 GiB, with populations of 8, 128 and 256 on eight channels. It verifies identical result bytes, inherited CPU/memory limits, runtime GC mode, aggregate peak memory, and that CPU percentages are not applied twice. Separate checks cover cooperative cancellation, native allocation rejection at the hard memory cap, dynamic CPU leases and memory admission. Low budgets are suitable for correspondingly small inputs; tuning does not guarantee that every existing source pool fits.

Final comparisons on the same 32-logical-processor machine, with 20 generations and two pools per file:

| Workload | CPU / memory cap | Previous elapsed | Tuned elapsed | Previous CPU | Tuned CPU | Tuned peak commit |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Nine files, 128 sorters per pool | 50% / 7 GiB | 221.61 s | 116.91 s | 1,046.80 s | 817.52 s | 5.36 GiB |
| Three files, 512 sorters per pool | 25% / 6 GiB | 230.16 s | 143.99 s | 844.52 s | 764.67 s | 4.55 GiB |

These are single full-batch trials per build/configuration, not statistical performance bounds. The reductions were 47.2%/37.4% in elapsed time and 21.9%/9.5% in aggregate CPU time. All 36 result files from the nine-file batch and all 12 from the larger-population batch matched their baselines by SHA-256. The nine-file baseline is retained in `artifacts/execution-tuning/concurrent7`, its final candidate in `final-concurrent7`; the larger baseline is in `large6`, its final candidate in `large6-reserved`. `artifacts/execution-tuning/summary.json` combines the measurements. The baseline binary was preserved in `artifacts/execution-tuning/baseline` before these changes.

The 4 GiB stress test did not reliably fit the larger workload: the previous implementation failed two files with Auto concurrency; the final tuned implementation completed two files and failed one even with `--jobs 1`. It reported an out-of-memory error with aggregate peak commitment of 3.04 GiB, below the OS cap; its managed-heap allowance was 2.95 GiB. Raising the budget to 6 GiB resumed that copied partial batch, skipped its two complete files, and produced all 12 files byte-for-byte identical to uninterrupted execution (`artifacts/execution-tuning/recovery6`). This recovery is a correctness check, not a timing comparison. The smaller eight-channel integration workloads passed at 0.25–2 GiB.

Failed development trials are retained separately and excluded from the table: an 8 GiB launch was refused when available memory fell below the requested amount; the initial seven-GiB server configuration exposed retained-heap admission failure; large-population six-GiB trials with the old reservation failed at both eight and four GC heaps. Final build and validation: solution and Release CLI builds passed, 180 execution/resource tests, 86 evaluation tests, and 1,455 WPF tests passed. The solution retains one pre-existing xUnit2031 analyzer warning.

Reproduce a paired trial with `BenchmarkSweeps.ps1 -CandidateJobMetrics`, using the preserved baseline and current Release CLI. `-Builds dynamic -ReferenceHashes <baseline/result-hashes.json>` permits reusing an existing completed control without repeating its execution; `-Jobs 1` tests a serial memory profile. Use fresh output directories and run timed trials without concurrent builds/tests. For example:

```powershell
./benchmarks/BenchmarkSweeps.ps1 `
  -Baseline artifacts/execution-tuning/baseline/net10.0/sortopia.exe `
  -Candidate src/Sortopia.Cli/bin/Release/net10.0/sortopia.exe `
  -Templates artifacts/execution-tuning/large-templates `
  -Output artifacts/execution-tuning/repeated-large6 `
  -Scenarios larger-population -CpuPercent 25 -Memory 6GiB `
  -Repetitions 2 -CandidateJobMetrics
```

For the larger saved-workload comparison, `PrepareSweeps.fsx` accepts optional population and `tuning` arguments. This creates three parameter files with 512 sorters per pool, changing both starting and selected population counts and recalculating parameter identities, while leaving the source workspace untouched:

```powershell
dotnet fsi --lib:src/Sortopia.Cli/bin/Release/net10.0 benchmarks/PrepareSweeps.fsx -- `
  'C:\GuiSpace\Evo\Small\Simple\pfx-1\msuf4\cc-16\sym-0.05' `
  artifacts/execution-tuning/large-templates 20 512 tuning
```

## Worker scaling

Representative median batch timings from the 1/2/4/8/16-worker comparison, excluding correctness checks:

| Workers | Starting 32, original Bitv512 | Starting 32, network-owned Bitv512 | Final 32, original Bitv512 | Final 32, network-owned Bitv512 |
| ---: | ---: | ---: | ---: | ---: |
| 1 | 35.69 ms | 48.14 ms | 2.04 ms | 2.18 ms |
| 2 | 17.16 ms | 20.40 ms | 1.22 ms | 2.17 ms |
| 4 | 15.66 ms | 18.28 ms | 1.00 ms | 4.62 ms |
| 8 | 11.42 ms | 13.24 ms | 1.30 ms | 1.91 ms |
| 16 | 11.04 ms | 9.33 ms | 1.43 ms | 1.30 ms |

At 16 workers, managed allocation for the starting batch fell from 17.54 MiB to 7.06 MiB; the final batch fell from 1.74 MiB to 0.74 MiB. Timing variability was substantial, including between unchanged block-path measurements. These samples support the allocation reduction and the end-to-end improvement, but do not establish a universal optimal worker count. For this workload, avoiding scalar evaluation, redundant deserialization, and unused MSUF4 unfolding produced the larger gains.

## SGD batching and immutable model sharing (2026-11-27)

SGD now creates and evaluates children in batches of at most 128. Initial selection and retained-parent reevaluation use the same bound. Every candidate and its complete V2 evaluation still participate in the existing percentile, duplicate and ranking rules. Mutation preserves its random draws and ordering. MSUF4 reuses unchanged immutable unfolding steps and stages; MSUF4 and MSRS mutation avoid copying stage arrays and prefixes through public accessors and constructors. Public constructors/accessors still make defensive copies.

The preserved baseline includes the preceding UMX ID tags and compact histogram MessagePack format. Baseline and candidate CLI binaries, hashes, logs and measurements are in `artifacts/sgd-memory-20261127`. Builds and tests were kept out of timed trials.

### Focused population memory

`MeasureSgdMemory.fsx` isolates one 512-member MSUF4 pool with 895 stored stages, 16 channels, three children per parent, ten generations, and eight workers. Both fresh FSI processes used server GC. A small warmup precedes measurement; input/model creation, seed evaluation and result serialization are excluded from timed allocation. Full collections measure live managed memory, first with starting models retained and then after their preparation frame has returned. Initial population memory was 107.0 MiB in both builds.

| Measurement | Baseline | Optimized | Reduction |
| --- | ---: | ---: | ---: |
| Final population, starting models released | 105.0 MiB | 27.3 MiB | **74.0%** |
| Additional final-population memory with starting models retained | 104.9 MiB | 23.4 MiB | 77.7% |
| Cumulative managed allocation during evolution | 83.0 GiB | 65.0 GiB | **21.7%** |

The allocation row is garbage-collection traffic, not simultaneous RAM use. These are single diagnostic samples per build, retained in `retained-baseline-512.json`, `retained-candidate-512.json`, and `focused-comparison.json`. Elapsed evolution was 59.16/53.93 seconds. Earlier unwarmed probes (`memory-*-512.json`) measured only the extra memory with starting models retained and are not used for the standalone-population claim. Full serialized final populations in all four probes share SHA-256 `624166165D4560A87C871E1CA4DAABEC3E3C6E451A1D61386FE9D968AA778AC2`.

### Complete saved-run measurements

Three saved 16-channel MSUF4 runs, two pools of 512 members per run, 20 generations, 25% CPU, `--memory 6GiB --jobs Auto`. Peak commitment and CPU include the launcher and execution workers through Windows job accounting for **both** builds.

| Trial | Elapsed | Aggregate CPU | Peak committed memory | Outcome |
| --- | ---: | ---: | ---: | --- |
| Baseline 1 | 318.99 s | 2,023.30 s | 4.548 GiB | All three runs completed |
| Optimized 1 | 263.95 s | 1,695.16 s | 4.547 GiB | All three runs completed |
| Optimized 2 | 269.05 s | 1,758.34 s | 4.536 GiB | All three runs completed |
| Baseline 2 | Failed | 1,560.69 s | 4.548 GiB | Two runs threw `OutOfMemoryException` |

Three paired repetitions were requested, alternating build order; the harness stopped on the fourth trial when the repeated baseline failed. The first complete pair was 17.3% faster with 16.2% less CPU, but **whole-job peak memory was essentially unchanged**. These are individual workload observations, not repeated baseline medians or a guarantee of a larger maximum pool size.

Both optimized trials matched all 12 saved MessagePack files from the successful baseline by path and SHA-256. The optimized build also completed a copy of the failed baseline batch at the same 6 GiB budget, skipped its already-complete run, and matched all 12 uninterrupted-control files. That recovery took 198.90 seconds and is a correctness check, not a fresh-run timing comparison (`recovery-6gib-clean`). An earlier recovery launch was refused because a copied diagnostics file already existed; it did not execute work and is excluded.

### Replay and ownership verification

`VerifySgdReplay.fsx` runs the same cases against separately preserved builds: MSCE/MSRS/MSUF4, V1/V2, Random/Best initialization, duplicate filtering and new-mutant priority, two 129-member pools, three children per parent, partial final batches, adaptive CE cutoffs, and checkpoint resume with different worker counts. All **108 generation snapshots and 108 compact summaries** had identical hashes across builds. Retained earlier snapshots remained byte-identical after later generations, and all 18 resumed final populations matched uninterrupted execution. The two JSON manifests share SHA-256 `32F03171562EF42B9A1717C70003FDDC20408621CBEE8306402572E8E5BE1513`.

The evaluation (91), model (195), permutation (91), and prepared-execution/storage (160) tests passed: **537 tests**. Added regression cases cover partial batches, Random/Best initialization, multiple children, resumed snapshots, and mutation/accessor isolation for shared MSUF4/MSRS data. The Release CLI build passed without warnings or errors.

### Reproduction

Run each build sequentially, using fresh output paths:

```powershell
$baseline = 'artifacts/sgd-memory-20261127/baseline/Release/net10.0'
$candidate = 'artifacts/sgd-memory-20261127/candidate/Release/net10.0'
dotnet fsi --lib:$baseline benchmarks/VerifySgdReplay.fsx -- artifacts/replay-control.json
dotnet fsi --lib:$candidate benchmarks/VerifySgdReplay.fsx -- artifacts/replay-optimized.json
dotnet fsi --lib:$baseline benchmarks/MeasureSgdMemory.fsx -- artifacts/memory-control.json 512
dotnet fsi --lib:$candidate benchmarks/MeasureSgdMemory.fsx -- artifacts/memory-optimized.json 512
./benchmarks/BenchmarkSweeps.ps1 `
  -Baseline "$baseline/sortopia.exe" -Candidate "$candidate/sortopia.exe" `
  -Templates artifacts/execution-tuning/large-templates -Output artifacts/repeated-sgd-memory `
  -Scenarios larger-population -CpuPercent 25 -Memory 6GiB -Jobs Auto `
  -Repetitions 3 -BaselineJobMetrics -CandidateJobMetrics
```

## Whole-job memory investigation (2026-11-27)

The 4.55 GiB plateau was not the live size of the evolving pools. The previous 6 GiB policy reserved at least 64 MiB for its launcher, gave the worker a 4.453 GiB managed-heap limit, and retained server-GC capacity near that limit. Process overhead brought whole-job commitment to about 4.55 GiB. Its admission/checkpoint ceiling was 80% of worker memory, above the 75% heap limit, so an allocation could fail before the headroom check intervened. The new code derives both ceilings from one 75% calculation.

Tracing also found two avoidable sources of pressure. The executor kept the complete shared source model graph alive after seed selection, despite only selected seeds being needed. The source's uncompressed payload is 470,450,067 bytes (449 MiB); the codec serialized an extra copy merely to count or validate its length. Concurrent checkpoint conversions added overlapping DTO graphs and raw buffers. The baseline already reached about 4.30 GiB before evolution started; its highest peak occurred during later snapshot work.

The runtime policy had become too elaborate. Commit `7bdb47b` changed the earlier default of one file at a time without explicit resource caps into Auto concurrency with hard OS/GC budgets, a launcher/worker protocol and manual GC heuristics. Those changes introduced new ways to fail under a budget; the old serial, uncapped behavior was not an equivalent memory test. In particular, setting `GCHeapCount` disables automatic server-GC adaptation, as [Microsoft's GC architect explains](https://devblogs.microsoft.com/dotnet/preparing-for-dotnet-10-gc/). The batching and immutable-sharing changes still have the measured live-memory/allocation benefits documented above; they are retained.

The replacement uses one CLI process and default workstation GC. It deletes the 155-line worker launcher, child cancellation/environment protocol, launcher-memory subtraction and heap-count heuristic. It keeps the requested OS CPU/memory caps, CPU leases, and conservative admission checks. Preparation reports which source inputs execution no longer needs; a closed batch releases them after all consumers prepare. Random and Best seed selection both use the preparation cache, with selection-specific keys. One small codec lock bounds concurrent model/pool conversion; it does not serialize evolution or small reports. The envelope length is counted from its header and existing payload size, without another payload copy. File formats and result identities are unchanged.

### Controlled whole-job comparisons

All rows use fresh copies of the same three saved 16-channel MSUF4 runs, two 512-member pools per run, 20 generations, 25% CPU and Auto file concurrency. The baseline already includes the preceding batching/sharing optimization. Both builds use Windows job accounting for peak commitment and aggregate CPU. Builds/tests were excluded from timed runs. These are individual diagnostic trials, not medians or universal performance claims.

| Configuration | Budget | Elapsed | Aggregate CPU | Whole-job peak |
| --- | ---: | ---: | ---: | ---: |
| Baseline, fixed server heaps and retained source | 6 GiB | 299.20 s | 2,052.44 s | 4.551 GiB |
| Remove redundant codec copies only | 6 GiB | 172.52 s | 1,087.72 s | 4.531 GiB |
| Workstation GC, source still retained | 6 GiB | 298.90 s | 1,610.66 s | 4.090 GiB |
| Release source, adaptive server GC, one process | 6 GiB | 120.56 s | 859.09 s | 5.011 GiB |
| Release source, default workstation GC, one process | 6 GiB | 144.71 s | 673.81 s | 4.137 GiB |
| Final: also bound model/pool codec conversion | 6 GiB | 155.23 s | 728.59 s | 3.853 GiB |
| Final: repeat without profiler | 6 GiB | 155.45 s | 709.56 s | 4.072 GiB |
| Final: lower-budget test, no profiler | 4 GiB | 144.84 s | 651.48 s | 3.020 GiB |

Every row completed all three runs and matched all **12 saved MessagePack files** by path and SHA-256 against the same uninterrupted control. The final profiled trial reduced peak commitment by **15.3%**, elapsed time by **48.1%**, and aggregate CPU by **64.5%** relative to this baseline. Adaptive server GC was faster but had a higher peak, so it was not selected. The codec lock traded about 7% more elapsed time for another 7% lower peak relative to the unlocked workstation trial. Large full-source decoding and checkpoint buffers still contribute to peak memory; the 74% live-population saving is not a claim of 74% lower whole-job commitment.

Preserved builds, per-trial metrics, logs, output hashes and 250 ms diagnostic traces are under `artifacts/memory-peak-20261127`. `baseline-6gib`, `codec-6gib`, `workstation-6gib`, `adaptive-6gib`, `workstation-released-6gib`, and `serial-codec-6gib` correspond to the table rows. The opt-in `Sortopia.MemoryProbe` startup hook is not referenced or shipped by the application. Its managed-memory samples use `GC.GetTotalMemory(false)` and include uncollected garbage; they are not forced-collection live-object measurements. Whole-job peaks in the table come from Windows, not the sampler.

The unprofiled 6 GiB repeat (`final-6gib-repeat`) also matched all 12 files, taking 155.45 seconds with a 4.072 GiB peak. Across the two final 6 GiB trials, peak reduction was **10.5–15.3%**, and elapsed time was about 48% lower than this single baseline. The codec-lock comparison is diagnostic evidence of a tradeoff, not an isolated repeated estimate of its effect.

The fresh 4 GiB trial (`final-4gib`) completed all three runs without allocation failures and matched the same 12 output hashes. The earlier implementation failed the corresponding 4 GiB workload, including a serial attempt documented above. This demonstrates that the tested workload now fits that budget; it is not a guarantee for arbitrary pool sizes. The tighter budget changes collection/admission behavior, so its timing is not a pure comparison of GC costs.

### Final correctness checks

The final build passed **203** prepared-execution, storage and resource-control tests. These include Random/Best seed preparation for MSUF4/MSRS with source files unavailable after preparation, cancellation and checkpoint resume, serial/parallel result equality, low-budget CLI execution, native OS cap enforcement, and envelope-length/corruption checks. The full solution built successfully with one pre-existing xUnit2031 warning in `WorkspaceImportFunctionTests.cs`.

The final replay manifest matched all **108 snapshots and 108 summaries** against the preserved baseline, including all 18 resumed final populations and unchanged earlier-generation snapshots. Both manifests have SHA-256 `32F03171562EF42B9A1717C70003FDDC20408621CBEE8306402572E8E5BE1513`. The three final whole-job trials (two at 6 GiB and one at 4 GiB) each matched all 12 saved MessagePack files. No original workspace data was modified.

The normal Release CLI was rebuilt without warnings or errors. Its Sortopia assemblies and runtime configuration match the measured candidate by SHA-256; the preserved baseline assemblies are unchanged.

To reproduce against the preserved control, use a fresh output directory:

```powershell
./benchmarks/BenchmarkSweeps.ps1 `
  -Baseline artifacts/memory-peak-20261127/baseline/sortopia.exe `
  -Candidate src/Sortopia.Cli/bin/Release/net10.0/sortopia.exe `
  -Templates artifacts/execution-tuning/large-templates `
  -Output artifacts/recheck-whole-job-memory `
  -Scenarios larger-population -CpuPercent 25 -Memory 6GiB -Jobs Auto `
  -Repetitions 1 -Builds dynamic -CandidateJobMetrics `
  -ReferenceHashes artifacts/sgd-memory-20261127/paired-512/larger-population-1-baseline/result-hashes.json
```

## Larger pools at the same budgets (2026-11-27)

The next comparison increased `SorterCountPerPool` to 1,024 and 2,048 while admitting all existing parents (equivalent to `ParentSorterFraction = 1.0`). Each trial still contains three 16-channel MSUF4 runs, two pools per run, one child per parent, Best initialization, 20 generations, snapshots at generations 0 and 20, a temporary-snapshot interval of 10, 25% CPU, and Auto file concurrency. Thus 2,048 members means 4,096 retained members per run. Setup inputs are byte-identical to the previous 512-member workload. The baseline is the preserved build from before the latest memory/runtime simplification (`memory-peak-20261127/baseline`); the candidate is a frozen copy of the updated Release CLI.

One fresh trial per build/population/budget was run, sequentially and without profiling, builds, or tests during timing. These are individual observations, not medians. Windows job accounting supplies the complete job peak, including the baseline's launcher and worker. Rejected/failed rows report elapsed time and peak **until failure**, not the cost of completing evolution.

| Members per pool | Budget | Build | Outcome | Elapsed | Peak committed memory |
| ---: | ---: | --- | --- | ---: | ---: |
| 1,024 | 6 GiB | Baseline | All 3 completed | 228.73 s | 4.531 GiB |
| 1,024 | 6 GiB | Updated | All 3 completed | 254.38 s | 4.481 GiB |
| 1,024 | 4 GiB | Baseline | All 3 threw `OutOfMemoryException` | 128.37 s | 3.043 GiB |
| 1,024 | 4 GiB | Updated | Admission refused all 3 | 26.41 s | 2.678 GiB |
| 2,048 | 6 GiB | Baseline | Admission refused all 3 | 17.48 s | 4.361 GiB |
| 2,048 | 6 GiB | Updated | Admission refused all 3 | 18.49 s | 2.533 GiB |
| 2,048 | 4 GiB | Baseline | Admission refused all 3 | 14.70 s | 3.043 GiB |
| 2,048 | 4 GiB | Updated | Admission refused all 3 | 16.91 s | 2.681 GiB |

At 1,024 members and 6 GiB, the updated build used **1.1% less peak memory but took 11.2% longer** than this baseline trial. Aggregate CPU fell 6.7% (1,267.28 to 1,181.98 CPU-seconds). The large 512-member speedup does not generalize to this case. Auto admission and GC behavior are part of these whole-job measurements; they do not isolate evaluation throughput.

The admission estimate is `2 pools × members × (1 + 1 child) × 512 KiB`: 2 GiB per 1,024-member work item, or 4 GiB per 2,048-member work item. At 1,024/4 GiB, the updated build reported only **1.96 GiB** available after headroom and refused a 2 GiB reservation. At 2,048/6 GiB it reported **3.46 GiB** available for a 4 GiB reservation (baseline: 3.64 GiB). At 2,048/4 GiB, the reservation alone exceeds either build's admission ceiling. These are heuristic refusals after shared-input preparation, with no generation-0 outputs written. They do not establish the actual evolving-pool memory requirement. No production admission or GC settings were changed for this comparison.

### Saved-output verification

The successful updated 1,024/6 GiB batch matches the baseline's **12 saved MessagePack files byte-for-byte by relative path and SHA-256**: six pool snapshots and six summary files. `VerifyPoolSweep.fsx` also fully validates the output plans and decodes all six snapshots. Each saved generation (0 and 20 for all three runs) contains exactly two pools of 1,024 members.

The failed baseline 1,024/4 GiB batch left three generation-0 snapshots and three generation-0 summary files. These six files also match the successful baseline at 6 GiB; none of its three runs reached completion. The updated 1,024/4 GiB batch and every 2,048-member batch produced no results or snapshots, so there is no output-equivalence claim for those cases.

All templates, frozen candidate assemblies, measurements, logs, and verification reports are in `artifacts/pool-scaling-20261127`. `comparison.json` contains all eight outcomes; `verified-1024-6gib.json` records the complete snapshot checks; `verified-baseline-1024-4gib.json` records the partial-output checks. The first no-output trial exposed a reporting-only harness bug (a missing results directory); its measurements were recovered from the already-written resource record without rerunning it. The harness now supports `-ContinueOnFailure`, preserves failure timing/metrics and empty hash manifests, and distinguishes recording a reference from comparing against one.

### Reproduction

Create fresh population-specific templates from the earlier copied workload (the `tuning` mode needs only three parameter files):

```powershell
dotnet fsi --lib:src/Sortopia.Cli/bin/Release/net10.0 benchmarks/PrepareSweeps.fsx -- `
  artifacts/execution-tuning/large-templates/larger-population `
  artifacts/new-1024-templates 20 1024 tuning
./benchmarks/BenchmarkSweeps.ps1 `
  -Baseline artifacts/memory-peak-20261127/baseline/sortopia.exe `
  -Candidate artifacts/pool-scaling-20261127/candidate/sortopia.exe `
  -Templates artifacts/new-1024-templates -Output artifacts/new-1024-6gib `
  -Scenarios larger-population -CpuPercent 25 -Memory 6GiB -Jobs Auto `
  -Repetitions 1 -BaselineJobMetrics -CandidateJobMetrics -ContinueOnFailure
```

Repeat with a fresh output directory for 4 GiB, and fresh templates with population 2,048. Run validation after timing has ended. For completed trials:

```powershell
dotnet fsi --lib:artifacts/pool-scaling-20261127/candidate benchmarks/VerifyPoolSweep.fsx -- `
  artifacts/new-1024-6gib/larger-population-1-dynamic 1024 `
  artifacts/new-1024-6gib/larger-population-1-baseline/result-hashes.json `
  artifacts/new-1024-verification.json
```

Append `partial` to verify only available outputs from an interrupted/failed trial against a complete reference; it still rejects invalid files or differing bytes.

## Soft memory targets and optional caps (2026-11-27)

The CLI now keeps the Windows CPU cap and below-normal priority while treating `--memory` as a soft scheduling target. Estimates control whether another file may overlap active work. A single file may run even when its estimate or the process's committed memory exceeds the target. The default path no longer imposes a managed-heap cap, forces collections, rejects an oversized reservation, or fails a generation for exceeding the target. `--memory-cap` separately opts into a Windows committed-memory cap and its 75% managed-heap allowance. The Run execution page exposes **Memory target** and a blank-by-default **Hard memory cap (optional)** field; existing saved preferences load without a hard cap.

The same three-run workloads above were rerun with two pools per run, 1,024 or 2,048 members per pool, 20 generations, unchanged setup inputs, 25% CPU, and Auto file concurrency. Each row is one fresh full-batch trial, including preparation, evolution, and publication. Trials ran sequentially without builds, tests, or profiling alongside them. Peak is aggregate committed memory from Windows job accounting, not sampled resident RAM. These are individual observations, not medians.

| Members per pool | Soft target | Hard cap | Elapsed | CPU time | Peak committed memory | Outcome |
| ---: | ---: | --- | ---: | ---: | ---: | --- |
| 1,024 | 4 GiB | None | 250.43 s | 1,147.83 s | 5.857 GiB | All 3 completed; 12 identical files |
| 1,024 | 6 GiB | None | 312.41 s | 1,448.25 s | 6.005 GiB | All 3 completed; 12 identical files |
| 2,048 | 4 GiB | None | 563.12 s | 2,619.64 s | 8.605 GiB | All 3 completed; 12 identical files |
| 2,048 | 6 GiB | None | 507.99 s | 2,297.25 s | 8.401 GiB | All 3 completed; 12 identical files |

The previously rejected 1,024/4 GiB and 2,048/4–6 GiB cases now complete by allowing a file to exceed its target. This policy does **not** keep the batch below 4 or 6 GiB, or reserve that much physical RAM for other applications. Peak commitment is higher than the earlier strictly capped trials. The 1,024/6 GiB trial is also slower than the preceding strict-policy trial (312.41 versus 254.38 seconds); the change does not establish a general speed improvement. A larger scheduling target did not consistently improve runtime in this matrix.

### Output and snapshot verification

The 1,024-member trials were compared with the existing successful baseline at 6 GiB. Since neither earlier 2,048-member baseline completed at 4 or 6 GiB, a separate correctness reference was generated with the frozen pre-policy build in `artifacts/pool-scaling-20261127/candidate`, using a 12 GiB hard cap and one file at a time. That reference completed all three runs in 542.94 seconds, using 2,479.72 CPU-seconds and 8.250 GiB peak commitment. It establishes expected bytes; it is not a same-budget performance control. Its frozen assembly hashes were rechecked.

Every trial matched all 12 saved MessagePack files by relative path and SHA-256: **48 file comparisons in total**, including snapshots and summaries. `VerifyPoolSweep.fsx` separately validates output completeness and decodes each permanent snapshot at generations 0 and 20, checking two pools and the requested member count. The deterministic replay matrix also matched the earlier baseline's 108 snapshot hashes and 108 summary hashes, including resume from generation 2 and immutable earlier snapshots. Its manifest SHA-256 remains `32F03171562EF42B9A1717C70003FDDC20408621CBEE8306402572E8E5BE1513`.

Validation passed: the Release solution build, 206 execution/resource tests, and 17 relevant WPF tests. Coverage includes CPU-only execution without an imposed GC limit, optional native memory caps and their inheritance, cancellation while waiting for admission, oversized single-file admission, full-target concurrency, byte-identical CLI output under both policies, and optional-cap preference/command handling. The build retains the existing unrelated xUnit2031 warning in `WorkspaceImportFunctionTests.cs`.

Measurements, native job metrics, logs, saved outputs, frozen candidate assemblies, replay manifest, and snapshot-verification reports are in `artifacts/soft-memory-20261127`. `comparison.json` explicitly records a zero hard cap for all four target trials. The per-trial job metrics distinguish `MemoryTargetBytes` from `HardMemoryLimitBytes`; zero means no explicit cap.

### Reproduction

Reuse the population templates so input identities and result paths remain the same:

```powershell
./benchmarks/BenchmarkSweeps.ps1 `
  -Baseline artifacts/pool-scaling-20261127/candidate/sortopia.exe `
  -Candidate artifacts/soft-memory-20261127/candidate/Release/net10.0/sortopia.exe `
  -Templates artifacts/pool-scaling-20261127/templates-1024 `
  -Output artifacts/new-soft-1024-4gib -Scenarios larger-population `
  -CpuPercent 25 -Memory 4GiB -Jobs Auto -Repetitions 1 `
  -Builds dynamic -CandidateJobMetrics `
  -ReferenceHashes artifacts/pool-scaling-20261127/members-1024-6gib-baseline/larger-population-1-baseline/result-hashes.json
```

Repeat with a fresh output directory for 6 GiB. For 2,048 members, use `templates-2048` and the reference manifest at `artifacts/soft-memory-20261127/baseline-2048-12gib/larger-population-1-baseline/result-hashes.json`. Add `-HardMemoryCap <GiB|percent%>` only when deliberately measuring the candidate with an explicit hard cap. Run `VerifyPoolSweep.fsx` after timing, as shown above.

## Repeated 1,024-member Auto versus one-job comparison (2026-11-27)

The earlier 312.41-second Auto result at a 6 GiB target did not reproduce as a consistent penalty. Three fresh trials were run for each combination of **4/6 GiB soft target × Auto/one job**, using the unchanged frozen Release build from `soft-memory-20261127/candidate/Release/net10.0`. Each trial executes the same three work items, two 1,024-member pools per work item, 20 generations, 25% CPU, eight available workers, and no hard memory cap. The executable and dependencies were hash-checked before and after the investigation.

Conditions were interleaved in three blocks: `4-Auto, 6-one, 6-Auto, 4-one`; then the reverse order; then `6-Auto, 4-Auto, 4-one, 6-one`. Each trial starts with fresh inputs and absent outputs. Copying and SHA-256 comparison occur outside the timer. No builds, tests, or profiling ran alongside these twelve measurements. An external tool-session interruption stopped one incomplete 6 GiB/one-job attempt; its partial artifacts were preserved and excluded, and a fresh retry supplied the completed measurement. These are three observations per condition, not evidence of a universal speed ranking.

| Target | Jobs | Three elapsed times, in round order | Median elapsed | Median CPU time | Median / maximum peak commitment |
| ---: | --- | --- | ---: | ---: | ---: |
| 4 GiB | Auto | 263.62, 251.27, 277.16 s | 263.62 s | 1,213.06 s | 5.487 / 6.014 GiB |
| 4 GiB | One | 242.80, 256.65, 275.83 s | 256.65 s | 1,158.67 s | 6.021 / 6.068 GiB |
| 6 GiB | Auto | 255.21, 245.09, 228.80 s | 245.09 s | 1,143.30 s | 5.910 / 6.037 GiB |
| 6 GiB | One | 280.05, 254.57, 273.79 s | 273.79 s | 1,241.86 s | 6.049 / 6.052 GiB |

One job was 2.6% faster by median at 4 GiB and 11.7% slower at 6 GiB. Auto's target comparison reversed the original result: its 6 GiB median was 7.0% faster than its 4 GiB median. Within-condition ranges span 25–34 seconds. For this workload, these results do not justify forcing one job or lowering the soft target as a speed fix. The execution policy was left unchanged.

### What actually ran concurrently

Saved generation-0 publication times were paired with their generation-20 files and CLI completion events, using paths derived from the saved parameter/output plans. **Every original trial, repeated trial, and diagnostic trial showed one evolution at a time.** Each next generation-0 snapshot was published after the preceding work item completed. Generation zero is saved synchronously before the generation loop, so this bounds overlap of the evolution itself; it is not a claim that all runtime/helper threads were idle. The UI's dispatched/Running status is not used as an admission event.

The source explains why Auto can still behave serially. Its estimate is 2 GiB per work item (`2 pools × 1,024 parents × 2 parent/child slots × 512 KiB`). The soft gate also accounts for existing process commitment; the preparation/heap footprint leaves insufficient estimated space for two items at these targets. Waiting files register no CPU allocation, so the admitted file retains the same eight-worker allowance. With one job, the gate always admits the next item alone, independently of whether the target is 4 or 6 GiB. Neither soft target sets a Windows memory cap or changes the managed-heap limit.

In the original pair, 59.68 seconds of the 61.98-second difference occurred between generation-0 and generation-20 publication, including evolution, intermediate checkpoints, and the final snapshot save. Post-snapshot completion/validation differed by only 1.62 seconds. The slowdown therefore was not an extra minute spent waiting for admission or preparing shared inputs. Original work-item orders differed, but the repeats include different Auto orders without a consistent slowdown, and fixed-order one-job trials also vary substantially.

### Separate GC diagnostics

After the timing matrix, two additional Auto trials used the opt-in `Sortopia.MemoryProbe` startup hook, sampled every 250 ms. These trials are excluded from the medians above. The benchmark-only hook now also records collection counts, total GC pause duration, ThreadPool activity, process CPU, GC-reported system memory load, and system CPU counters. It is not referenced or shipped by the application.

| Soft target | Elapsed | CPU time | Peak commitment | Managed allocation traffic | GC pauses | Gen-0 / Gen-1 / Gen-2 counts |
| ---: | ---: | ---: | ---: | ---: | ---: | --- |
| 4 GiB | 280.25 s | 1,255.88 s | 5.157 GiB | 1,272.82 GiB | 63.435 s (22.7%) | 81,353 / 4,420 / 62 |
| 6 GiB | 267.11 s | 1,201.27 s | 5.375 GiB | 1,272.86 GiB | 56.761 s (21.3%) | 81,353 / 4,454 / 61 |

Both traces report the same 31.213 GiB runtime heap limit, no explicit hard cap, and one evolution at a time. Allocation traffic differs by about 0.003%; the workload performed essentially the same allocation work. The 13.15-second elapsed difference in this diagnostic pair includes a 6.674-second difference in GC pauses. GC is a material contributor to runtime and its variation, but these traces cannot retrospectively assign the original 61.98-second difference to GC, CPU scheduling, clock frequency, or another system condition. The supported conclusion is **run-to-run variation, with no reproduced causal 6 GiB regression or concurrent-evolution penalty**. The exact cause of the old untraced outlier remains unresolved.

Allocation traffic is cumulative managed allocation, approximately 1.24 TiB recycled over the batch, not live RAM or peak commitment; native allocation is excluded by [`GC.GetTotalAllocatedBytes`](https://learn.microsoft.com/en-us/dotnet/api/system.gc.gettotalallocatedbytes?view=net-10.0). [`GC.GetTotalPauseDuration`](https://learn.microsoft.com/en-us/dotnet/api/system.gc.gettotalpauseduration?view=net-10.0) supplies process-lifetime pause time. Total system CPU activity averaged 17.25% and 16.91%, with roughly 1.03 and 0.91 CPU cores of activity outside the measured process. GC-reported system memory load peaked at 14.67 and 15.61 GiB, below its reported 28.09 GiB high-load threshold. Thus these diagnostic runs did not show whole-machine CPU saturation or high-memory-load pressure. System CPU calculations subtract idle time from kernel-plus-user counters because [Windows includes idle time in its kernel counter](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getsystemtimes).

### Identity checks and reproduction

All twelve unprofiled batches completed and matched **144 saved MessagePack files** against the existing baseline by path and SHA-256. Both diagnostic batches added another 24 matching files: **168 identical files total**, comprising 84 permanent snapshots and 84 summary files across 42 completed work-item executions. The snapshots retain their existing generation-0/20 identities and contents. No algorithm, serialization, scheduling, or resource-policy code was changed during this investigation. The modified probe built without warnings and was exercised by both successful diagnostic runs.

All artifacts are in `artifacts/auto-serial-1024-20261127`: `measurements.json` and `summary.json` contain the twelve primary observations; `timelines.json` and `supplemental-timelines.json` record ordering and observed overlap; `diagnostics-summary.json` and `trace-*-auto` hold the GC/system counters; `verification-summary.json` records the output checks. `RunMatrix.ps1`, `SnapshotMap.fsx`, `AnalyzeMatrix.ps1`, `RunDiagnostics.ps1`, and `AnalyzeDiagnostics.ps1` preserve the orchestration and analysis. `interruption-note.txt` identifies the discarded partial attempt.

To reproduce an individual fresh trial, use the command from the preceding section with the same frozen candidate and `templates-1024`, select `-Memory 4GiB` or `6GiB` and `-Jobs Auto` or `1`, and choose a new output directory. Interleave three repetitions of the four conditions; keep diagnostic startup hooks unset for primary timing.

## Removing MSUF4 allocation churn (2026-11-27)

The roughly 1.24 TiB above is cumulative managed allocation traffic. Allocation stacks identify repeated MSUF4 stage expansion as the largest source, rather than the retained pool itself. A 30-second `dotnet-trace gc-verbose` capture of the unchanged 1,024-member workload collected 1,292,516 allocation samples representing 132.53 GiB, with no lost events or missing stacks. This is a startup/early-evolution sample, not an exact attribution of the whole batch:

| Sampled allocation path/type | Share |
| --- | ---: |
| MSUF4 stage expansion, inclusive | 81.78% |
| `twoOrbit.IsDisjoint`, included in expansion | 26.40% |
| Temporary integer lists, across all stacks | 39.52% |
| Integer-list enumerators | 7.60% |
| Integer set-tree nodes | 6.95% |

The inclusive paths overlap; the rows must not be added together. A separate complete 64-member evolution trace also placed 75.87% of its allocation samples in stage expansion and 24.36% in the disjoint check. The checks built lists and persistent sets to compare four integers, and unfolding repeatedly constructed two-element lists, copied transition-rate arrays, and zipped arrays into temporary tuples.

The production changes are deliberately local:

- Construct two-orbits directly from two integer endpoints, retaining the list-based API and the same validation/canonical ordering.
- Check overlap with four integer comparisons and bounds with the canonical upper endpoint.
- Use direct endpoint construction during reflection/unfolding and reuse the immutable original orbit for an unchanged Ortho branch.
- Use `Array.map2` instead of allocating a zipped array and tuples before mapping.
- Read immutable transition rates through their existing indexed accessor instead of copying the entire rates array for every stored stage.

No new cache, pool, memory-management policy, or production profiling dependency is introduced. Random draws, traversal order, evaluation rules, IDs, and persisted formats are preserved.

The isolated 64-member measurement (`MeasureSgdMemory.fsx`, compiled into a benchmark-only executable and run with each frozen build's assemblies) allocates 8,671,518,664 bytes before and 4,375,457,280 after, a 49.54% reduction. Both final snapshots have SHA-256 `13FF9C16D397A1821B68E299A2D54DDC9DF4CA993723542DD800522DB321DD1A`. Retained population memory is effectively unchanged. This small workload is useful for attribution; use the complete-job trials for performance conclusions.

### Complete-job measurements

Three alternating baseline/candidate pairs used the same three work items, two 1,024-member pools per item, 20 generations, 25% CPU, a 4 GiB soft target, Auto jobs, and no hard cap. Each fresh batch was timed alone, without the profiler, diagnostic hook, builds, or tests running alongside it.

| Build | Median elapsed (range) | Median CPU time | Median whole-job peak (range) |
| --- | ---: | ---: | ---: |
| Before | 218.03 s (211.58–220.45) | 956.72 s | 6.067 GiB (6.035–6.071) |
| After | 164.66 s (159.93–170.17) | 678.42 s | 5.892 GiB (5.360–6.046) |

Median elapsed time improved **24.48%**, and CPU time improved **29.09%**. Peak commitment improved only slightly at the median and still reached about 6 GiB. Reducing cumulative allocation traffic did not halve the resident population or the job's peak RAM requirement.

A separate complete candidate run with the existing 250 ms memory probe allocated **614.40 GiB**, compared with **1,272.82 GiB** in the preceding unchanged-build 4 GiB diagnostic: **51.73% less allocation traffic** (about 1.24 TiB down to 0.60 TiB). GC pauses were 34.189 seconds versus 63.435 seconds, and gen-0 collections were 39,074 versus 81,353. This diagnostic completed in 170.92 seconds and peaked at 6.050 GiB; its runtime is excluded from the paired medians.

### Correctness

All six timed batches and the complete candidate diagnostic matched all saved paths and SHA-256 hashes against the existing baseline: **84 file comparisons**, comprising 42 snapshots and 42 summaries across 21 completed work-item executions. `VerifyPoolSweep.fsx` also decoded all six permanent snapshots from a candidate batch, checked generations 0/20, and verified two pools with 1,024 members each.

The replay matrix still matches **108 snapshots and 108 summaries**, including checkpoint resume and unchanged earlier generations. Its manifest SHA-256 remains `32F03171562EF42B9A1717C70003FDDC20408621CBEE8306402572E8E5BE1513`. All **379** permutation, model, and evaluation tests pass, including an exhaustive comparison of the new disjoint check with set intersection over all pairs on sixteen channels. Original workspace data was untouched.

The normal Release solution build passes with only the existing unrelated xUnit2031 warning. All 29 runtime files checked in each of the CLI and WPF output directories match their frozen candidate counterparts by SHA-256. The measured baseline and candidate assemblies are unchanged; `verification-summary.json` and `release-assemblies.json` record these checks.

Whole-job artifacts are under `artifacts/allocation-churn-20261127`. `RunPaired.ps1` orchestrates the paired trials using `templates-1024`; `Analyze.ps1` produces `summary.json`. The baseline is the preceding soft-memory build; the candidate is frozen under `candidate/Release/net10.0`. Separate GC counters are under `diagnostic-trace`. Raw allocation traces, their analyzer source, stack/type summaries, assembly manifests, logs, and per-file hashes are preserved alongside them. The intentionally limited 30-second allocation capture is incomplete and excluded from timing and completed-output counts.

## Retained model versus V2 evaluation memory (2026-11-27)

This investigation adds benchmark-only heap inspection and two what-if prototypes. It does not change production algorithms, caches, serialization, or binaries. The reference is the frozen allocation-churn candidate above.

### Retained-memory measurement

`MeasureRetainedPopulation.fs` resumes the saved generation-zero population with the production evolution algorithm through generation 20. One representative work item at each size uses two pools, 16 channels, 895 stored stages per model, and OrthoRate 2.5. Seed models and evaluations from generation zero remain rooted to represent the contents retained by the shared preparation cache. This avoids reranking the 5,000-model source while reproducing the saved final population exactly.

`InspectRetainedHeap.cs` attaches to its own suspended child after a full diagnostic GC. It follows actual GC references and sums CLR object sizes, counting each address once; it does not call model getters or copy arrays while inspecting them. Models, evaluations, population metadata, and additional seed contents are counted in that order. These are unique reachable object graphs, not exclusive dominator sizes or process peak commitment. The approach follows the [ClrMD object-size example](https://github.com/microsoft/clrmd/blob/main/doc/GettingStarted.md).

| Members per pool (two pools) | Evolved model structures | V2 evaluations | Member/pool metadata | Total evolved population |
| ---: | ---: | ---: | ---: | ---: |
| 1,024 | 63.91 MiB | 5.82 MiB | 0.22 MiB | 69.95 MiB |
| 2,048 | 128.91 MiB | 11.76 MiB | 0.44 MiB | 141.11 MiB |

Models account for approximately **91.4%** and V2 evaluations **8.3%** of the evolved population. Existing parent/child sharing already helps substantially. Reloading the same generation-20 snapshots creates separate stage/step objects again: the model graphs alone grow to 419.94 and 839.88 MiB. This is loss of in-memory sharing during deserialization, not a change in model values.

The saved generation-zero roots approximate prepared seed contents; cache tuple/container wrappers and diagnostic root arrays are excluded. Separately deserialized subset-name strings add less than 0.15 MiB compared with sharing one name. Other benchmark-held populations can remain alive, so the reported `ProcessManagedBytes` must not be interpreted as the footprint of a proposed optimized application. The category graphs are the measurements used here.

### Prototype: share equal immutable stages

The prototype replaces equal `twoOrbitUf4` stage values with a shared immutable representative. It preserves model IDs, stage order, prefixes, member metadata, and every V2 evaluation. This extends existing sharing of unchanged ancestral objects to independently allocated objects with equal values. No packed model representation is introduced.

There are 1,832,960 / 3,665,920 stage positions in the two measured populations, but only **1,250 / 1,365 distinct stage values**. Including seed models raises the unique counts to just 1,570 / 1,716. A conventionally formed 16-channel stage has seven ternary choices (one seed, two choices in the first unfolding step, four in the second), giving at most **3^7 = 2,187 values**. This permits a bounded table rather than an unbounded cache of whole models.

| Retained graph | 1,024 per pool: current → shared | 2,048 per pool: current → shared | Reduction |
| --- | ---: | ---: | ---: |
| Evolved generation-20 population | 69.95 → 20.68 MiB | 141.11 → 41.25 MiB | 70–71% |
| Population reloaded from its snapshot | 426.05 → 20.78 MiB | 852.21 → 41.42 MiB | 95% |
| Evolved population plus retained seed contents | 482.65 → 42.40 MiB | 966.18 → 85.09 MiB | 91% |

The combined row deduplicates references shared between seeds and survivors. Applying sharing only after evolution would miss the large seed footprint. A production version should cover model loading and mutation as well as retained seeds. It should preserve the current path for unsupported shapes and larger channel counts: the analogous 32-channel space has 3^15 values, so eagerly extending this table to every width is inappropriate.

### Execution-time measurement

`MeasureStageExpansionCache.fs` also caches the ordered comparator sequence produced by each canonical stage, using the unchanged production expansion routine to populate the table. It then calls the existing materialization/identity implementation. This directly avoids repeatedly unfolding and validating the same stage values.

Each measurement materializes 512 models selected from the relevant saved population, with eight workers and the same 25% CPU cap. Three alternating baseline/prototype trials are summarized by medians. No other benchmark, build, or profiler ran alongside them. Cache construction, population loading, value deduplication, evaluation, and serialization are outside these timers. Public array-getter copies in the prototype remain included.

| Source pool size | Materialization | Current → cached median | Speedup | Managed allocations per trial |
| ---: | --- | ---: | ---: | ---: |
| 1,024 | Full suffix | 0.288 → 0.052 s | 5.53× | 2,089.4 → 257.0 MiB |
| 1,024 | Adaptive cutoff | 0.431 → 0.070 s | 6.16× | 1,722.8 → 259.6 MiB |
| 2,048 | Full suffix | 0.340 → 0.054 s | 6.28× | 2,089.3 → 257.0 MiB |
| 2,048 | Adaptive cutoff | 0.235 → 0.063 s | 3.70× | 1,727.3 → 260.1 MiB |

Adaptive cutoffs are 5,716 and 5,735 raw comparators. Cache construction took 0.035 / 0.044 seconds for 970 / 1,036 stage entries used by the selected 512 models. Its 7.9 / 8.2 million allocated bytes are construction traffic, not retained cache size. These short component trials show a promising direction, not a whole-job speedup estimate. The 85–88% allocation reduction applies only to sorter materialization. No new complete-job peak or runtime was measured in this investigation.

### Results and snapshot identity

At both population sizes, the unchanged evolution resumed from generation zero produces the expected generation-20 compressed snapshot payload exactly. Canonical evolved, canonical evolved-plus-seeds, loaded, and canonical loaded populations all produce that same payload. The complete saved snapshot envelope was also reconstructed and compared byte-for-byte for the canonical loaded generation-20 snapshot at both sizes; all five 1,024-member variants received this additional full-file check. These checks preserve every serialized member, model, and evaluation field.

The expansion prototype compares sorter IDs and ordered comparator arrays for 512 models at seven cutoffs: full, 0, 1, 7, 8, 9, and the adaptive cutoff. **All 7,168 comparisons across the two population sizes match.** This verifies the prototype's materialized inputs; production integration still needs the full replay/saved-summary suite and complete-job benchmarks before claiming an application improvement.

The benchmark projects built with no warnings or errors. Final SHA-256 checks confirm that all 119 frozen reference files and the 29 previously recorded runtime files in each normal CLI/WPF output remain unchanged. `final-verification.json` records these checks. Only benchmark source and documentation were added or edited for this investigation.

| Members per pool | Identical generation-20 compressed payload SHA-256 |
| ---: | --- |
| 1,024 | `B450DB9F23A554B5A05FDA5DAEF31FEB6BAC9E9A9F2B854368565125B0B7F791` |
| 2,048 | `097250F43E97E96D67175CD8D7E79902099C1C06C7B1E87178A357DA5A516A44` |

### Recommended order

1. **Share canonical 16-channel stages and reuse their comparator expansions.** This targets the largest measured retained graph and the already-profiled expansion hot path together. Use a bounded, private immutable table; retain RNG draws, stage ordering, identity calculation, and existing DTO serialization. Start with this localized change before redesigning models or selection.
2. **Keep all V2 detail.** Removing V2 would save at most 5.82 / 11.76 MiB from these evolved populations before accounting for replacement statistics. Reconstructing the detail for identical snapshots adds work and complexity. A smaller optional follow-up is making `ceUse` a value record: its four integer fields would occupy 16 inline bytes, versus a measured 32-byte object plus an 8-byte array reference. The projected saving is **3.34 / 6.76 MiB** per current two-pool population. That estimate is not an implemented or timed change; preserve the existing DTO representation and verify it separately.
3. **Defer winner reconstruction, wholesale flattening, and general buffer pooling.** The two outer member arrays together occupy only 16.05 / 32.05 KiB. Pooling those arrays cannot materially address this footprint. Reconstructing winners would trade computation and more selection-sensitive code for memory that stage sharing addresses more directly.

The graph reductions above are not predictions that the previous roughly 6 GiB whole-job peak will fall by 91%. Decoded DTO graphs, serialization buffers, evaluation scratch, uncollected garbage, and native/runtime memory are outside these retained-population figures. Integrate the bounded stage change first, then rerun full jobs to measure the resulting peak and elapsed time.

### Artifacts and reproduction

Reports are in `artifacts/retained-memory-20261127`: `retained-summary.json`, `expansion-summary.json`, the per-size category/type censuses and verification files, and the raw expansion trials. The `roots`, `target`, `inspector`, and `expansion` subdirectories contain benchmark-only project files and executables referencing frozen production assemblies. ClrMD is supplied by a local Microsoft `dotnet-dump` 10.0.750501 installation; it is not a production dependency.

After building those artifact projects in Release, run the inspector against a completed project copy, keeping profiling separate from timing:

```powershell
& artifacts/retained-memory-20261127/inspector/bin/Release/net10.0/Inspect.exe `
  C:/source/Sortopia/artifacts/retained-memory-20261127/target/bin/Release/net10.0/RetainedTarget.exe `
  C:/source/Sortopia/artifacts/allocation-churn-20261127/paired-4gib/larger-population-1-dynamic `
  C:/source/Sortopia/artifacts/new-retained-1024

& artifacts/retained-memory-20261127/expansion/bin/Release/net10.0/Expansion.exe `
  C:/source/Sortopia/artifacts/allocation-churn-20261127/paired-4gib/larger-population-1-dynamic `
  C:/source/Sortopia/artifacts/new-expansion-1024.json
```

For 2,048 members, use the completed project at `artifacts/soft-memory-20261127/members-2048-4gib/larger-population-1-dynamic` and fresh report destinations. Input snapshots are read-only. Full collections and heap-attachment pauses belong only to these diagnostics.

### Target-workload clarification: MSRS at 24, 32, and 64 channels

The intended future workload is MSRS at these larger widths. The preceding measurements describe 16-channel MSUF4; neither its 91% retained-memory reduction nor its small finite stage table is a forecast for MSRS. The MSUF4-specific table is therefore no longer the first recommended production change for that workload.

Source inspection identifies simpler MSRS opportunities to measure first:

- `Msrs.MakeSuffix` currently expands every stored stage with `Array.collect` and only then truncates to the requested CE cutoff. Stop expansion once the requested suffix is complete, preserving exact comparator order and the full fixed prefix. This targets allocation traffic and execution time, with savings dependent on the actual cutoff.
- `PermRsOps.mutatePerm_Rs` currently constructs a new permutation even when the selected action matches the existing pair type and leaves the mapping unchanged. Return the existing immutable stage in those cases, after consuming exactly the same random draws. `MsrsRandMutate` already shares stages for explicit `NoAction`; extend that benefit to these unchanged mutations. This can reduce both retained duplication and allocation traffic, without a stage cache.
- The mutation path uses `Array.copy pRs.Array` although the getter already returns a copy. `findRsPoints` takes another full-array copy to read a few indices. Remove the redundant copy and use existing indexed reads where possible, while preserving mutation selection and random consumption. Comparator expansion also passes through a visited array, lists, and two-orbit objects; direct ordered CE output is a further local candidate.

Keep V2 detail. The proposed `ceUse` value-record optimization applies to MSRS too, but its share of retained memory must be measured again at these widths. If retained permutation arrays remain dominant after the local changes, compact endpoint storage is worth a separate prototype; its wider representation/API impact makes it a later step. Do not extrapolate the MSUF4 model/evaluation split to MSRS.

These are code-backed opportunities, not newly measured MSRS savings. Follow-up benchmarks should use representative MSRS parameters and inputs at 24/32/64 channels, compare retained models against V2 evaluations, and verify complete results and snapshot bytes against an unchanged baseline. No production changes were made during this clarification.

### Large test sets are a separate benchmark dimension

The intended 32/64-channel workloads cannot use exhaustive full binary input sets, and even prefix-filtered sets can be large. The retained-population census above excluded test inputs and evaluation scratch. Its percentages must not be treated as a whole-job RAM breakdown or as evidence that model changes dominate larger-input runtimes.

Measure input count, channel count, representation, source sharing, candidate batch size, and active workers independently of pool size. BitVector512 payload storage is approximately `ceil(testCount / 512) * channelCount * 64` bytes before block metadata and array headers. For example, 100 million 64-channel inputs require about 763 MiB of packed vector payload alone. Boolean arrays, DTOs, conversion buffers, and additional evaluation views can be much larger. This is a size calculation, not a benchmark or a claim that the current file format can hold that example.

The source audit found:

- Candidate batching at 128 limits expanded networks, not resident test-set size. Typed test datasets and the current codec still load entire datasets into arrays.
- With large BitVector512 inputs and multiple workers, evaluation normally parallelizes over 512-input blocks. Each active loop state reuses one width-sized vector buffer (4 KiB at 64 channels) and keeps CE-use counters for the candidate batch. Counter payload scales approximately as `4 * sum(candidateCeCounts)` bytes per loop state. This path does not allocate a whole-dataset mutable buffer for each candidate or worker.
- The alternate network-parallel path takes a defensive copy of every input block's vectors per evaluation invocation. It is selected for one worker even on a large dataset. That is one additional dataset-sized copy shared by the invocation, not one copy per worker. The block-parallel path instead creates a source-vector copy for each processed block, which contributes roughly a dataset's vector payload in allocation traffic per candidate batch despite bounded live block scratch.
- Boolean inputs are packed during both seed preparation and evolution initialization when SIMD is available. The packed evaluation view is not held in the shared preparation cache, so multiple work items can prepare separate copies while the original shared Boolean dataset remains rooted.
- `MsasPfx.MakeSortableBitv512Test` first materializes all prefix-result Boolean arrays, then packs them. This creates an avoidable large Boolean intermediate before evaluation even starts.
- Scheduling estimates include observed process commitment and a serialized-size hint for unshared inputs, but the population allowance remains calibrated to 16-channel sweeps. It does not explicitly model converted input views, evaluator-path copies, or per-worker CE counters. The memory target remains soft.
- The current storage codec limits each payload to 1 GiB uncompressed and the compressed envelope to 256 MiB. Materializing DTOs and payload buffers adds a separate loading/saving peak. Reducing evaluation scratch does not remove these storage limits.

For the intended workload, prioritize generating/packing prefix inputs in bounded chunks, sharing a single immutable prepared evaluation view where lifetimes permit, and removing dataset-sized defensive copies without exposing mutable input storage. Keep worker scratch bounded and account for input representation and CE-counter memory when choosing concurrency. If the packed dataset itself cannot fit, chunked input storage and evaluation need a separate design; candidate batching alone cannot solve that case. Such a design must preserve test identities, order and multiplicity, exact accumulated CE/failure counts, model selection, and snapshot bytes. Existing count fields are 32-bit integers, so input counts beyond their range also require an explicit compatibility decision.

Future benchmark pairs must use the same fixed prefix-filtered or explicitly sampled test fixtures, including duplicates, at each selected input count. Do not generate exhaustive 32/64-channel datasets or silently downsample an existing run. Record preparation/load peak, resident input and population graphs, evaluation peak, allocation traffic, elapsed time, and complete saved-output identity. Larger-input evaluation time may dominate sorter materialization; the earlier materialization-only speedups cannot predict that workload's elapsed-time gains.

## Bounded MSRS input preparation and copy removal (2026-11-27)

The production implementation now packs an input sequence while retaining at most 512 Boolean rows. `MsasPfx.MakeSortableBitv512Test` streams into that packer instead of materializing all Boolean rows first. Independent prefix components are combined in their existing first-occurrence order without sorting the complete Cartesian product. Each component's local image/deduplication data remains resident; this is not a constant-memory algorithm for arbitrary connected prefixes.

SGD prepares one packed evaluation view for a direct run. Batch execution shares that view through the existing preparation cache for common input references, and can release the original shared Boolean representation after preparation for a fixed batch. Distinct datasets in a sweep are not all retained in that cache. The existing live-queue input-retention policy is unchanged.

The evaluator copies input vectors directly into reusable worker scratch. The network-parallel path no longer clones the entire packed test set, and the count-only block path reuses a source buffer and a work buffer rather than allocating a source vector array per block. Those two buffers occupy 8 KiB per active worker at 64 channels, excluding comparator counters. Public defensive-copy getters remain intact. The original dynamic scheduling is retained. An intermediate fixed-partition experiment reduced counter-allocation traffic but produced slower trials; it was removed rather than introducing another scheduling policy.

The final packed dataset still resides in memory. These changes do not implement chunked on-disk evaluation, remove codec loading buffers, change the existing 1 GiB raw / 256 MiB compressed payload limits, or alter count-field ranges. No memory-cap policy, model representation, selection rule, random sequence, evaluation detail, or persistence schema changed in this implementation.

### Workload and measurement scope

`MeasureMsrsInputs.fs` is compiled against separately frozen baseline and candidate assemblies. Each run uses MSRS, two pools of 64 members, three evolved generations plus generation zero, 128 stored suffix stages, one child per parent, Random initial selection with seed 7, LCG/V2 mutation, and eight evaluation workers. Mutation rate is 0.1 with operation weights 0.3/0.3/0.4; duplicate-hash filtering and per-generation cutoff adjustment are enabled. Both builds use a 25% Windows CPU cap, server GC with `DOTNET_PROCESSOR_COUNT=8`, and no hard memory cap. These are input-size benchmarks, not repetitions of the earlier 1,024-/2,048-member experiments.

All fixtures use an adjacent-pair prefix. At 24 channels, all 531,441 distinct prefix images are generated through the production prefix enumerator. At 32 and 64 channels, the fixture contains 4,194,307 distinct, deterministically selected prefix images. A coprime stride through the ternary pair-state space distributes values across every channel; an untimed coverage check verifies each channel has between 20% and 80% ones. The 64-channel fixture uses version 2, which corrects a biased early pilot. Neither larger-width fixture is an exhaustive filtered universe or a full binary test set. No user dataset was downsampled. All three counts include a partial final SIMD block.

The primary timer covers input generation/packing, model generation, evolution, and saving actual FileDb snapshots and summaries. It excludes the later input/output hash audit. These are production-core measurements, not a full CLI workspace/preflight benchmark. A separate saved-input comparison includes production FileDb decoding before the same evolution and output saving. No other benchmark, build, test, or profiler launched for this task ran alongside timed trials.

### Generated-input results

Two alternating baseline/candidate pairs per width, summarized by medians (the midpoint for two trials). Peak working set measures resident RAM; peak committed memory is a separate Windows job measurement. Each entry is **baseline → final implementation**.

| Channels | Filtered inputs | Runtime median | Runtime range | Peak resident RAM | Peak committed memory |
| ---: | ---: | ---: | --- | ---: | ---: |
| 24 | 531,441 | 4.93 → 4.71 s | 4.74–5.13 → 4.50–4.92 s | 234.4 → 136.2 MiB | 233.0 → 114.3 MiB |
| 32 | 4,194,307 | 34.96 → 33.67 s | 33.79–36.13 → 33.12–34.21 s | 818.5 → 208.0 MiB | 903.2 → 193.5 MiB |
| 64 | 4,194,307 | 101.83 → 91.12 s | 67.98–135.67 → 71.07–111.16 s | 1,097.4 → 350.6 MiB | 1,181.9 → 351.0 MiB |

Median peak resident RAM fell by approximately **42%, 75%, and 68%**. Maximum observed candidate commitment was 114.7 / 193.8 / 361.6 MiB respectively. Median preparation time fell from 0.64 / 1.23 / 1.72 seconds to 0.49 / 0.80 / 1.10 seconds. Most elapsed time remains evaluation and model work, so preparation improvements alone cannot imply a large end-to-end speedup.

Runtime was highly variable at 64 channels, including a twofold variation in the unchanged baseline. Machine-wide conditions were not controlled, and no cause for that variation was established. The lower median is not evidence of a dependable 10.5% speedup. The consistent finding is lower peak memory. Median managed allocation traffic was 1.44 → 1.49 GiB at 24 channels, 3.39 → 2.79 GiB at 32, and 6.57 → 6.07 GiB at 64: lower live memory does not necessarily mean lower total allocation in every case.

### Loading saved packed inputs

One additional baseline/candidate pair per width loads the same baseline-generated packed MessagePack input file, then runs the same model generation, evolution, and saving. These single pairs are supplemental measurements, not stable runtime estimates.

| Channels | Runtime | Peak resident RAM | Peak committed memory |
| ---: | ---: | ---: | ---: |
| 24 | 6.52 → 6.59 s | 135.3 → 138.4 MiB | 113.1 → 125.8 MiB |
| 32 | 60.39 → 62.49 s | 237.7 → 226.5 MiB | 229.1 → 217.4 MiB |
| 64 | 118.81 → 116.11 s | 472.4 → 407.2 MiB | 502.5 → 418.3 MiB |

The large generated-input savings must not be presented as the saving for an existing packed-input run. Here resident memory is essentially unchanged at 24 channels and falls by about 5% / 14% at 32 / 64. Timings differ by only approximately 1–3.5%, with both increases and decreases. Loading saved Boolean datasets was not separately benchmarked; decoding their original Boolean object graph can still dominate a job's peak before conversion. Sharing prepared inputs across multiple work items is covered by execution tests but is not quantified by this single-job harness.

### Identity and validation

The 12 primary runs and six loaded-input runs produced 144 actual MessagePack snapshot/summary files. All were rehashed after benchmarking. Comparing every run to its width's first baseline gives **120 identical complete-file comparisons**, preserving the envelope as well as the payload. The three independently generated saved packed-input files also match byte-for-byte. Input IDs, ordered vector contents, active-lane counts, and full-file hashes are recorded per run.

`VerifySgdReplay.fsx` additionally compares 108 snapshots and 108 summaries across MSCE/MSRS/MSUF4, both mutator variants, selection/duplicate settings, worker counts, checkpoint resume, and immutability of earlier generations. The baseline and final replay manifests have identical SHA-256 `32F03171562EF42B9A1717C70003FDDC20408621CBEE8306402572E8E5BE1513`.

All 83 Sorting, 91 Evaluation, and 250 FileDb tests pass. New coverage checks streaming pack order/duplicates/partial blocks/disposal, randomized prefix order against brute force, lazy consumption of a huge 62-channel prefix image, and execution after prepared source files become unavailable. The WPF suite passed 1,467 tests and exposed one stale assertion for the earlier soft-memory-policy log wording; that assertion was updated and its terminal-handoff test passed on rerun. Release solution and benchmark builds succeeded; the solution retains one unrelated xUnit2031 warning in `WorkspaceImportFunctionTests.cs`.

Final manifests verify the frozen baseline and candidate files, all 82 normal CLI output files against the measured candidate, and 19 shared WPF assemblies against that candidate. The report is `artifacts/msrs-inputs-20261127/final-verification.json`. Original `C:/GuiSpace` data was not modified.

### Artifacts and reproduction

The final measurements are `artifacts/msrs-inputs-20261127/final-dynamic-pairs/measurements.json` and `final-loaded-pairs/measurements.json`; their summaries are `final-dynamic-summary.json` and `final-loaded-summary.json`. Frozen builds, harness projects, packed fixtures, raw stdout/stderr, saved outputs, and replay manifests are retained in the same artifact root. `measurement-notes.txt` identifies excluded pilots and superseded scheduling experiments. Earlier `final-paired-8-workers` and `loaded-pairs` folders measured the discarded fixed-partition version and must not be substituted for the final results.

With the frozen harness projects built in Release, use fresh destinations:

```powershell
./benchmarks/BenchmarkMsrsInputs.ps1 -BuildRoot artifacts/msrs-inputs-20261127 `
  -Output artifacts/msrs-inputs-new-generated -Repetitions 2

./benchmarks/BenchmarkMsrsInputs.ps1 -BuildRoot artifacts/msrs-inputs-20261127 `
  -Output artifacts/msrs-inputs-new-loaded -Repetitions 1 -Mode load-evolve `
  -InputFixtures artifacts/msrs-inputs-20261127/fixtures

./benchmarks/AnalyzeMsrsInputs.ps1 `
  -Measurements artifacts/msrs-inputs-new-generated/measurements.json `
  -Output artifacts/msrs-inputs-new-generated/summary.json
```

`MeasureMsrsInputs.fs` also has a `fixture` mode for generating the saved inputs. Its arguments are channel count, test count, workers, members per pool, generations, suffix stages, mode, and a fresh output directory. A loaded-input invocation adds the fixture directory as its final argument. Use the identical workload arguments when generating and loading a fixture, since they form its deterministic identity.

## Compact evolution evaluations and MSRS stages (2026-11-27)

Evolution now constructs and retains V1 evaluations directly, including prefix-aware metrics. It does not construct a temporary V2 evaluation and then discard its comparator-use records. The evaluator still needs temporary integer usage counters to calculate exact used-comparator statistics. Seed preparation, children, parent reevaluation, and resumed populations all use V1. New `SorterPoolSet` checkpoints contain V1; loading an old V2 checkpoint converts its evaluations in memory. Existing checkpoint files are not rewritten automatically. The DTO version remains 2 because V1 was already a supported evaluation variant.

`StandardSgd.evaluateMemberDetails` explicitly reevaluates a selected member against the original test inputs and returns V2 detail without attaching it to the population. It reconstructs through the saved last-used comparator, preserving the original evaluated-sorter identity even if the pool cutoff subsequently changed, and rejects a mismatch in any saved V1 field. This is a library API, not an automatically invoked inspector action. On a large test set, requesting detail still costs an evaluation.

MSRS expansion now stops at the requested suffix cutoff. Mutation avoids a redundant permutation-array copy, reads mapping entries without copying an entire permutation, and shares an unchanged immutable stage after consuming the same random choices. Public defensive-copy boundaries remain intact. These changes preserve comparator order, random consumption, model/member IDs, mutation cursors, selection ordering, and cutoff behavior. No flat model representation, reconstruction of winning children, new scheduler, or general-purpose buffer pool was added.

### Benchmark scope and separate build comparisons

`MeasureCompactEvolution.fs` compares three frozen builds: **baseline** is the implementation after the preceding bounded-input work, **V1** adds only compact evolution/checkpoints and explicit detail reconstruction, and **combined** also adds the MSRS changes. Each width has two trials per build, ordered baseline/V1/combined and then combined/V1/baseline. Trials are sequential; no build, test, other benchmark, or profiler launched for this task ran alongside them.

The workload loads the existing packed fixtures described above: 531,441 filtered inputs at 24 channels and 4,194,307 at both 32 and 64. The larger fixtures are fixed subsets of prefix images, not exhaustive filtered universes. All channels are exercised, and all counts include a partial final SIMD block. Each trial has two pools of 64 members, 128 stored suffix stages, three evolved generations plus generation zero, one child per parent, and eight workers. The mutation/selection settings match the preceding input benchmark. All builds use server GC with eight reported processors, a 25% Windows CPU cap, and no hard memory cap. Generation-zero seed contents are explicitly kept alive in all builds.

Timing covers FileDb input loading, model generation, evolution, and four actual checkpoint/summary saves. Hash audits, selected-member detail reconstruction, and heap inspection are outside the measured interval. These are production-core measurements with 128 total members, not a full CLI sweep or a rerun of the earlier 1,024-/2,048-member experiments. All values below are medians, with the midpoint used for two trials.

| Channels | Build | Runtime (range), seconds | Peak resident MiB | Peak committed MiB | Allocated GiB | Four checkpoints, MiB |
| ---: | --- | ---: | ---: | ---: | ---: | ---: |
| 24 | Baseline | 4.03 (4.03–4.04) | 146.8 | 126.4 | 1.10 | 2.182 |
| 24 | V1 | 4.42 (4.19–4.65) | 133.4 | 107.7 | 0.85 | 1.423 |
| 24 | Combined | 3.72 (3.66–3.77) | 124.6 | 101.0 | 0.94 | 1.423 |
| 32 | Baseline | 35.59 (31.86–39.33) | 243.9 | 229.0 | 1.84 | 3.405 |
| 32 | V1 | 32.55 (31.96–33.14) | 225.1 | 204.0 | 1.75 | 1.978 |
| 32 | Combined | 34.10 (33.27–34.92) | 220.8 | 200.4 | 1.77 | 1.978 |
| 64 | Baseline | 65.02 (63.58–66.47) | 461.7 | 450.8 | 5.22 | 8.316 |
| 64 | V1 | 73.09 (66.43–79.75) | 556.3 | 545.8 | 4.89 | 4.291 |
| 64 | Combined | 65.82 (63.76–67.87) | 461.0 | 449.1 | 4.64 | 4.291 |

Combined median peak resident RAM fell 15.2% at 24 channels and 9.5% at 32; at 64 it was essentially unchanged. The V1-only build actually had a higher whole-process peak at 64, despite smaller live evaluations. This illustrates why retained-object savings cannot be used as a prediction of process peak RAM. The combined build reduced median allocation traffic by 14.2%, 3.8%, and 11.2%, but allocation traffic varied between identical trials, particularly at larger input sizes. Dynamic parallel evaluator state and GC behavior remain in place; this experiment does not isolate the cause of that variation.

The 24-channel combined runtime was lower in both trials. At 32 and 64 the baseline and combined ranges overlap, and there is no dependable end-to-end speedup established by these two-trial comparisons. The 64-channel median was 1.2% slower. The V1-only 64-channel result was also slower; the combined build returned it to approximately baseline runtime. No claim of a universal speedup is warranted. Checkpoint savings are deterministic: **34.8%, 41.9%, and 48.4%** at 24, 32, and 64 channels respectively.

### Retained models versus evaluations

Six separate runs use an external ClrMD heap walk at the final live generation, after collection, deduplicating shared object addresses. These runs are excluded from the timing table. The table compares baseline with the combined implementation. Model/evaluation columns cover only the final population; the last column also includes additional contents retained by generation-zero seeds, without counting shared objects twice. Input data, evaluator scratch, serializer buffers, and other process objects are outside these population totals.

| Channels | Final model graph, MiB | Final evaluations, MiB | Entire final population, MiB | Population plus seed contents, MiB |
| ---: | ---: | ---: | ---: | ---: |
| 24 | 1.004 → 0.928 | 1.043 → 0.0127 | 2.060 → 0.955 | 5.503 → 3.358 |
| 32 | 1.236 → 1.144 | 1.665 → 0.0127 | 2.915 → 1.170 | 7.330 → 3.896 |
| 64 | 1.731 → 1.586 | 4.056 → 0.0127 | 5.801 → 1.612 | 14.462 → 6.044 |

For these 128-member MSRS populations, V2 evaluations occupied about 51%, 57%, and 70% of the retained final graph. V1 evaluation storage is 13,348 bytes at each width, a 98.8–99.7% reduction in that component. The whole retained final population falls by approximately 54%, 60%, and 72%. Unchanged-stage sharing reduces the final model graph by about 7–8%. These are measurements for this population, mutation history, and model length, not a claim that every larger pool or longer run will have the same proportions. They also do not imply equivalent reductions in whole-job peak RAM: the 64-channel timing experiment demonstrates that distinction.

### Selection buffers and remaining work

The heap harness separately runs an allocation-only probe over ranking, retention, cutoff adjustment, and pruning, using repeated final models with unique member IDs. It retains duplicates to exercise a full second sort and averages 100 passes. At 64 members per pool / 128 candidates it allocates approximately 0.31–0.32 MiB per pass across the three widths. Synthetic 1,024-member and 2,048-member probes allocate about 8.9–9.7 MiB and 20.1–21.8 MiB respectively. These totals include sorting keys/tuples and temporary records, not just array backing storage. They are not full large-population benchmarks or measured savings from pooling.

At the measured 64-member pool size, even six such selection passes represent only roughly 2 MiB against whole-run allocation traffic of 0.94–4.64 GiB. This does not justify introducing reusable reference-buffer ownership and clearing rules now. General buffer pooling is deferred; revisit it if a larger-population profile makes ranking a material cost. Candidate generation/evaluation remains bounded in batches of 128, while surviving and losing candidate models remain available through selection. Reconstructing only winning children or flattening all model structures remains a separate, more complex optimization. The retained-model graph is now the main population component, but the packed test set and execution scratch still need consideration before choosing job concurrency.

### Identity, resume, and tests

All 18 primary runs and six heap runs agree on input identity and ordered contents, every saved checkpoint after normalizing evaluation variants to V1, byte-identical summary files, and full V2 detail reconstructed for selected members at generations zero and three. The primary comparison covers 60 normalized snapshot comparisons, 60 complete summary-file comparisons, and 120 selected-detail comparisons against each width's first baseline. All 192 saved checkpoint/summary files and three existing fixture files were rehashed after the runs. V1-only and combined checkpoint files are byte-identical to each other. They intentionally differ from old V2 checkpoint bytes by omitting detailed comparator usage.

`VerifyCompactSgdReplay.fsx` additionally checks 108 snapshots and 108 summaries across MSCE, MSRS, and MSUF4, both mutation variants, selection/duplicate settings, worker counts, preservation of earlier generations, and checkpoint resume. Both candidate builds also resume the baseline's actual V2 checkpoint files. The three replay manifests have identical SHA-256 `8C7A287DE8D81B69CE10E394D7D43B61F38ABAADBF68EB96F70D83EADE1D549A`.

Release solution build succeeded. All 199 Models, 95 Evaluation, 93 Permutations, 250 FileDb, and 1,468 WPF tests pass (2,105 total). New tests compare direct V1 with V2-to-V1 metrics for scalar/SIMD inputs, prefixes, cutoffs, duplicate inputs, and a partial SIMD block; verify detail reconstruction and old checkpoint conversion; preserve MSRS comparator order at 24/32/64 channels; and verify unchanged-stage reuse consumes the original random choices. The solution retains one unrelated xUnit2031 warning in `WorkspaceImportFunctionTests.cs`.

The final audit verifies 82 files in each of the three frozen builds, 82 normal CLI output files against the combined build, and 19 shared WPF assemblies against it. Original `C:/GuiSpace` data was not modified.

### Artifacts and reproduction

`artifacts/v1-msrs-20261127` contains the three frozen CLI builds and harness projects, `paired/measurements.json`, `paired-summary.json`, `heap-summary.json`, individual heap censuses and selection probes, actual saved outputs, replay manifests/old checkpoints, test logs, and `final-verification.json`. `verify-final.ps1` rechecks all file/build hashes and semantic comparison manifests. The previous task's packed fixtures remain under `artifacts/msrs-inputs-20261127/fixtures`.

With the three frozen harnesses built, use a fresh output directory:

```powershell
./benchmarks/BenchmarkCompactEvolution.ps1 `
  -BuildRoot artifacts/v1-msrs-20261127 `
  -Fixtures artifacts/msrs-inputs-20261127/fixtures `
  -Output artifacts/compact-evolution-new -Repetitions 2

./benchmarks/AnalyzeCompactEvolution.ps1 `
  -Measurements artifacts/compact-evolution-new/measurements.json `
  -Output artifacts/compact-evolution-new/summary.json
```

The harness accepts width, input count, workers, members per pool, generations, stored stages, mode (`measure` or `heap`), fresh output directory, and fixture directory. Workload arguments must match the fixture identity. `InspectRetainedHeap.cs` accepts an optional fifth argument naming a JSON string-array file of child arguments; omitting it preserves its earlier invocation format. Heap mode requires that inspector and is intentionally separate from timed measurements.

## Larger MSRS populations with compact evaluations (2026-11-27)

`MeasureLargeMsrsPools.fs` compares the same frozen pre-V1 baseline and combined V1/MSRS implementation used above, at **1,024 and 2,048 members per pool**, with two pools in each run. These are 2,048 and 4,096 total surviving members. Both builds use identical initial models, mutation settings, and saved filtered inputs. The harness decouples fixture identity from population size so it can reuse the existing packed input files without regenerating or downsampling them.

The 24-channel fixture contains all 531,441 distinct images of an adjacent-pair prefix. The 32- and 64-channel fixtures each contain the same 4,194,307 fixed, distinct prefix images used above, with all channels exercised and a partial final SIMD block. These larger-width fixtures are subsets, not exhaustive filtered universes. Each workload uses 128 stored suffix stages, Random initial selection with seed 7, LCG/V2 mutation at rate 0.1 with operation weights 0.3/0.3/0.4, one child per parent, all parents eligible for retention, duplicate-hash filtering, `SortedFractionForSizeCutoff` set to 0.8, and cutoff adjustment every generation. Four checkpoints and summaries are saved: generation zero and three evolved generations. Generation-zero seed contents remain rooted in both builds.

Two trials per build run in baseline/current/current/baseline order for each width/population combination. All benchmark processes run sequentially, with no concurrent builds, tests, or profiling launched for this task. Each process uses **25 workers, an 80% Windows CPU cap, server GC with 25 reported processors, and no hard memory cap**. This differs from the preceding small-pool benchmark's eight workers and 25% CPU cap; compare builds within this experiment rather than scaling the earlier wall times directly. The harness invokes production evolution and FileDb persistence, not the CLI sweep scheduler, so it does not measure Auto-job overlap or soft-target admission behavior.

The primary timer and native peak counters include input loading, model generation, evolution, and saving actual checkpoints and summaries. Input/output hashing and selected-member detail reconstruction occur after those counters are captured. Resume checks use additional fresh processes, loading a saved generation-two checkpoint and continuing to generation three. Each workload checks baseline-from-baseline, current-from-current, and current-from-baseline V2 checkpoints. Resume measurements are recorded separately and are not included in primary medians. Full checkpoint contents are compared after normalizing evaluations to V1; summary files and repeated checkpoints within a build are compared byte-for-byte.

### Peak RAM and runtime

All 24 primary runs completed successfully. Values below are medians of two trials per build (the midpoint of the two measurements). Arrows run from the frozen baseline to the current combined implementation. Member counts are **per pool**, and each process contains two pools.

| Channels | Members/pool | Runtime, seconds | Peak resident MiB | Resident reduction | Peak committed MiB |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 24 | 1,024 | 28.72 → 27.51 | 565.1 → 370.0 | 34.5% | 696.9 → 438.3 |
| 24 | 2,048 | 61.17 → 55.92 | 980.7 → 595.5 | 39.3% | 1,077.9 → 688.2 |
| 32 | 1,024 | 384.51 → 550.74 | 681.9 → 479.6 | 29.7% | 808.6 → 529.0 |
| 32 | 2,048 | 837.96 → 857.59 | 1,056.5 → 662.5 | 37.3% | 1,208.0 → 824.9 |
| 64 | 1,024 | 763.05 → 780.86 | 1,427.1 → 725.2 | 49.2% | 1,505.5 → 746.3 |
| 64 | 2,048 | 935.41 → 921.51 | 2,244.6 → 1,205.7 | 46.3% | 2,326.7 → 1,271.8 |

The RAM improvement is consistent: every current-code trial has lower resident and committed peaks than either baseline trial for its workload. The largest workload falls from a median 2.19 GiB resident / 2.27 GiB committed to 1.18 / 1.24 GiB. Its current-code resident range is 1.03–1.32 GiB, so the median should not be treated as a hard capacity requirement. No primary run threw an out-of-memory exception. These measurements cover the fixed test sets and three evolved generations; they do not establish a maximum supported population or predict memory for larger input sets, longer evolution, or overlapping jobs.

Runtime is mixed. At 24 channels the median is 4.2% and 8.6% faster. At 32 channels / 1,024 members, **both current-code trials are slower than either baseline trial**, with a 43.2% increase in median wall time and a 44.3% increase in CPU time. This is an observed regression that merits a focused profile before claiming an execution-time improvement. The other three larger-width cases have median changes within 2.4%, but some baseline ranges are very wide. These two-trial results do not establish a general speedup or isolate the source of timing variation. Both builds used the same runtime configuration and CPU limit; no causal explanation is inferred from the timing data alone.

| Channels | Members/pool | Baseline runtime range, seconds | Current runtime range, seconds | Baseline resident range, MiB | Current resident range, MiB |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 24 | 1,024 | 27.08–30.35 | 26.76–28.27 | 554.0–576.2 | 366.6–373.4 |
| 24 | 2,048 | 57.73–64.61 | 55.83–56.00 | 962.8–998.5 | 589.9–601.1 |
| 32 | 1,024 | 339.64–429.39 | 546.91–554.57 | 639.5–724.3 | 474.4–484.9 |
| 32 | 2,048 | 610.01–1,065.91 | 846.37–868.81 | 1,023.6–1,089.4 | 660.9–664.2 |
| 64 | 1,024 | 495.88–1,030.22 | 738.83–822.88 | 1,276.3–1,578.0 | 724.5–726.0 |
| 64 | 2,048 | 922.59–948.23 | 895.92–947.10 | 2,222.7–2,266.5 | 1,059.6–1,351.7 |

### Allocations and saved checkpoint size

Checkpoint size is deterministic across repeats. Compact V1 checkpoints are 31–47% smaller, with identical models and scalar evolution state. Their bytes intentionally differ from the baseline's V2 checkpoints because comparator-use arrays are omitted. Allocation traffic is a cumulative total, not retained memory or peak RAM, and varies across identical runs. In particular, 32 channels / 2,048 members allocates more in the current build despite using less peak RAM; this experiment does not isolate that allocation difference.

| Channels | Members/pool | Allocated GiB | Four checkpoints, MiB | Checkpoint reduction |
| ---: | ---: | ---: | ---: | ---: |
| 24 | 1,024 | 16.17 → 11.24 | 38.42 → 26.28 | 31.6% |
| 24 | 2,048 | 23.17 → 17.32 | 77.72 → 53.40 | 31.3% |
| 32 | 1,024 | 15.69 → 14.63 | 58.00 → 35.12 | 39.4% |
| 32 | 2,048 | 29.57 → 35.17 | 116.79 → 71.12 | 39.1% |
| 64 | 1,024 | 79.02 → 64.01 | 132.98 → 70.13 | 47.3% |
| 64 | 2,048 | 122.44 → 103.07 | 266.11 → 140.45 | 47.2% |

### Results and checkpoint-resume verification

All **24 primary runs and 18 fresh-process resume runs** passed. Both pools retained the requested member count at every saved generation. The comparison covers ordered input contents and identity, every saved model/member and scalar evaluation field, pool cutoffs, member ordering, IDs, generation and mutation state, and byte-identical summary files. Full V2 comparator-use detail for selected members at the first and final observed generations also agrees with detail reconstructed by the current build. This detail audit samples two members per pool; checkpoint-state comparisons cover every member.

Each of the six workloads resumed generation two in three separate processes: baseline from its V2 checkpoint, current from its V1 checkpoint, and current from the baseline V2 checkpoint. Every resumed trajectory matched uninterrupted evolution. Within the resuming build, the complete saved checkpoint and summary bytes matched its uninterrupted run, including the V1 files produced after loading legacy V2 checkpoints. Repeated complete runs also produced identical files within each build. Cross-build checkpoint bytes intentionally differ because of the approved V2-to-V1 format change; normalized checkpoint contents and summary bytes match.

The following restart measurements are single runs, separate from the primary two-trial medians. Each cell shows **seconds / peak resident MiB** for loading generation two, saving it, and evolving/saving generation three. Full committed-memory values are in `resume-summary.json`. Restart peaks can differ from initial-run peaks: at 64 channels / 2,048 members, the compact restart peaks at 1.13 GiB resident while loading the legacy V2 checkpoint peaks at 1.75 GiB. At 32 channels / 2,048 members, the legacy-conversion resident peak is slightly above the baseline restart. These measurements do not establish a restart-speed advantage.

| Channels | Members/pool | Baseline from V2 | Current from V1 | Current from baseline V2 |
| ---: | ---: | ---: | ---: | ---: |
| 24 | 1,024 | 9.28 / 523.7 | 8.51 / 392.1 | 8.68 / 470.0 |
| 24 | 2,048 | 17.14 / 824.1 | 16.34 / 581.2 | 15.68 / 803.7 |
| 32 | 1,024 | 63.21 / 634.5 | 66.58 / 466.2 | 67.52 / 579.0 |
| 32 | 2,048 | 137.22 / 1,120.4 | 130.20 / 744.3 | 131.21 / 1,146.8 |
| 64 | 1,024 | 134.75 / 1,259.1 | 138.52 / 978.4 | 137.93 / 1,235.6 |
| 64 | 2,048 | 269.49 / 1,892.8 | 270.32 / 1,154.1 | 262.77 / 1,795.1 |

The final audit rehashed all **267 saved data files**: 192 primary checkpoint/summary files, 72 resume checkpoint/summary files, and the three original packed fixtures. It also verified all 86 files in each frozen harness output and all 82 files in each original frozen product build. No run reported an out-of-memory exception. The two Release harness builds succeeded without warnings or errors, and a separate 16-member smoke matrix passed before the larger experiment; smoke runs are excluded from every table above. This task changes benchmark scripts and this report only. The production test suite was not rerun because production code was unchanged. Original `C:/GuiSpace` data was not modified.

### Artifacts and reproduction

`artifacts/msrs-large-pools-20261127` contains the baseline/current harness projects and frozen outputs, source copies, pre-run build manifests, `summary.json`, `resume-summary.json`, `final-verification.json`, and `product-provenance-verification.json`. Its `paired` directory contains `measurements.json`, `resumes.json`, per-process logs and measurements, and all actual saved checkpoint/summary files. `status.json` records completion with 24 primary and 18 resume runs. The frozen product references remain under `artifacts/v1-msrs-20261127/{baseline,optimized}`, and the unchanged fixtures remain under `artifacts/msrs-inputs-20261127/fixtures`.

These are the commands used with the two frozen harnesses already built. The runner requires a fresh output directory; for a rerun, change `-Output` and the corresponding analyzer/verifier input paths. The verifier writes its final audit to `BuildRoot/final-verification.json`.

```powershell
./benchmarks/BenchmarkLargeMsrsPools.ps1 `
  -BuildRoot artifacts/msrs-large-pools-20261127 `
  -Fixtures artifacts/msrs-inputs-20261127/fixtures `
  -Output artifacts/msrs-large-pools-20261127/paired -Repetitions 2

./benchmarks/AnalyzeLargeMsrsPools.ps1 `
  -Measurements artifacts/msrs-large-pools-20261127/paired/measurements.json `
  -Output artifacts/msrs-large-pools-20261127/summary.json

./benchmarks/VerifyLargeMsrsPools.ps1 `
  -BuildRoot artifacts/msrs-large-pools-20261127 `
  -Runs artifacts/msrs-large-pools-20261127/paired `
  -Fixtures artifacts/msrs-inputs-20261127/fixtures
```

`MeasureLargeMsrsPools.fs` accepts width, input count, workers, members per pool, generations, stored stages, mode (`measure` or `resume`), a fresh destination directory, and the fixture directory. Resume mode additionally accepts the source run directory and loads generation `generations - 1`. The runner fixes three generations and 128 stored stages, alternates trial order, stops on any mismatch, and then runs all three restart paths per workload. By default, `VerifyLargeMsrsPools.ps1` expects the complete two-trial, six-workload matrix; explicit width, population, build, and repetition parameters also support focused comparisons.

## Retained-parent evaluation reuse at 32 channels (2026-11-28)

### Investigating the reported slowdown

The preceding two-trial comparison measured 384.51 seconds for the pre-V1 baseline versus 550.74 seconds for the compact V1/MSRS build, an observed 43.2% slowdown. This investigation preserves both of those exact frozen harnesses and adds a third build containing only the retained-parent reuse change described below. It does not attribute the earlier timing gap to V1 merely because the gap appeared after that change.

Two separate sampled-thread-time/GC traces resume the same 32-channel, 1,024-member workload from generation two. The baseline trace took 135.51 seconds and the compact trace 113.23 seconds. These profiled runs do not reproduce the direction of the earlier gap and are excluded from benchmark medians. Both profiles are dominated by the parallel bit-vector evaluation loop; materialization and serialization are small contributors. All 36 method bodies in `CeBlockOpsBitv512`, including its generated closures, have identical IL after resolving metadata tokens between the two frozen builds. This establishes equality of the managed method bodies, not equality of JIT-generated machine code or runtime scheduling.

Recorded GC/GC-preparation suspension time was 0.188 seconds for the baseline and 0.183 seconds for the compact build. Other runtime suspensions, including sampling overhead, are kept separate. Neither trace lost events. These profiles do not identify GC pauses as the cause of the earlier slowdown, and their instrumented wall times are not a replacement for unprofiled trials.

### Removing repeated evaluations

`StandardSgd` previously reevaluated all retained parents whenever cutoff adjustment was enabled. In this workload, every retained parent's materialized sorter ID remains unchanged: the 10% padding still includes the same network even where the raw cutoff decreases. Inspection of the six saved pool states before the three evolved generations finds **6,144 of 6,144 retained-parent evaluations redundant**. Initial and child evaluations account for another 8,192 evaluations. Reusing the parents therefore removes 42.9% of full test-set evaluations without changing which models are generated or selected.

The new private helper materializes the parent at the requested cutoff and compares its sorter ID with the saved evaluation's ID. That identity includes the model, fixed prefix, and ordered suffix. Only an exact match with a full-test-set evaluation reuses the scalar evaluation; every changed sequence or named-subset evaluation goes through the existing bounded evaluator. No checkpoint fields, persistent cache, new scheduling policy, hard memory limit, or detailed V2 evaluations are introduced. The existing 128-model evaluation batches, selection, duplicate handling, tie-breaking, and mutation cursors remain in place.

### Controlled benchmark design

The main comparison uses three fresh processes per build: `baseline` is the pre-V1 build, `compact` is the unchanged V1/MSRS build from the preceding experiment, and `reuse` adds only the exact-network parent reuse. Trial order rotates baseline/compact/reuse, compact/reuse/baseline, then reuse/baseline/compact. Runs are sequential, with no other benchmark, build, test, or profiler launched for this task alongside them.

Every run uses two 1,024-member MSRS pools, the same 4,194,307 saved filtered inputs at 32 channels, 128 stored stages, generation zero plus three evolved generations, 25 workers, an 80% CPU cap, server GC, and no hard memory cap. Generation-zero seed contents remain rooted. Timing includes loading, evolution, and four actual checkpoint/summary saves; hashing and selected-member detail reconstruction are outside it. Six additional fresh-process checks cover each build's native resume and resume from each preceding build, including the new build loading both pre-change V1 and legacy V2 checkpoints. Their measurements are separate from primary medians.

### Measured runtime and peak RAM

All nine primary runs completed successfully. The following values are medians of three trials; RAM columns are medians of the individual processes' native peak counters.

| Build | Runtime, seconds | CPU seconds | Peak resident MiB | Peak committed MiB | Allocated GiB |
| --- | ---: | ---: | ---: | ---: | ---: |
| Pre-V1 baseline | 528.46 | 12,566.94 | 710.1 | 823.9 | 17.79 |
| Unchanged compact V1 | 490.66 | 11,554.06 | 513.0 | 607.8 | 17.70 |
| Compact V1 with parent reuse | 282.29 | 6,651.22 | 484.7 | 534.9 | 14.36 |

Parent reuse reduces median wall time **42.5% versus the unchanged compact build**, and 46.6% versus the pre-V1 baseline. Every reuse trial is faster than every control trial. Its median resident peak is another 5.5% below the compact build and 31.7% below the pre-V1 baseline. Median committed memory also falls. Individual committed peaks overlap between the two V1 builds, so this is not a claim that every run improves every memory counter.

| Build | Runtime range, seconds | Resident range, MiB | Committed range, MiB | Allocated range, GiB |
| --- | ---: | ---: | ---: | ---: |
| Pre-V1 baseline | 405.74–538.27 | 703.8–718.8 | 786.7–906.4 | 14.36–20.37 |
| Unchanged compact V1 | 469.15–497.44 | 496.9–522.3 | 584.5–619.1 | 12.36–18.46 |
| Compact V1 with parent reuse | 207.72–303.45 | 468.7–496.2 | 529.5–604.2 | 14.08–24.07 |

The original 43.2% slowdown is **not stable under repetition**: the same unchanged compact build is now 7.2% faster in median than the same baseline, and the relative direction differs between rounds. The precise system/runtime cause of that historical timing variation has not been isolated. Identical evaluator IL and small recorded GC pauses do not establish a JIT, clock, or scheduling explanation. Redundant parent evaluation is independently verified avoidable work present in both controls, rather than proof of what caused the earlier build-to-build gap.

Allocation traffic remains variable: one reuse trial allocates 24.07 GiB despite its low resident peak. The median falls, but this change does not guarantee lower allocation traffic on every run. Compact checkpoint size remains exactly **36,823,996 bytes** across the four saved generations, versus 60,815,763 bytes for the pre-V1 baseline. No new checkpoint format or data loss is involved in parent reuse.

These results cover this fixed filtered input set and three evolved generations. They do not establish an exhaustive 32-channel test, a maximum supported pool size, or performance for longer runs or overlapping jobs. An earlier exploratory candidate was superseded by the full-test-set reuse guard; all its timings, and all profiled and smoke timings, are excluded from these tables. Final measurements are under `artifacts/msrs-slowdown-20261128/final/paired`.

### Results and snapshot verification

All nine primary runs preserve the input identity, ordered population contents, every normalized checkpoint field, pool sizes, summary bytes, and sampled reconstructed comparator-use details. The final audit rehashed 97 data files: 72 primary files, 24 resume files, and the original packed input fixture. **Complete V1 checkpoint and summary files are byte-identical between the unchanged compact build and parent reuse.** A separate provenance audit also matches every primary run against the corresponding historical benchmark files and state. The pre-V1 baseline still uses its original V2 checkpoint format; its normalized state and summaries match the V1 builds.

The final Release solution build completed with zero warnings or errors. All 97 evaluation tests and 250 FileDb tests passed. Added scalar/SIMD coverage checks unchanged, shortened, and extended parent networks, fixed prefixes, partial SIMD blocks, and named subsets whose evaluations differ from the full test set. Another 108 snapshot/summary checks across 18 MSCE/MSRS/MSUF4 replay scenarios cover both mutation variants, selection and duplicate policies, immutable earlier snapshots, and worker-count changes. All 108 actual replay checkpoint files and the complete replay manifest match the previous compact build byte-for-byte.

A separate smoke matrix at 24 and 64 channels used two 16-member pools with the same large fixtures. Its six primary runs and twelve fresh-process resume checks all passed, including exact compact/reuse file equality. Those single-trial, smaller-population timings are excluded from the performance tables.

### Checkpoint-resume verification

All six fresh-process 32-channel restart paths passed. Each loads generation two and continues to generation three; every saved checkpoint and summary matches uninterrupted execution in the resuming build byte-for-byte. This includes parent reuse loading both an unchanged V1 checkpoint and a legacy V2 checkpoint. Selected reconstructed comparator-use details also agree. Native and legacy resumes are additionally exercised inside each of the 18 replay scenarios above.

These are individual restart measurements, not repeated-trial medians, and are excluded from the primary comparison. Restart memory is not uniformly lower: loading old V2 checkpoints requires their larger detailed evaluations before conversion.

| Resuming build ← checkpoint source | Seconds | Peak resident MiB | Peak committed MiB |
| --- | ---: | ---: | ---: |
| Baseline ← baseline V2 | 69.39 | 640.9 | 749.4 |
| Compact ← compact V1 | 73.11 | 513.5 | 517.4 |
| Compact ← baseline V2 | 73.46 | 570.4 | 608.1 |
| Reuse ← reuse V1 | 38.62 | 521.1 | 526.1 |
| Reuse ← baseline V2 | 38.29 | 569.6 | 628.4 |
| Reuse ← compact V1 | 35.47 | 471.6 | 531.2 |

### Artifacts and reproduction

`artifacts/msrs-slowdown-20261128/final` contains the three frozen harnesses, pre-run manifests, production/source copies, replay outputs, `reuse-vs-compact.json`, `reuse-vs-baseline.json`, `compact-vs-baseline.json`, `final-verification.json`, `smoke-verification.json`, and `provenance-verification.json`. The audit verified all 86 files in each frozen harness, both historical control harnesses, and all 82 current CLI files against the measured candidate. The production CLI contains the final change; original `C:/GuiSpace` data was not modified. `paired` contains all nine primary and six resume measurements, logs, and actual saved files, with a completed `status.json`.

The parent artifact directory contains the diagnostic traces and summaries, normalized evaluator IL comparison, `reusable-evaluations.json`, and final build/test logs. Its exploratory `paired` directory is explicitly marked cancelled and excluded. Only `final/paired` supplies the new performance tables.

The runner requires a fresh output directory. The following commands reproduce the matrix using the frozen harnesses; change `-Output` and the corresponding input paths for another run. The analyzer's build selectors retain the old two-build defaults when omitted.

```powershell
./benchmarks/BenchmarkLargeMsrsPools.ps1 `
  -BuildRoot artifacts/msrs-slowdown-20261128/final `
  -Fixtures artifacts/msrs-inputs-20261127/fixtures `
  -Output artifacts/msrs-slowdown-20261128/final/paired `
  -Widths 32 -Populations 1024 -Builds baseline,compact,reuse -Repetitions 3

./benchmarks/AnalyzeLargeMsrsPools.ps1 `
  -Measurements artifacts/msrs-slowdown-20261128/final/paired/measurements.json `
  -Output artifacts/msrs-slowdown-20261128/final/reuse-vs-compact.json `
  -BaselineBuild compact -CandidateBuild reuse

./benchmarks/VerifyLargeMsrsPools.ps1 `
  -BuildRoot artifacts/msrs-slowdown-20261128/final `
  -Runs artifacts/msrs-slowdown-20261128/final/paired `
  -Fixtures artifacts/msrs-inputs-20261127/fixtures `
  -Widths 32 -Populations 1024 -Builds baseline,compact,reuse -Repetitions 3 `
  -IdenticalFileBuilds compact,reuse
```

## Full MSRS parent-reuse matrix (2026-11-28)

This follow-up compares the unchanged compact V1 build (`compact`) with the same V1 build plus retained-parent evaluation reuse (`reuse`) at 24, 32, and 64 channels, using both 1,024- and 2,048-member pools. Both harnesses are exact copies of the frozen binaries from the focused investigation above. Production code is unchanged for this benchmark. The baseline in this section is **the pre-reuse V1 build**, not the earlier pre-V1 build.

### Workloads and measurement

Each fresh process contains two pools of the stated member count, 128 stored MSRS stages, generation zero plus three evolved generations, one child per parent, the same deterministic seeds and selection settings, 25 workers, server GC, an 80% CPU limit, and no hard memory cap. Two trials per build alternate order: compact/reuse, then reuse/compact. All benchmark processes run sequentially, without a build, test, or profiler launched for this task alongside them.

The saved filtered input fixtures are unchanged: 531,441 rows at 24 channels and 4,194,307 rows at both 32 and 64 channels. The larger-width fixtures are fixed large subsets, not exhaustive test sets; they exercise every channel and include a partial final SIMD block. Preflight verifies their actual file hashes and identities, both frozen harnesses, the measured production source, and all 82 current CLI files against the previously validated candidate.

Runtime and native peak counters include loading inputs, generating models, evolution, and saving four actual checkpoint/summary pairs. Generation-zero contents remain rooted, matching previous experiments. Hashing and selected-member comparator-detail reconstruction occur after those counters are captured. Results are compared after every process. Separate fresh-process resume checks load generation two and continue through generation three for three paths per workload: compact from compact, reuse from reuse, and reuse from pre-change compact V1 checkpoints. Resume measurements are excluded from primary medians.

### Runtime and peak RAM

All 24 primary runs completed and passed the runner's identity checks. Values below are medians of two trials per build (the midpoint of the two measurements). Arrows run from unchanged compact V1 to V1 with parent reuse. Member counts are per pool; each process contains two pools. RAM columns are medians of the individual runs' native peak counters.

| Channels | Members/pool | Runtime, seconds | Runtime reduction | Peak resident MiB | Peak committed MiB |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 24 | 1,024 | 26.86 → 17.96 | 33.1% | 378.4 → 361.1 | 462.4 → 385.4 |
| 24 | 2,048 | 54.65 → 36.64 | 33.0% | 605.4 → 687.6 | 654.9 → 769.9 |
| 32 | 1,024 | 231.95 → 136.33 | 41.2% | 458.1 → 479.2 | 510.8 → 584.8 |
| 32 | 2,048 | 471.23 → 257.66 | 45.3% | 685.8 → 710.9 | 914.9 → 834.2 |
| 64 | 1,024 | 469.80 → 265.15 | 43.6% | 801.3 → 716.2 | 824.9 → 752.4 |
| 64 | 2,048 | 1,802.35 → 1,229.35 | 31.8% | 1,521.2 → 1,491.1 | 1,534.8 → 1,618.8 |

Both revised-build trials are faster than their corresponding control trial for every workload. Whole-job RAM does **not** improve uniformly: median resident peak increases 13.6% at 24 channels / 2,048 members, 4.6% at 32 / 1,024, and 3.7% at 32 / 2,048. The largest workload's resident median falls only 2.0%, while its committed median rises 5.5%. Its revised-build maximum is **1.87 GiB resident and 2.02 GiB committed**, higher than either control trial's peak. The earlier focused 32-channel memory improvement should therefore not be generalized to every population or execution.

| Channels | Members/pool | Compact runtime range, seconds | Reuse runtime range, seconds | Compact resident range, MiB | Reuse resident range, MiB |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 24 | 1,024 | 26.02–27.70 | 17.72–18.20 | 371.8–385.0 | 343.3–378.9 |
| 24 | 2,048 | 52.90–56.41 | 36.51–36.77 | 600.1–610.8 | 619.0–756.1 |
| 32 | 1,024 | 230.71–233.19 | 132.22–140.43 | 454.3–462.0 | 471.9–486.4 |
| 32 | 2,048 | 460.79–481.66 | 257.63–257.68 | 666.9–704.6 | 681.5–740.3 |
| 64 | 1,024 | 459.32–480.29 | 263.76–266.55 | 770.8–831.8 | 706.2–726.2 |
| 64 | 2,048 | 1,393.95–2,210.75 | 1,000.08–1,458.62 | 1,318.0–1,724.5 | 1,067.7–1,914.6 |

The largest case has substantial within-build variation, and its cross-build runtime ranges overlap. Even generation zero, before parent reuse executes, takes 198.2 versus 350.5 seconds in the two revised-build trials; control initialization takes 230.0 versus 390.2 seconds. These two-trial medians describe this experiment, not a precise general speedup or RAM capacity bound. A read-only attempt to sample Windows processor-frequency counters found the counter object unavailable (`processor-context.json`); no clock or scheduling explanation is established. Committed-memory ranges, CPU time, and allocation traffic are retained in `summary.json` and the individual measurements. Allocation medians also rise in three workloads, so this is not a uniform allocation reduction.

The comparison uses fresh control measurements throughout. Earlier pre-V1 and compact benchmark timings are not mixed into these medians. These runs cover the fixed saved inputs, two pools, and three evolved generations; they do not predict exhaustive 32/64-channel testing, longer evolution, larger input sets, or overlapping jobs.

### Parent-evaluation reuse

After all measured processes exited, `InspectReuseMatrix.fsx` loaded the saved generation-zero, generation-one, and generation-two checkpoints and repeated the production guard: materialize each retained parent with the current padded cutoff, compare its sorter ID with the saved evaluation, and require the default test-subset identity. That default covers the entire supplied filtered fixture, not the exhaustive channel universe. All parents are eligible for retention in these benchmark settings, so inspecting every member covers every retained-parent evaluation.

All 36 pool-generation states permit reuse for every parent. At each channel count, the 1,024-member workload reuses all 6,144 retained-parent evaluations, reducing total network evaluations from 14,336 to 8,192. The 2,048-member workload reuses all 12,288, reducing the total from 28,672 to 16,384. This removes **42.9% of network evaluations in every workload**, including initial evaluation in the denominator. These counts exclude the post-timing detail audits.

The smaller observed speedup at 64 channels / 2,048 members is therefore **not caused by changed cutoffs forcing parent reevaluation**. This count does not predict an exact wall-time improvement: loading, model generation and mutation, materialization, selection, and serialization still run, and the measurements show substantial runtime variation. No specific system/runtime cause is established. The inspection and its per-pool evidence are saved in `reuse-eligibility.json`; no additional production change was made.

### Results and snapshot verification

All 24 primary runs preserve the ordered population contents, IDs, mutation state, scalar evaluations, generation state, requested pool sizes, input identity, summary bytes, and sampled reconstructed comparator-use detail. **Complete V1 checkpoint and summary files are byte-identical between compact and reuse, and between repetitions.** The final audit rehashed 267 data files: 192 primary files, 72 resume files, and all three packed input fixtures. The four-checkpoint byte totals are unchanged in every workload.

A separate provenance audit matches every new primary run against the historical V1 saved-file manifests and the normalized V1 and V2 checkpoint state, input identities, population histories, and sampled detail. It also verifies all 86 files in each frozen harness against the preceding investigation, all 82 current CLI files against the measured candidate, the candidate evaluation DLL, and the copied SGD/test and benchmark sources. These are fresh benchmark and artifact checks; the preceding investigation's Release build and unit tests were not rerun for this documentation-only follow-up.

### Checkpoint-resume verification

All **18 fresh-process restart checks** passed: six workloads, each with compact loading compact V1, reuse loading reuse V1, and reuse loading pre-change compact V1. Each loads generation two and continues through generation three. The resumed trajectories and sampled reconstructed comparator-use details agree across restart paths; every resumed checkpoint and summary file matches the corresponding uninterrupted execution byte-for-byte.

This matrix tests current and pre-change **V1** checkpoint resume. Legacy V2 resume was exercised in the preceding focused investigation and is not repeated here; the historical normalized-state comparison above is a separate check.

Restart measurements are individual trials, stored in `paired/resumes.json`, and excluded from primary medians. Restart RAM is also mixed. For the largest workload, compact's restart takes 670.13 seconds with a 1,296.6 MiB resident peak; reuse takes 348.72 seconds from its own checkpoint and 355.97 seconds from the pre-change checkpoint, with resident peaks of 1,358.3 and 1,508.8 MiB respectively. Their committed peaks are 1,439.1, 1,455.1, and 1,773.6 MiB in the same order.

### Artifacts and reproduction

`artifacts/msrs-reuse-matrix-20261128` holds the two frozen harnesses, their file manifests, the copied production and benchmark sources, `preflight.json`, `summary.json`, `final-verification.json`, `provenance-verification.json`, and `reuse-eligibility.json`, together with the audit and inspection scripts. Its `paired` directory contains all 24 primary and 18 resume measurements, logs, actual saved MessagePack files, and a completed `status.json`. Original `C:/GuiSpace` data is untouched. No production changes or rebuilds were made for this matrix; it uses the exact Release binaries validated in the preceding investigation.

The runner requires a fresh output directory. Change `-Output` and the corresponding analysis/verification paths to repeat these commands:

```powershell
./benchmarks/BenchmarkLargeMsrsPools.ps1 `
  -BuildRoot artifacts/msrs-reuse-matrix-20261128 `
  -Fixtures artifacts/msrs-inputs-20261127/fixtures `
  -Output artifacts/msrs-reuse-matrix-20261128/paired `
  -Widths 24,32,64 -Populations 1024,2048 -Builds compact,reuse -Repetitions 2

./benchmarks/AnalyzeLargeMsrsPools.ps1 `
  -Measurements artifacts/msrs-reuse-matrix-20261128/paired/measurements.json `
  -Output artifacts/msrs-reuse-matrix-20261128/summary.json `
  -BaselineBuild compact -CandidateBuild reuse

./benchmarks/VerifyLargeMsrsPools.ps1 `
  -BuildRoot artifacts/msrs-reuse-matrix-20261128 `
  -Runs artifacts/msrs-reuse-matrix-20261128/paired `
  -Fixtures artifacts/msrs-inputs-20261127/fixtures `
  -Widths 24,32,64 -Populations 1024,2048 -Builds compact,reuse -Repetitions 2 `
  -IdenticalFileBuilds compact,reuse
```
