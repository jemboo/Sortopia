# SorterPoolSet Grid viewer loading and playback

Run the benchmark in a fresh Windows process with a saved toroidal run parameter file.

```powershell
$file = 'C:\Ls_cc-20\Evo\GridSize_128\runParameters\bf0539ac-d188-1307-f228-68af63da3343.msgpack'
dotnet build benchmarks/GridPlayback -c Release
dotnet benchmarks/GridPlayback/bin/Release/net10.0-windows/GridPlayback.dll $file 100
```

## Persistent index and open time

### During execution

For Standard, Scan and Diffuse the file runner builds one entry immediately
after publishing each new permanent summary. It uses the in-memory rows
and reads the payload checksum from the published envelope header. The runner
and viewer share the builder and the index under
`data/results/SorterPoolSummarySet/GridHistory/v2`.
The extra work runs synchronously at batch boundaries
to avoid queuing large sets of rows. Temporary checkpoints and reused output
files skip this step. Copy the results tree, including the index directory,
to reuse the history under a different path or on another machine.

To measure the execution hook without repeating evolution, use a fresh cache
folder and replay the saved summaries. The publication timer covers index
construction and writing each entry. It excludes decoding and simulation.

```powershell
$published = Join-Path 'artifacts' ([guid]::NewGuid().ToString('N'))
dotnet benchmarks/GridPlayback/bin/Release/net10.0-windows/GridPlayback.dll $file --publish $published
dotnet benchmarks/GridPlayback/bin/Release/net10.0-windows/GridPlayback.dll $file 0 $published
```

For `pramsA` the original v1 publication replay took 1.828 seconds across 70
batches, averaging 26 ms per batch. Three fresh viewer processes opened
the indexed history in 3.526, 1.911 and 1.874 seconds. All three reported
70 hits and zero rebuilds. The original v1 index also loaded without a
rebuild. Full run durations depend on generation cost and reporting intervals.

### Viewer-side fallback

Set the transition count to zero to measure opening alone. An optional third
argument redirects the portable index to an isolated folder and disables the
local fallback. Omit it to use normal project storage. Run twice against the
same isolated folder to measure creation and reuse in separate processes.

```powershell
$index = Join-Path 'artifacts' ([guid]::NewGuid().ToString('N'))
dotnet benchmarks/GridPlayback/bin/Release/net10.0-windows/GridPlayback.dll $file 0 $index
dotnet benchmarks/GridPlayback/bin/Release/net10.0-windows/GridPlayback.dll $file 0 $index
```

For the same 70 files of `Ls_cc-20 / Evo / GridSize_128 / pramsA`, timing
starts just before opening the run parameters and ends after rendering the
first frame with the complete history available. Each measurement used a
fresh Release process, with the OS file cache left in its normal state.
The baseline used the paged viewer before disk persistence was added.
These measurements used the original machine-local v1 index.

| Scenario | Open times (seconds) | Median | Reused | Indexed |
|---|---|---:|---:|---:|
| In-memory index only | 33.78, 31.28, 34.71 | 33.78 s | 0 | 70 |
| Build a new persistent index | 32.408, 32.958, 32.891 | 32.891 s | 0 | 70 |
| Reopen with a persistent index | 1.995, 2.122, 1.837 | 1.995 s | 70 | 0 |

Repeat opens took 94.1% less time than the in-memory baseline. All trials
reported 346 generations through 34,500 and 70 saved snapshots. The entries
and one shared layout occupied 9.03 MiB.

### Portable index

Opening the original `pramsA` project promoted 70 matching v1 entries to v2
with zero summaries reindexed. The portable index occupied 9,464,634 bytes
across 70 entries and one layout. A copy with a different project path,
changed summary timestamps and no network snapshots opened all 346 generations
through 34,500. On the same machine after the test suites finished, three fresh
Release processes took 1.870, 1.916 and 2.030 seconds (median 1.916 s).
Each reported `reused=70 indexed=0 written=0`.

The viewer discovers the run's current summaries on every open. It matches v2
entries by result filename, score measure, byte length and the payload checksum
in the summary header. The original cache at
`%LOCALAPPDATA%\Sortopia\GridHistory\v1` remains available to migrate earlier
runs and as a fallback for read-only projects. Missing or damaged entries
rebuild automatically. The viewer still reads actual pool
rows for the displayed batch, neighboring batches and overlap checks.

## Playback method

The driver opens the saved history using the WPF file inspector. It renders the grid
page offscreen at 1440 × 900 on a WPF dispatcher, then starts the real playback
timer at 4×. Each transition includes a synchronous render to a reused bitmap.
It checks that no frames are skipped and that the histogram follows the lattice.
Neither a pool nor a bin is selected. File monitoring stays off so concurrent
publications cannot change the sequence. Throughput includes the playback interval,
UI work, and rendering. Pass an isolated folder to avoid writing project indexes.

The managed memory readings use full collections with the viewer still reachable.
Peak working set is the Windows process high-water mark, including native WPF
memory, temporary decoding allocations and any background reads. The driver samples
again after playback and after calling the same monitoring stop used by the page
on unload. The original viewer may still be decoding a model at that point, so the
after-playback readings can include work in progress.

## Workload

The 128 × 128 `pramsA` history contained 70 summary files and 346 saved generations
from 0 to 34,500. The comparison uses the same files and driver in both versions.
The first 100 transitions cover generations 100 through 10,000. The sum of successful
members and the sum of histogram counts both came to 1,552,036.

## Playback results before disk persistence

Medians of three fresh Release processes per version on the same machine,
with the original viewer from `cd8796c`. Each timed trial used the same history.

| Measurement | Original | Paged | Reduction |
|---|---:|---:|---:|
| Live managed memory after indexing | 1,848.26 MiB | 89.57 MiB | 95.2% |
| Peak process working set through playback | 6,221.38 MiB | 538.64 MiB | 91.3% |
| Indexing and initial render | 37.00 s | 32.91 s | 11.1% |
| Wall time for 100 transitions | 26.42 s | 23.56 s | 10.8% |
| Playback CPU time | 31.72 s | 13.91 s | 56.1% |
| 95th percentile transition time | 332.2 ms | 258.0 ms | 22.3% |

Playback ranged from 26.01 to 27.08 seconds originally and from 23.45 to
23.63 seconds with paging. With paging the median live heap measured
110.86 MiB after playback and 34.72 MiB after leaving the page. These
measurements apply to browsing the summary plots. Selecting a pool or bin
can cause an additional model read at a generation with a snapshot.

After the playback restart and pending-seek checks were added, a separate
verification run with `345` transitions reached generation 34,500 without a
skipped or out-of-sync frame. Both totals were 5,343,087. Peak working set
was 548.73 MiB and the live heap after leaving was 34.71 MiB. This check
overlapped the UI tests and is excluded from the timing comparison.

The viewer indexes the full history on first open to keep exact scales, bounds
and per-pool histogram limits. It retains up to three decoded batches within
an estimated 128 MiB row budget. A single larger batch can run alone. The budget
excludes the index, in-flight reads, WPF objects and a requested network snapshot.
The lightweight index stays available when navigating away so an unchanged file
can reopen at its previous generation after a file-stamp check.
