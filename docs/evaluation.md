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
nonempty `Lengths: int<latticeDistance> array` of positive axis lengths and a `Positions` map from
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
open FSharp.UMX
open Sortopia.Permutations
open Sortopia.Evaluation.Sgd

let positions =
    snapshot.Pools
    |> Array.mapi (fun index pool -> pool.Id, latticePoint.create [|UMX.tag index; -1<latticeDistance>|])
    |> Map.ofArray
let lengths = [|UMX.tag snapshot.Pools.Length; 6<latticeDistance>|]
let positioned = SorterPoolSet.withLattice lengths positions snapshot
let point = SorterPoolSet.tryGetPosition snapshot.Pools[0].Id positioned
let poolAtPoint = SorterPoolSet.tryGetPoolAt (latticePoint.create [|0<latticeDistance>; -1<latticeDistance>|]) positioned
let neighbors = SorterPoolSet.getNeighbors snapshot.Pools[0].Id positioned
// On a 4 x 6 torus, (-1, 6) wraps to (3, 0).
let wrapped = SorterPoolLattice.wrapPoint [|4<latticeDistance>; 6<latticeDistance>|] (latticePoint.create [|-1<latticeDistance>; 6<latticeDistance>|])
let unpositioned = SorterPoolSet.withoutLattice positioned
```

The F# pool APIs carry UMX tags through evolution, genealogy and reporting:

| Values | Measure |
| --- | --- |
| Generation, birthday, lifespan, genealogy base generation, migration interval | `generation` |
| Mutation cursor and birth mutation index | `mutationIndex` |
| Mutation mod | `mutationMod` |
| Pool `RawCeLength` (the legacy inclusive last-CE cutoff) | `ceIndex` |
| Lattice coordinates and axis lengths | `latticeDistance` |
| Lattice dimension | `latticeDimension` |
| Genealogy replay version and anchor fingerprint | `genealogyVersion`, `sorterPoolFingerprint` |
| Pool counts and summary pool indices | `sorterPoolCount`, `sorterPoolIndex` |

Summary CE lengths, stage lengths, scores and population counts retain their
existing domain measures, including fractional means and standard deviations.
Summary test identities use `Guid<sortableTestsId>`. F# callers supply measured
literals or tag values at input boundaries; DTOs and parameter files keep their
primitive representation. These compile-time tags preserve saved formats,
deterministic identities and C# signatures. Lattice `Count` remains `bigint` so
large tori do not overflow; this type is not supported by FSharp.UMX.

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

Use `sorter-pool-set.toroidal` to create a generation-zero pool set from a saved
`SorterModelSet` and matching `SortableTests`. Use `sorter-eval.source` to copy
those inputs. The function saves one ordinary `SorterPoolSet` and requires no
SGD snapshot or reporting settings.

Its parameters are:

- `SorterPoolLatticeWidth` and `SorterPoolLatticeHeight`: positive axis lengths, default 2.
- `SorterCountPerPool`: positive capacity per site, default 8.
- `InitialSorterCount`: positive upper limit on the number of selected models, default 32.
- `InitialSorterSelection`: `InOrder`, seeded `Random`, or `Best`; default `Random(rng=SplitMix64, seed=0)`.

Selection stops at the smaller of `InitialSorterCount` and the total lattice
capacity (`width * height * SorterCountPerPool`). Fewer available or eligible
models leave unused slots. Each model is assigned once, without cycling or
padding. There is a pool at every site, including sites with no members.

Pool index `p` has coordinates `[|p % width; p / width|]`, so x advances first.
Selected model `i` goes to pool `i % (width * height)`. For four pools, capacity
four per pool, and `InitialSorterCount = 6`, the populations are `[2; 2; 1; 1]`.
`InOrder` takes ascending model IDs. `Random` samples without replacement using
the saved RNG and seed. `Best` ranks eligible models by score, breaking ties by
model ID; its saved filters and duplicate policy apply before taking the limit.
Best evaluates all candidates and reuses the chosen evaluations.

Members receive compact V1 evaluations against the selected tests using the
source CE limit. Generation, birthdays, mutation cursors, and mutation mods
start at zero, with no parent links or genealogy. The source set is unchanged.
Call `ToroidalPoolSet.createToroidal parallelOptions width height membersPerPool initialCount selection models tests`
for direct library use.

The old `sorter-pool-set.toroidal-2d` and
`sorter-pool-set.toroidal-2d.selected` names remain available with their original
contracts for compatibility. The first assigns every source model in ID order
and requires at least one model per site; the second requires exactly a full
lattice of eligible models. Equivalent unified configurations preserve their
pool and member IDs, ordering, and evaluations. `InOrder` preserves the first
initializer; the same Random or Best policy and full capacity preserve the second.

## Unified toroidal evolution

For new evolution projects choose `sorter-pool.source` for setup and
`sorter-sgd.toroidal` for results. Select an initial lattice and its matching
`SortableTests`, or choose an evolution snapshot. The Workspace shows the
source encoding, activation, channel count and pool count. Empty pools are
allowed. The population must contain at least one member and all members
must agree on encoding, activation and channel count.

Set `SorterEval_L` and `SorterEval_R` independently for the two halves of
the grid. Columns with zero-based X below `floor(width / 2)` use the left
measure. The other columns use the right measure, including the center
column on odd-width grids. Both default to the same stage-biased measure
that filters unsorted candidates.

Each pool uses its own measure to rank parents and survivors and to report
scores. Standard migration selects exports using the sending pool's measure.
Migrants and incoming Scan or Diffuse children compete using the receiving
pool's measure. The CE cutoff and global hash checks still span the entire
lattice. Regional mutation analysis uses the original parent's side for
both the parent and its mutants.

Each of the six encodings works with all four activation policies and both
index and [ranked ordering](models.md#ranked-ordering). Ranked sources add
`RankerMutationRate` to the evolution defaults and available sweep keys.
Each selected rank flips one randomly chosen bit before path filtering.
Set
`ModificationRate` for the encoding, then use the additional settings below.
Weights are relative within each group. Every group needs a positive sum.

| Encoding | Additional settings |
| --- | --- |
| MSCE | `MutationRate`, `InsertionRate`, `DeletionRate` and `ExcludeSelfCe` |
| MSSI | `OrthoRate` and `ParaRate` |
| MSRS | `OrthoRate`, `ParaRate` and `SelfSymRate` |
| MSUF4 and MSUF6 | `SeedModificationRate` and the three action weights used by MSRS |
| [MSUF_K](models.md#msuf_k) | The same unfolding settings, plus a separate group of `SeedOrthoRate`, `SeedParaRate` and `SeedSelfSymRate` |

| Activation | Mutation setting |
| --- | --- |
| AllActive | No additional setting |
| IndependentBoolean | `ActivatorMutationRate` controls flips |
| BoundedInteger | `ActivatorMutationRate` controls one-step changes |
| PathThreshold | `MinPathCount` recomputes the active stages of each new mutant |

Use results defaults for fixed settings, or select query keys and supply run
spans. The starting population retains its activations. Each setup selection
is checked against the actual members before execution. A small optional
`.msgpack.kind` file beside a saved pool set speeds up editor previews.
Without it, the editor reads through the first populated pool.

Existing encoding-specific and mode-specific function names stay registered.
Continue a saved run under its original name to retain its result and
checkpoint identities. A new branch has a separate identity and starts at
generation zero.

Choose the interaction policy through the typed parameter
`ToroidalMode = Standard of toroidalMigrationSettings | Scan of toroidalScanSettings | Diffuse of gridDiffusionSeed`.
The default is `Standard(migrationInterval=10, migrationCount=1)`.
All modes consume the entire mapped source pool population.

| Mode | Interaction | Case fields and defaults | Lattice requirement |
| --- | --- | --- | --- |
| Standard | Local breeding, then periodic copies of the best members to occupied neighbors | `migrationInterval` (10), `migrationCount` (1). Set either to zero to disable migration. | Any supported dimension; sparse sites allowed |
| Scan | Mutants compete at the next site along the active axis, cycling through axes | `dwellTime` (10) | Fully occupied, any supported dimension |
| Diffuse | Mutants compete at the neighbor in one shared seeded random direction | `gridDiffusionSeed` (0) | Fully occupied, two dimensions |

Common mutation, selection, capacity, hash scope, genealogy, snapshot, and summary
controls retain their existing behavior. `RngType` remains a mutation setting in
every mode and also configures diffusion. The workspace editor automatically
opens the applicable fields inside the single `ToroidalMode` row. Each case's
draft values survive mode switches and saving/reopening, including unfinished
inactive drafts. Only the selected case must be valid.

The four case fields are no longer standalone parameter keys. Canonical saved
execution values look like `Standard(migrationInterval=10, migrationCount=1)`,
`Scan(dwellTime=10)`, or `Diffuse(gridDiffusionSeed=0)`. Editable workspace values
can store a JSON object with `Mode`, its active `Settings`, and inactive `Drafts`
inside that same binding. Parsing produces one `toroidalMode` value; inactive
drafts never enter execution parameters or output identities.

Each `ToroidalMode` span entry has its own case selector and nested fields. For
example, `[Scan(dwellTime=5), Scan(dwellTime=20), Diffuse(gridDiffusionSeed=7)]`
combined with `MutationMod = [0, 1]` creates six parameter sets. Cartesian products,
entry order, and multiplicity still apply across complete parameter values.

When `migrationInterval` is zero, the editor disables `migrationCount` and keeps
its saved value for the next positive interval. Previews, new parameter files,
and queries use `Standard(migrationInterval=0, migrationCount=0)`. A sweep can
include just one such entry because all counts describe the same experiment.
A positive interval keeps its own identity even if the count is zero.

Permanent snapshots, temporary checkpoints, and summaries include `ToroidalMode`
in their identity even when it is not a project query/display key. A saved run
continues with its frozen mode. Extending the generation target preserves its
direction phase and genealogy. Changing mode or an active case setting creates
separate output and temporary checkpoint identities. Files previously generated
with a zero interval and a nonzero count keep their original keys for reading,
resuming and extending the run.

The six `sorter-sgd.toroidal-standard.*`, `sorter-sgd.toroidal-scan.*`, and
`sorter-sgd.toroidal-diffuse.*` names remain available at versions **4**, **3**, and
**3**, respectively. They use the same compound parameter and require their named
case. This is a breaking parameter-schema change: configurations with a bare mode
selector and separate case keys must be recreated or explicitly converted; old
checkpoint identities are not reused by the new versions. Existing workspace and
result files are not automatically rewritten or deleted. The grid viewer labels
both naming forms using the compound mode's active settings.

## Toroidal migration evolution

Choose `sorter-sgd.toroidal` with `ToroidalMode` set to **Standard**. Use
`sorter-pool.source` for setup and select a mapped `SorterPoolSet` and its exact
`SortableTests`. The pool source can be the single result of
`sorter-pool-set.toroidal` or a saved evolution checkpoint. Only the latter
needs `SourceGeneration` to select a saved generation.

These functions evolve the entire source pool set. Set `SorterPoolCount` to the
source's pool count and `SorterCountPerPool` large enough for every starting pool.
The usual mutation, parent-selection, scoring, snapshot, and reporting controls
apply. Initial model/pool selection parameters are omitted because all mapped
source pools participate. Source pool identities and positions remain fixed;
the new run starts at generation zero.

In `Standard` mode, the migration interval defaults to 10 completed generations and
the migration count defaults to 1 member per occupied neighboring pool.
Setting either value to zero disables migration while local evolution continues.
When both are positive, migration follows local evolution at each multiple of
the interval. Each pool exports up to `migrationCount` of its best members,
ranked by the sending pool's measure with member ID breaking ties.
Neighbors are one step along a single axis with wraparound.
Empty sites, diagonals, self-neighbors, and duplicate directions are excluded.
This works for any supported lattice dimension, including unequal axis lengths.

All exports are selected before any destination changes. A member can travel
only one edge in an exchange. Copies retain their model, identity, birth,
mutation cursor, and history. Each destination merges copies with its local
survivors, removes repeated member identities, refreshes incoming evaluations
at the current CE limit, and applies the usual survivor selection and capacity.
Exported members remain candidates in their source pool, but survival is not
guaranteed at either endpoint. Migration leaves the shared cutoff unchanged.

When there are at least as many pools as configured workers, both the local
evolution phase and the migration destination phase run across pools under one
CPU-budget lease per phase. Inner mutation/evaluation uses one worker, and every
destination joins before global filtering or observation. With fewer pools than
workers, standard retains parallel evaluation within each pool. This preserves
available evaluation concurrency for a few large pools. Independent non-toroidal
SGD retains its existing scheduling.

Migration happens before observing the completed generation. Both permanent
and temporary snapshots therefore contain the completed exchange, and resuming
does not repeat it. `TrackGenealogy` supports cross-pool ancestry using a shared
population anchor; copied members remain one logical lineage. Migration events
do not add mutation births. See [survivor genealogy](survivor-genealogy.md).

The library entry points are `StandardSgd.runObservedMigratingPoolsWithSnapshots`
and `StandardSgd.resumeObservedMigratingWithSnapshots`, taking
`toroidalMigrationSettings` (`Interval` and `Count`) before the usual arguments.

Both toroidal-standard evolution functions use **version 4**, with the compound
`ToroidalMode.Standard` parameter. Delivered-copy
event logging has been removed. Genealogy still tracks surviving members across
pools. With `DistinctSorterHashes=Global`, survivor uniqueness now spans the grid,
as described below.

Snapshot **version 8** stores generation, test identity, pools, member lifespans
and optional toroidal lattice. Versions 2, 3, 5, 6, 7 and unmapped version-4 snapshots remain
readable; the obsolete extra field in version 6 is discarded when reading and
omitted when re-encoding. Existing files are not rewritten during inspection.

Pool summary sets now include optional lattice lengths and pool positions.
Their saved per-pool statistics drive the **Pool lattice heat map** in the
summary viewer: minimum or average CE length, stage length, or score. Related
summary batches are combined by exact query and input identities, apart from
sampled-generation keys. Select a saved generation or use previous/next,
play/pause, and speed controls to traverse the saved sequence. The Grid viewer
sets the heat-map colors from the latest saved generation with values for
the chosen statistic. The histogram uses all pools in the first and last
saved snapshots for its axes and colors. Both scales stay fixed during playback.

In general file inspection, **Color mapping**
defaults to **12-step cycle**, a spectral palette from red through violet, with
magenta closing the cycle back to red. Whole-number statistics repeat every twelve units
(for example, 42 and 54 share a color), including negative scores. The integer
legend follows the displayed generation while each value keeps its color across
generations. For more than twelve distinct values, the legend groups them by color.
Hover over a swatch for the full list. Fractional labels use two decimal places.
For fractional values, the cycle spans the loaded minimum to the lower median
of all nonempty pool samples. If both endpoints match, the next distinct value
ends the cycle. The twelve labels mark the starts of equal-width bands. Hover
for the full interval. **All generations (fixed)** and **Selected generation**
divide their respective ranges into twelve bands. The latter updates on every
playback frame. Constant ranges show one labeled swatch. Switching mappings preserves
the selected generation and playback state.

Older summaries remain readable. When their exact source pool set is available,
the viewer reads its lattice layout once per history load; heat-map values come
entirely from summary rows. No population reevaluation or loading of every
generation's snapshot is required. Summaries without a 2D layout retain the
existing histogram viewer.

## Toroidal scan evolution

Use `sorter-sgd.toroidal` in **Scan** mode with `sorter-pool.source` setup and the
source population's exact `SortableTests`. The source must map one pool to every
point of a toroidal lattice. Any positive dimension and unequal axis lengths are
supported. `SorterPoolCount` must match the source; `SorterCountPerPool` remains
the capacity and must accommodate every starting member.

`DwellTime` is a positive generation count, defaulting to 10. For a step starting
after `g` completed generations, the active axis is
`floor(g / DwellTime) mod dimension`. Thus a 3D run with dwell time 2 uses axes
`0, 0, 1, 1, 2, 2, 0, 0, ...`. The cycle repeats every `dimension * DwellTime`
generations. The implementation avoids multiplying these values when computing
the phase, so large dwell times do not overflow.

Each generation reads the entire starting population without modifying it.
Every member breeds `SorterChildCount` children, which compete at the pool one
step in the positive direction along the active axis, wrapping at the boundary.
For example, on a 4 by 3 grid, axis zero sends `(3, 2)` to `(0, 2)`; axis one
sends `(3, 2)` to `(3, 0)`. A singleton axis sends children back to the same pool.
There is no separate local evolution or periodic migration phase.

At each destination, incoming children are evaluated using the shared CE
limit. `ParentSorterFraction` admits the destination's existing members as parent
candidates, and the usual score, duplicate policy, and
capacity choose survivors. Existing members advance their mutation cursors for
the children they produced, regardless of where those children competed. All
destinations update synchronously; a new child cannot breed again in the same
generation. Pool identities and coordinates remain fixed.

A branch starts at generation zero. Temporary/permanent checkpoints and run
extensions continue the scan phase using the saved generation. Normal reporting,
summary heat maps, and optional cross-pool genealogy are supported. The scan
family requires the `Scan` case of `ToroidalMode`, with no initial pool-selection
parameter. Its result contract is version 3; snapshot formats are shared
with the existing evolution families.

The implementation precomputes incoming indices for both directions on every
axis once per run. A 64×64 grid uses 64 KiB of index data for four directions;
changing direction selects an existing array. Public neighbor helpers return
independent arrays, while the engine reads its private cached arrays. For scans
with multiple pools, destinations run in parallel under one CPU-budget lease per
generation. Each worker processes one destination's candidates in sequential
mutation/evaluation batches of 128, with no nested worker leases. Every worker
reads the previous generation and owns a separate output slot. All workers join
before global duplicate removal, reporting, or genealogy rebasing. A one-pool
scan retains parallel evaluation within its pool.

Memory holds the old and new populations plus one pool's candidates per active
worker, rather than all of the grid's mutants. Populations and saved genealogy
still reside in memory. Worker count changes scheduling only: results, tie-breaks,
scan phase, and checkpoint continuation are unchanged by worker count. Version 2
adds the typed hash scope.

For 16-channel MSUF4 models, construction, checkpoint loading, and mutation share
equal immutable stages through a bounded table of 2,187 possible conventional
stage values. Comparator expansions are computed lazily once per shared value
and stay private to materialization.

For conventional 32-channel MSUF4 models, each suffix stage occupies three
bytes in memory and in new model and checkpoint payloads. The little-endian
integer holds 15 base-three digits, starting with the seed in the least
significant position, then the 2, 4, and 8 unfolding choices in draw order.
Ortho, Para, and SelfRefl have values 0, 1, and 2. Generation and mutation
operate on these codes and retain all stages, even beyond the current CE cutoff.
Materialization uses a shared cache of up to 262,144 expansions. A miss uses
the precomputed final-step choices for one of 2,187 intermediate stages.
Cache entries are private to the process and never enter checkpoints.

Both optimizations apply to all SGD families, including toroidal Standard,
Scan, and Diffuse. Other widths and nonstandard unfolding shapes use ordinary
expansion. Random draws, IDs, comparator order, prefixes, selection, and
genealogy are unchanged. Existing expanded checkpoints load directly. Reading
new packed 32-channel payloads requires a build that supports the new format.

Library entry points are `StandardSgd.runObservedScanningPoolsWithSnapshots` and
`StandardSgd.resumeObservedScanningWithSnapshots`, accepting
`toroidalScanSettings` with `DwellTime: int<generation>` before the usual arguments.

## Toroidal diffusion evolution

Use `sorter-sgd.toroidal` in **Diffuse** mode with `sorter-pool.source` setup and the
source population's exact `SortableTests`. The source must be a fully occupied
**2D** toroidal lattice; the two axis lengths may differ. Empty pools are allowed,
but every grid point must have a pool. Pool count and capacity requirements match
toroidal scan.

Each generation chooses one direction uniformly from right (`+x`), left (`-x`),
down (`+y`), or up (`-y`). All pools use that same direction for the generation.
Their starting members produce mutants that compete with the receiving
neighbor's resident candidates, wrapping at each boundary. A singleton axis
sends children to the same pool. Evaluation, cutoff adjustment, parent admission,
survivor selection, and whole-grid hash uniqueness follow the scan rules above.
The `Diffuse` case contains only its grid diffusion seed.

The existing `RngType` chooses the RNG implementation for both mutation and grid
directions. The `Diffuse` case's integer `gridDiffusionSeed` controls only grid
directions, defaults to **0**, and accepts values from 0 through `Int32.MaxValue`.
Each direction uses an independent RNG initialized from a stable hash of this
seed and the number of completed generations. Direction selection is independent
of pool iteration order, worker count, and mutation RNG consumption. A resumed or
extended run gets the same direction at every generation without saving RNG
state or replaying earlier generations. `RngType` and the complete `ToroidalMode` participate in saved
output identities.

Diffusion uses the same synchronous pool-level parallelism and CPU budget as
scan. Incoming indices for all four directions are precomputed once per run.
Each worker retains one pool's candidates; no
grid-wide mutant buffer is needed. Snapshots, summaries, the Grid viewer, and
optional cross-pool genealogy are supported. Result contracts use version 3 with the compound mode parameter.

Library entry points are `StandardSgd.runObservedDiffusingPoolsWithSnapshots` and
`StandardSgd.resumeObservedDiffusingWithSnapshots`. They accept
`toroidalDiffuseSettings` containing `RngType: rngType` and
`GridDiffusionSeed: int<gridDiffusionSeed>` before the usual arguments.

## Population CE cutoff

Every SGD mode uses one CE cutoff for the entire `SorterPoolSet`. Before
breeding on transitions starting at generation zero and every
`AdjustCeLengthFrequency` generations thereafter, SGD counts the last-used
CE indices of successful residents evaluated on the full tests. Each member
contributes once, including members about to breed for the last time.
The histogram excludes unsuccessful members, named test subsets and children
that have yet to be born.

For `N` successes, the cutoff is the smallest index whose cumulative count
reaches `ceil(N * SortedFractionForSizeCutoff)`. Ties share a bin. Negative
indices for sorters with no used CEs count at zero. With no successes,
the previous limits remain in effect. A reusable histogram counts common
indices directly and stores only occupied bins for indices of 65,536 or more.
Pool workers can then process each destination independently.

The resulting snapshot records the same inclusive `RawCeLength` in every
pool, including empty sites. Evaluation allows 10% extra suffix CEs, rounded
down, with at least enough positions to include the boundary. On adjustment
steps, children above the raw cutoff are excluded. A successful resident
above the cutoff keeps its original evaluation and competes on score.
Parent admission, lifespan, hash uniqueness and capacity still apply.

Generation zero keeps the original seed evaluations. Resuming an older
snapshot retains its saved limits until the next adjustment with successful
members. Existing files and generation numbers stay unchanged. Evolving
further can produce different survivors from the former per-pool algorithm.

## Member lifespan

`standardSgdSettings.Lifespan` sets the `int<generation>` limit for every seed
and newborn in a run. Zero means unlimited and negative values are invalid.
A seed starts at generation zero. A child created during transition g first
appears in generation g + 1, consistent with **Born** in the snapshot viewer.

Members can breed on their last turn. Before ranking the next generation's
parent candidates, the pool drops residents whose age would reach the limit.
This frees their slots before survivor selection and duplicate filtering. A
lifespan of 1 allows only children to carry the population forward. Migration
preserves each copy's birth and lifespan. A branch starts its members at age
zero with the new run's limit. Resuming a checkpoint preserves ages and
requires the same limit. Earlier snapshots have unlimited lifespans.

## Distinct sorter hash scopes

Every `sorter-sgd.*` function uses the typed `distinctSorterHashes` choice:

- `Local` retains one representative per evaluated `SequenceHash` within each pool. Equal hashes may survive in different pools.
- `Global` retains one representative across the entire `SorterPoolSet`, with or without a lattice.
- `None` (the default) allows duplicate hashes within and across pools.

The separate Boolean inside `InitialSorterSelection.Best` still controls source
model selection. Local hash selection begins with the first survivor selection, preserving the legacy
initial-selection behavior. Global additionally filters the seeds after distribution
to pools. Neither scope invalidates prepared seed caches.

With `Global`, duplicates across pools are removed after ordinary local survivor selection.
The oldest birthday wins, followed by the lowest member ID and then the lowest
pool ID. This extends the local oldest-representative policy and makes the
outcome independent of array ordering and evaluation parallelism. A second pass
after migration also removes duplicate copies; the representative may remain at
only one destination, including the original pool. Hashes reflect each member's
saved evaluation, including that of a longer retained resident. Equality is hash equality, including
the existing possibility of a fingerprint collision.

After either survivor selection or migration, a pool that loses a global
duplicate can reclaim a displaced resident. Each winning hash is reserved
first. Only the vacated slots are available, and only for residents with
unclaimed hashes. The original parent fraction, lifespan check, CE adjustment,
and destination evaluations still apply. If the last successful candidate was
removed, the usual recovery rule can retain an unsuccessful resident.
Competing fallback claims use the same age and ID ordering. Any further
vacancies can use the next available residents. A restored member keeps its
birthday, genealogy, and already advanced mutation cursor.

Selection caches scores and uses one candidate ranking buffer, retaining the
same birthday, member-ID, score, recovery and mutation-cursor rules. Small pools
find local hash representatives without a hash-table allocation. Global filtering
reuses a run-owned dictionary, clears member references after every pass, and
preserves member arrays in pools where no member is removed. Scratch state never
participates in checkpoint serialization or output identity.

Global also removes duplicate seeds before saving generation zero and anchoring
genealogy. Local leaves generation-zero seeds to initial selection. Existing checkpoints are read unchanged so their
ancestry anchors still match saved snapshots; the next completed generation
uses the selected scope. Historical files are not rewritten. The standalone
round-robin lattice initializer has no `DistinctSorterHashes` parameter and
continues assigning every source model once.

Deduplication may reduce pool sizes to zero. Empty pools keep their IDs, lattice
positions, and participate in shared CE adjustments. They generate no children, but scan/diffusion neighbors or
migration can provide members later. Independent empty pools remain empty.
The fallback keeps resident references only for the current selection pass.
It does not retain discarded mutants or add data to checkpoints.

Snapshots, continuation, and cross-pool ancestry support empty lattice pools.
Summary rows record `MemberCount=0`, empty success/failure histograms, and finite
zero placeholders for undefined numeric statistics in the existing wire format.
CSV/report output leaves those statistics blank. Heat maps show these pools in
gray with an **Empty pool** label, and exclude them from both fixed and
per-generation color scales. A frame containing only empty pools has no metric
values. Non-lattice populations still require nonempty pools.

## Verification

The consolidated Evaluation.Tests project retains all six substantive legacy tests. Added regression tests cover an independent scalar oracle across SIMD boundaries and partial blocks, dirty padding lanes, usage snapshots, original network indices, merging, exact large DTO values, invalid inputs, all result versions, sets and culture-independent scoring round trips. Run the full solution tests as described in the README.
