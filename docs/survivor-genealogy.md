# Survivor genealogy

Standard SGD records the ancestry needed to reconstruct surviving models from the
previous permanent `SorterPoolSet` snapshot. Each pool has an optional `Genealogy`.
With tracking enabled, new runs populate it, including an empty birth history at generation zero.

`TrackGenealogy` is a Boolean Standard SGD result parameter, available in the
parameter-default and span editors for both MSUF4 and MSRS. Its default is `True`.
Set it to `False` before generating a run's parameter files to skip history nodes,
survivor-history indexing, and permanent-boundary rebasing. Members, mutations,
selection, evaluations, summaries, and resumable snapshots are otherwise identical.
Disabled snapshots use `Genealogy = None` in the current snapshot wire format;
the snapshot inspector still shows members and explains why ancestry is unavailable.
The in-memory member still contains its empty history field.

At the library level, set `standardSgdSettings.TrackGenealogy`. Continuing a tracked
snapshot with tracking off releases its histories from the new population without
changing the saved input. Enabling tracking while continuing an untracked snapshot
anchors new history at that checkpoint; earlier ancestry cannot be recovered.
Loading a checkpoint without advancing it does not add missing ancestry.

Tracking mode and permanent `SnapshotInterval` participate in saved-output and
temporary-checkpoint identities. Different intervals must not share an ancestry
payload at the same generation. `SnapshotCount` remains outside those identities,
so extending a run reuses its existing checkpoints. The temporary interval remains
a live recovery setting; changing it does not change evolution or permanent keys.

The [optimized on/off and interval benchmarks](../benchmarks/README.md#optimized-genealogy-with-temporary-checkpoints-every-100-generations)
include actual permanent and temporary checkpoint writes. With temporary recovery
every **100 generations**, start with saved snapshots every **200 generations**
when keeping separate recovery and permanent schedules. Saving every 100 has the
lowest measured checkpoint cost for independent lineages, but makes every
checkpoint permanent. At 200, checkpoint work was only about 60 ms higher over
1,000 generations. Whole-run variation prevents claiming a precise universal
optimum. Branching histories are much less sensitive to intervals of 200–1,000;
independent histories incur more repeated serialization and write traffic at
500–1,000. The older sweep with temporary interval 10 predates the serialization
optimization and should not set the current recommendation. Choose recovery
frequency based on acceptable lost work, and saved frequency also on historical
inspection needs. The application defaults remain 100 saved and 10 temporary;
this benchmark does not change existing run settings.

During evolution, each `sorterPoolMember.History` contains a previous-snapshot
`RootId` and a newest-first immutable list of `sorterPoolMutationStep` structs.
Each step holds only `BirthMutationIndex` and `Birthday`. A surviving child adds
one node whose tail is the parent's history. Retained parents reuse their lists.
The root GUID and list reference form a 24-byte struct inside the member, without
an extra history object or option wrapper. On the measured 64-bit .NET runtime,
each list node occupies 32 bytes, compared with 40 bytes per flat birth record.
The extra per-member fields mean very short histories can use slightly more
memory; long histories benefit most.

Temporary recovery writes preserve the preceding permanent anchor and all ancestry
still needed by survivors. They never reset history. History is rebased only after
a permanent snapshot is observed/saved, for subsequent evolution.

Serialization regenerates deterministic member IDs from the exact original
39-byte canonical input using stack buffers. It indexes a single birth buffer and
sorts birth fields directly, without per-comparison tuple allocations. The birth
DTO is also a value record, retaining the existing MessagePack fields and bytes.
No long-lived serialization cache or additional member/history fields are used.

For persistence, each `sorterPoolBirth` is a value record containing the child member ID, parent
member ID, `BirthMutationIndex`, and `Birthday`. `BirthMutationIndex` is the cursor
actually used to create that child. The child's own `MutationIndex` starts at zero
and subsequently counts offspring attempted by that child; it is not its birth
cursor. The existing birthday convention is unchanged: a birth during the
generation-g transition first appears in snapshot g+1, with `Birthday = g`.

After cutoff adjustment, duplicate filtering, and survivor selection, only births
reachable from the survivors remain. History nodes are allocated only for winning
children. Dead parents remain as shared mutation steps while they have living
descendants; extinct branches become collectible without a generation-wide graph
traversal. No ancestor models, evaluations, RNG states,
or references to past populations are held by these records. The retained history
is bounded by the selected population sizes across one snapshot interval, rather
than the number of offspring evaluated or the total run length.

Each interval also stores its base generation, a fingerprint of the earlier pool's
identities and mutation state, mutator ID, mutation mod, and
replay version. These fields bind reconstruction to its run and base population;
member IDs alone do not distinguish runs with different mutation mods.

Toroidal migration uses genealogy replay version 2. Its shared fingerprint binds
the entire earlier pool set, including the lattice mapping, and reconstruction
can find a root in any of those pools. Copies retain the same logical member ID,
mutation cursor, and immutable history; their evaluations may differ under local
comparator limits. Copying is not a mutation birth. At each permanent boundary,
all pools rebase to the same population anchor. The inspector follows roots
across pools when traversing multiple saved intervals. Ordinary independent-pool
SGD continues to use replay version 1 and its original per-pool anchors. The flat
birth table and DTO field layout are unchanged.

The genealogy DTO keys introduced in snapshot version 3 remain unchanged in
version 8, which includes an optional [toroidal pool lattice](evaluation.md#optional-pool-lattice).
Member records store their [lifespan](evaluation.md#member-lifespan). Nonzero
limits participate in the genealogy fingerprint. Unlimited members preserve
the fingerprints of earlier snapshots.
Removing delivered-copy logs does not change genealogy replay. Saving validates and
flattens the reachable histories into the same sorted roots and deduplicated,
parent-before-child birth table. IDs are regenerated from the root, original
mutator ID, and mutation indices. Loading rebuilds shared tails and releases the
temporary lookup table. `SorterPoolHistory.flatten` exposes one pool's flat graph;
`SorterPoolSet.flatten` validates and flattens a complete snapshot in one pass.
Neither representation is cached alongside the runtime histories. Traversals are
iterative, including long chains. Holding past observations explicitly will keep
those observations' histories alive, as with any retained snapshot.

## Reconstruction

### Viewing in the desktop app

In **Results Execution**, highlight a parameter-file row and choose **View snapshot
members** to open its latest saved permanent snapshot. You can also open any
`SorterPoolSet` file directly in **File inspector**.

Choose **Load snapshot members**, select a pool and member, then choose **View
ancestors**. The Ancestors tab lists the path from the previous snapshot through
the selected survivor, oldest first. Selecting a row shows that member's model
network, full member and parent IDs, model ID, mutation mod, and birth mutation
index. Member evaluations are recomputed using the snapshot's exact saved test inputs.

The pool selector also offers **All pools** to plot and list every member in the
snapshot. Selecting a graph position filters the list by evaluated CE and stage
counts. The **Pool** column identifies each member's source pool; copies of a
member in different pools remain separate entries. Selecting an entry opens its
network and uses that pool for ancestry reconstruction. The viewer remembers the
chosen scope and member, including which pool contains a copied member.

Only the selected lineage is reconstructed. Loading and replay run in the
background and can be cancelled. Saved query values recreate the original mutator,
and the stored dependency identity locates the previous snapshot; current workspace
settings, run definitions, and setup payloads are not needed. The viewer never
writes snapshot files. Generation zero and older files without genealogy remain
browsable. The **Ancestors** tab and ancestry buttons are disabled for initial
snapshots, members without parents, and files without genealogy. A saved Ancestors
tab preference falls back to Members when ancestry is unavailable. A missing or damaged
previous snapshot produces an error rather than a partial ancestry.

Network previews show at most 1,024 comparators, with a label when truncated;
reconstructed models remain complete. Ancestors do not show inferred historical
evaluation metrics. A member already present in the previous snapshot appears as
a single row.

### Library API

Use the original run's mutator configuration and the indicated earlier snapshot:

```fsharp
let ancestors =
    SorterPoolGenealogy.reconstructAncestors
        mutator previousSnapshot currentSnapshot poolIndex survivorId
```

The result is ordered from the ancestor in the earlier snapshot to the immediate
parent. `reconstructLineage` has the same arguments and includes the selected
survivor as its final element. A survivor already present in the earlier snapshot
has no new ancestors in this interval, so `reconstructAncestors` returns an empty
array and `reconstructLineage` returns just that member. To follow an older lineage,
load the next earlier snapshot and repeat for the returned root.
`reconstructLineageWithCancellation` additionally accepts a cancellation token
before the other arguments.

Reconstruction applies deterministic mutations forward along just the requested
path. It validates the base snapshot, mutator, graph, birth identities, and final
model ID. The returned `sorterPoolAncestor` values contain full models, IDs,
parent IDs, birthdays, and mutation mods. They do not claim to reproduce historical
evaluations or the changing offspring cursor at every generation. Historical
evaluation replay would also require its original test inputs and cutoff context.

## Snapshot and resume behavior

The function runner supplies its permanent snapshot generations to
`StandardSgd.runObservedPreparedWithSnapshots` or `resumeObservedWithSnapshots`.
`runObservedWithSnapshots` is also available for callers supplying source models
directly. These APIs take a `Set<int>` of permanent boundaries before the existing
observer and run arguments.

The observer receives the completed interval before the evolving state is rebased
onto that snapshot. The returned final population is exactly the last observation,
including its genealogy. Temporary checkpoints retain the preceding permanent
anchor and all still-needed interval ancestry. Resumption at a temporary checkpoint
continues that history; resumption at a permanent checkpoint starts the next
interval. This also applies when extending a run beyond its former final snapshot.

The original `runObserved`, `runObservedPrepared`, and `resumeObserved` APIs remain
available. They do not designate permanent boundaries, so their history remains
anchored at the initial snapshot (or the existing anchor when resuming).

Snapshot payload versions 3 through 6 include genealogy; version 2 remains readable
with `Genealogy = None`. Direct library continuation from a legacy checkpoint begins
new history at that checkpoint and cannot recover previously discarded ancestry.
MSUF4 Standard SGD function version 9 and MSRS version 3 identify the configurable
tracking contract and interval-specific output identities (genealogy was introduced
in versions 8 and 2). MSUF4 version 10 and MSRS version 4 rename the size cutoff
parameter to `SortedFractionForSizeCutoff`. To execute an older run, use the
current function definition and regenerate its parameter files. Sealed projects
require a new project version.
Earlier genealogy-only snapshot files remain readable.

Replay version 1 assumes the current deterministic mutation implementations and
the original RNG choice and mutator parameters. Changes to mutation or RNG
semantics need an explicit replay/version migration.
