# Survivor genealogy

Standard SGD records the ancestry needed to reconstruct surviving models from the
previous permanent `SorterPoolSet` snapshot. Each pool has an optional `Genealogy`.
New runs populate it, including an empty birth history at generation zero.

Each `sorterPoolBirth` is a value record containing the child member ID, parent
member ID, `BirthMutationIndex`, and `Birthday`. `BirthMutationIndex` is the cursor
actually used to create that child. The child's own `MutationIndex` starts at zero
and subsequently counts offspring attempted by that child; it is not its birth
cursor. The existing birthday convention is unchanged: a birth during the
generation-g transition first appears in snapshot g+1, with `Birthday = g`.

After cutoff adjustment, duplicate filtering, and survivor selection, only births
reachable from the survivors remain. Dead parents are retained as birth records
while they have living descendants. Shared ancestors are stored once, and extinct
branches and unused roots disappear. No ancestor models, evaluations, RNG states,
or references to past populations are held by these records. The retained history
is bounded by the selected population sizes across one snapshot interval, rather
than the number of offspring evaluated or the total run length.

Each interval also stores its base generation, a fingerprint of the earlier pool's
identities and mutation state, required root IDs, mutator ID, mutation mod, and
replay version. These fields bind reconstruction to its run and base population;
member IDs alone do not distinguish runs with different mutation mods.

## Reconstruction

### Viewing in the desktop app

In **Results Execution**, highlight a parameter-file row and choose **View snapshot
members** to open its latest saved permanent snapshot. You can also open any
`SorterPoolSet` file directly in **File inspector**.

Choose **Load snapshot members**, select a pool and member, then choose **View
ancestors**. The Ancestors tab lists the path from the previous snapshot through
the selected survivor, oldest first. Selecting a row shows that member's model
network, full member and parent IDs, model ID, mutation mod, and birth mutation
index. The Members tab also shows the snapshot's saved evaluation metrics.

Only the selected lineage is reconstructed. Loading and replay run in the
background and can be cancelled. Saved query values recreate the original mutator,
and the stored dependency identity locates the previous snapshot; current workspace
settings, run definitions, and setup payloads are not needed. The viewer never
writes snapshot files. Generation zero and older files without genealogy remain
browsable, with an explanation when ancestry is unavailable. A missing or damaged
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

Snapshot payload version 3 includes genealogy; version 2 remains readable with
`Genealogy = None`. Direct library continuation from a legacy checkpoint begins
new history at that checkpoint and cannot recover previously discarded ancestry.
MSUF4 Standard SGD function version 8 and MSRS version 2 identify the new persisted
output contract. Earlier function versions require a new run using the current
definition, preventing reuse of old cached outputs without genealogy.

Replay version 1 assumes the current deterministic mutation implementations and
the original RNG choice and mutator parameters. Changes to mutation or RNG
semantics need an explicit replay/version migration.
