# Evaluation contracts and migration notes

`Sortopia.Evaluation` replaces the compiled library code in `GeneSort.SortingOps`. It references Sorting, Models.Sorting and Reporting, with no catalog dependency. `Sortopia.Evaluation.Serialization` replaces `GeneSort.SortingOps.Mp`. Both are .NET 10 libraries. The demo console entry points, commented experiments, unused unsafe/CE-fetch scalar variants and placeholder serialization test remain in GeneSort.

## Evaluate networks

```fsharp
open FSharp.UMX
open Sortopia.Evaluation

let block = CeBlock.fromSorter network
let result = CeBlockOps.evalWithSorterTest inputs block (UMX.tag false)
let swapsPerCe = result.UseCountArray
let failingInputs = result.UnsortedCount
```

`evalWithSorterTests` evaluates an array of networks against the same inputs. The six supported input representations are integer arrays, Boolean arrays, packed integers, byte SIMD with 32 or 64 lanes, and bit SIMD with 512 binary lanes. SIMD paths retain parallel block evaluation. Empty network batches return an empty array.

The declared input width applies even to empty datasets. Each network must match it. A one-channel sorter is valid and has zero failures.

Every CE usage count is the number of actual input swaps, including duplicate inputs. SIMD counts are per valid lane, not per activated vector block. Inactive lanes do not contribute even if their backing vector contains nonzero data. Integer count storage remains Int32; this migration does not introduce streaming or Int64-scale datasets.

The collection flag preserves the legacy distinction:

| Mode | `UnsortedCount` | Residual inputs |
| --- | --- | --- |
| `false` | Number of failing inputs, including duplicates | Not collected |
| `true` | Number of distinct failing outputs | Deduplicated failures |

Collection preserves scalar/packed representation; SIMD collectors return scalar residual inputs. An empty SIMD residual set is represented by `None`; scalar and packed collectors can return `Some` containing an empty dataset. V3 creation falls back to V2 when no residual dataset exists. Do not infer whether testing occurred from the presence of residual inputs, or compare the two counting modes as if they were the same statistic.

Raw-network APIs accept the supplied networks and tests, with no separate prefix. Materialize a model with `SorterModel.makeSorter` when evaluating its complete network against unfiltered inputs. Every supplied CE is executed and measured; raw-network result metrics include only CEs that made swaps, using their original network indices. A result with no used CEs has last-used index `-1` in all versions.

Saved-test evaluation and SGD use `SorterSetEval.makeSorterModelEvalsWithOptions`. This evaluates only each model's suffix, assuming its fixed prefix was already applied during input preparation. Tests do not track or validate filtering metadata. Applying a multi-stage prefix again can change outcomes, so it is never executed by this path. The returned CE usage array starts with all prefix positions marked `-1`, followed by used suffix CEs with actual swap counts and indices offset by the prefix length. Prefix markers count toward lengths, stage metrics and hashes, survive serialization, and remain `-1` when partition evaluations are merged. V1 keeps the full retained-network metrics without individual usage records. Suffix CE limits never truncate the fixed prefix. The diagram colors fixed prefix CEs pink and distinguishes skipped prefix markers from measured usage in its tooltip.

`NetworkCheck` is the shared UI evaluator. Construct it with width, sample coverage, scalar/SIMD selection, and a cancellation token, then call `Evaluate` for each complete sorter. The same constructor-and-evaluate flow serves single checks and runs that reuse inputs across many sorters. `Evaluate` returns all failure and per-CE swap counts; `includeCounterexample` controls whether the first failing original input in dataset order is also returned. Scalar evaluation retains incremental progress reporting; SIMD reports completion. Preparation and evaluation support cancellation. Callers select sample coverage explicitly; the UI defaults to all combinations through 20 channels and 4,096 samples above that.

`NetworkDefinition` stores one sorter, created from its staged comparator order when the definition is constructed. `ToSorter()` reuses that value and ID. The original stage sequence remains available for rendering and transformations, preserving native boundaries and empty stages:

```csharp
var check = new NetworkCheck(network.Width, samples, useSimd, token);
var result = check.Evaluate(network.ToSorter(), token, includeCounterexample: false);
```

Sampling and Evolution reuse ordinary binary inputs once per run and request `includeCounterexample: false`. The SIMD path uses `CeBlockOpsBitv512.evalCounts` for counts only, or `evalWithCounterexample` when an example is requested. Every CE is measured, including the model's prefix. Exhaustive runs count every original input; sampled runs count every requested draw, including duplicates.

`CeBlockOpsBitv512.evalWithCounterexampleIndex` remains available when a counterexample is needed. It returns the first failing input's zero-based position in dataset order, including when preceding SIMD blocks are shorter than 512 lanes. Callers that retain original inputs can use this to recover an original counterexample after presorting. `evalWithCounterexample` returns the failing value from the supplied dataset.

## Ownership and validation

Blocks snapshot CE arrays. Evaluation results snapshot mutable usage counters and return copies of exposed arrays. V2/V3 results also snapshot their CE usage arrays. Mutable `ceUseCounts` supports atomic accumulation; finish writers before reading snapshots, equality or hashes, and do not use a changing counter container as a dictionary key.

Serial and atomic increments throw `OverflowException` if the new CE count exceeds `Int32.MaxValue`. The failed increment leaves the stored count intact.

Constructors reject invalid endpoints, invalid negative counts, mismatched dimensions, malformed CE usage shapes and unordered or duplicate original CE indices. Raw block counts must be nonnegative. Sorter evaluation usage also permits `-1` for a consecutive fixed prefix starting at index zero; other negative counts are rejected. Block splitting requires a positive chunk length; suffix offsets must lie within the network. Set evaluations reject duplicate sorter IDs instead of silently discarding entries. Weighted scoring requires finite weights and retains invariant-culture compact strings.

V1 contains summary metrics. V2 includes used CEs with their original indices and counts. V3 adds residual inputs. Merging requires the same sorter ID and channel count and rejects V1 because its missing CE detail prevents recomputing metrics. Counts are summed across partitions with overflow checks. Conflicting CEs at an original index are rejected. V3 residual sets are concatenated by the existing dataset merge; merged counts are sums of partition counts, not a fresh global deduplication. Callers must merge evaluations using the same collection mode and nonoverlapping partitions.

`SorterEval.getIsShortEnough n` accepts a successful sorter if its last used CE lies within the first `n` positions of the original network. A successful sorter with zero used CEs fits a cutoff of zero.

## Stable sequence fingerprint

Persisted `SequenceHash` no longer calls `GetHashCode()`. Version 1 writes little-endian Int32 values for the format version (`1`), channel count, stage count, then each stage's CE count followed by its ordered `Ce.toIndex` values. The fingerprint is the first four SHA-256 bytes interpreted as a little-endian signed Int32. Stage construction uses StageBuilderSequence as before. This is a reproducible fingerprint, not a collision-free identity, and is intentionally different from legacy process-local hashes.

## Serialization

Use DTO `fromDomain`/`toDomain` and `MessagePackSetup.serialize`/`deserialize` with explicit shared options. Records have numeric keys in declaration order; F# union case order is part of the wire contract. No global serializer settings are changed.

`ceDataDto` stores key 0 `CeIndex: int`, key 1 `UseCount: int`, and key 2 `CeInt: int`, preserving large indices and exact counts. Negative indices and usage counts are rejected. `ceBlockEvalDto` contains only the evaluated block, usage counts, unsorted count, and optional residual tests, keyed 0 through 3. Domain validation runs when decoding blocks and results.

These are new evaluation wire contracts, not a reader for legacy SortingOps.Mp files. Existing persisted evaluation data needs explicit conversion at the future FileDb migration boundary. No old payload is silently reinterpreted.

## Optional pool lattice

`sorterPoolSet.Lattice` optionally places its member pools on a rectangular integer
torus. `None` retains an unpositioned population. A `sorterPoolLattice` stores a
nonempty `Lengths: int array` of positive axis lengths and a `Positions` map from
pool IDs to `Sortopia.Permutations.latticePoint`. The lengths may differ, and the
derived `Dimension: int<latticeDimension>` is their count. Every pool has exactly
one point, every point has that dimension, and positions may be sparse.
The derived `Count: bigint` is the product of all axis lengths, including unoccupied
sites. For example, lengths `[|4; 6|]` give `Count = 24I` even if only three pools
are placed. It uses arbitrary-precision integers so large lattices cannot overflow.

`SorterPoolSet.withLattice` wraps each input coordinate modulo its corresponding
axis length and rejects positions that coincide after wrapping. Stored coordinates
are canonical: `0 <= coordinate[i] < Lengths[i]`. An axis of length 1 is supported.
`SorterPoolLattice.wrapPoint` also wraps arbitrary points, for example after a move
across a boundary. It accepts negative coordinates and handles the full Int32 range.

For example, attach a two-dimensional placement to an existing snapshot:

```fsharp
open Sortopia.Permutations
open Sortopia.Evaluation.Sgd

let positions =
    snapshot.Pools
    |> Array.mapi (fun index pool -> pool.Id, latticePoint.create [|index; -1|])
    |> Map.ofArray
let lengths = [|snapshot.Pools.Length; 6|]
let positioned = SorterPoolSet.withLattice lengths positions snapshot
let point = SorterPoolSet.tryGetPosition snapshot.Pools[0].Id positioned
let poolAtPoint = SorterPoolSet.tryGetPoolAt (latticePoint.create [|0; -1|]) positioned
let neighbors = SorterPoolSet.getNeighbors snapshot.Pools[0].Id positioned
// On a 4 x 6 torus, (-1, 6) wraps to (3, 0).
let wrapped = SorterPoolLattice.wrapPoint [|4; 6|] (latticePoint.create [|-1; 6|])
let unpositioned = SorterPoolSet.withoutLattice positioned
```

`SorterPoolSet.tryGetPoolAt point snapshot` wraps the point's coordinates using
the axis lengths and returns `Some pool` for an occupied site, or `None` for an
unoccupied site or an unmapped set. Negative coordinates and coordinates beyond
either boundary are supported. On a mapped set, a point with the wrong dimension
raises `ArgumentException`.

`SorterPoolSet.getNeighbors poolId snapshot` returns the pools one lattice step
away along a single axis, with wraparound at both ends of every axis. It ignores
empty sites and diagonals, excludes the queried pool, and returns each neighbor
once in `snapshot.Pools` order. Axes of length 1 add no neighbors; on an axis of
length 2, the two directions reach the same neighbor. An unmapped set or an unknown
pool ID returns an empty array.

The mapping follows pool identity rather than array order. Observed evolution,
resuming snapshots, and starting a run from existing pools preserve positions.
`InitialPoolSelection.selectSet` selects a population with only the chosen pools'
positions; the existing `select` function still returns just a pool array. A direct
record update that changes the pool identities must update the mapping as well.
The mapping is metadata and does not change mutation or selection behavior.

Snapshot payload versions 5 and 6 store optional `Lattice` at MessagePack key 4.
The lattice DTO keeps dimension at key 0 and placements at key 1, and adds axis
lengths at key 2. Each placement stores pool ID at key 0 and integer coordinates
at key 1. Readers and writers validate positive lengths, matching dimensions,
canonical coordinates, complete coverage, and distinct positions. Streaming source
selection and copy also preserve and validate the lengths and mapping.

Version 2 and 3 snapshots remain readable with `Lattice = None`, as do version 4
snapshots without a mapping. A version 4 unbounded mapping has no torus lengths,
so loading it reports that explicit lengths are required. To migrate one, deserialize
its `sorterPoolSetDto`, retain its positions, convert the DTO with `Lattice = None`,
then attach the retained positions using `SorterPoolSet.withLattice lengths` and
save again. No axis lengths are inferred and existing files are not rewritten.

## Creating a toroidal pool population

The branch results function `sorter-pool-set.toroidal-2d` creates a generation-zero
pool set from a saved `SorterModelSet` and matching `SortableTests`. Use
`sorter-eval.source` as the setup function to select and copy those inputs from
their source projects. The results parameters are `SorterPoolLatticeWidth` and
`SorterPoolLatticeHeight`, both positive integers with suggested defaults of 2.
The function saves one ordinary `SorterPoolSet` result; it does not need SGD
snapshot or reporting settings.

There is one pool at every lattice site. Pool index `p` has coordinates
`[|p % width; p / width|]`, so x advances first. Models are read in the source's
`SorterModels` order (ascending model ID). Model `i` goes to pool
`i % (width * height)`, and each model is assigned exactly once. For six pools and
14 models, the pools receive model indices `[0; 6; 12]`, `[1; 7; 13]`, `[2; 8]`,
`[3; 9]`, `[4; 10]`, and `[5; 11]`. No shuffle, ranking, deduplication, or truncation
is applied. At least one source model per site is required because pools must be
nonempty.

Members receive compact V1 evaluations against the selected tests using the same
CE evaluation limit as initial SGD pools. Pools retain the source `RawCeLength`;
generation, birthdays, mutation cursors, and mutation mods start at zero, with no
parent links or genealogy. Pool and member IDs are deterministic for the source,
tests, and grid shape. The resulting pool set can be used as a source for the
existing pool-seeded evolution functions.

For direct library use, call
`ToroidalPoolSet.create parallelOptions width height models tests`.

For a fixed population drawn from a larger source, use
`sorter-pool-set.toroidal-2d.selected` with the same setup inputs. In addition to
the dimensions it requires `SorterCountPerPool` (positive, default 8) and
`InitialSorterSelection` (the existing Best or seeded Random policy). It selects
exactly `width * height * SorterCountPerPool` models and assigns them round-robin
in selection order; Best therefore distributes successive ranks across the grid.
Best evaluates all candidates with the supplied tests and reuses the selected
evaluations. Its score, success filter, and duplicate policy come from the saved
selection value. Too few eligible models is an error. Each selected model appears
once, every site has the requested size, and the source model set is unchanged.
Pool IDs also include the selection policy and population size. The library entry
point is `ToroidalPoolSet.createSelected parallelOptions width height membersPerPool selection models tests`.

## Toroidal migration evolution

Choose the branch results function `sorter-sgd.toroidal.msuf4.simple` or
`sorter-sgd.toroidal.msrs.simple`, matching the source models. Use
`sorter-pool.source` for setup and select a mapped `SorterPoolSet` and its exact
`SortableTests`. The pool source can be the single result of
`sorter-pool-set.toroidal-2d` or a saved evolution checkpoint. Only the latter
needs `GenerationCurrent` and `SnapshotInterval` to select a source generation.

These functions evolve the entire source pool set. Set `SorterPoolCount` to the
source's pool count and `SorterCountPerPool` large enough for every starting pool.
The usual mutation, parent-selection, scoring, snapshot, and reporting controls
apply. Initial model/pool selection parameters are omitted because all mapped
source pools participate. Source pool identities and positions remain fixed;
the new run starts at generation zero.

`MigrationInterval` defaults to 10 completed generations. `MigrationCount`
defaults to 1 member per occupied neighboring pool; zero disables exchange.
After local evolution, at generations divisible by the interval, each pool
exports up to that many best members, ranked by `SorterEvalMeasure` with member
ID breaking ties. Neighbors are one step along a single axis with wraparound.
Empty sites, diagonals, self-neighbors, and duplicate directions are excluded.
This works for any supported lattice dimension, including unequal axis lengths.

All exports are selected before any destination changes. A member can travel
only one edge in an exchange. Copies retain their model, identity, birth,
mutation cursor, and history. Each destination merges copies with its local
survivors, removes repeated member identities, refreshes evaluations for its
own comparator limit, and applies the usual survivor selection and capacity.
Exported members remain candidates in their source pool, but survival is not
guaranteed at either endpoint. Pool-local comparator limits remain in place.

Migration happens before observing the completed generation. Both permanent
and temporary snapshots therefore contain the completed exchange, and resuming
does not repeat it. `TrackGenealogy` supports cross-pool ancestry using a shared
population anchor; copied members remain one logical lineage. Migration events
do not add mutation births. See [survivor genealogy](survivor-genealogy.md).

The library entry points are `StandardSgd.runObservedMigratingPoolsWithSnapshots`
and `StandardSgd.resumeObservedMigratingWithSnapshots`, taking
`toroidalMigrationSettings` (`Interval` and `Count`) before the usual arguments.

Both toroidal evolution functions now use **version 2**, recording every delivered
export in `sorterPoolSet.MigrationLog`, independently of `TrackGenealogy`.
Each `sorterPoolMigrationEvent` records the completed `Generation`, `SourcePoolId`,
`DestinationPoolId`, `MemberId`, `AlreadyPresent` in the destination immediately
before exchange, and `Retained` after destination survivor selection. Transfers
are recorded before duplicate coalescing: two neighbors exporting the same member
produce two events, and both report the survival of that logical member. Discarded
copies and members later removed from all pools remain in the event history.
Recording does not change ranking, mutation, selection, or random-number use.

A log covers `(BaseGeneration, snapshot.Generation]`. A present empty log means
the interval was recorded and had no copies; `None` means no event history was
recorded. Runtime event lists are newest first and share immutable tails between
observations. Permanent snapshots retain the completed interval; subsequent
evolution starts a new log at that boundary. Temporary checkpoints preserve the
pending interval. Resume and extension therefore retain events without duplicates
or gaps, including with genealogy disabled. Forking a new run or selecting a
subset of source pools clears the old run's log.

Snapshot **version 6** adds optional `MigrationLog` at MessagePack key 5.
The log stores base generation at key 0 and chronological events at key 1;
event keys 0–5 store generation, source pool, destination pool, member, prior
presence, and retained outcome. Reads, writes, and streamed copies validate event
ranges, ordering, uniqueness, pool identities, and toroidal adjacency. Version-5
snapshots remain readable with `MigrationLog = None`. Earlier files are never
silently assigned inferred events. Library continuation from a legacy snapshot
starts coverage at that snapshot's generation.

`FileInspection.loadPoolMigrationEvents path snapshot fromGeneration token`
loads chronological actual events through the selected snapshot, following exact
saved query/dependency identities across interval anchors. Missing anchors or
unrecorded intervals produce an error rather than partial history. The lattice
viewer loads its current interval immediately and can load earlier intervals,
filter by migration generation, and inspect source/destination/outcome rows.
Play/pause and previous/next controls traverse recorded migration generations in
chronological order, skipping generations without copies. Playback updates the
arrows and event rows every 750 ms at the default 1× speed. The speed selector
offers 0.25× through 4× and changes the interval while playback is running.
Playback pauses at the end or for manual inspection.
Pool contents and network previews always describe the selected snapshot.
To record new history from an existing version-1 migration branch, select the
version-2 function and regenerate run parameter files (create a new project
version first if sealed). Existing version-1 results remain inspectable but have
no actual migration event log.

## Verification

The consolidated Evaluation.Tests project retains all six substantive legacy tests. Added regression tests cover an independent scalar oracle across SIMD boundaries and partial blocks, dirty padding lanes, usage snapshots, original network indices, merging, exact large DTO values, invalid inputs, all result versions, sets and culture-independent scoring round trips. Run the full solution tests as described in the README.
