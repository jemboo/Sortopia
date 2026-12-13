namespace Sortopia.Evaluation.Sgd

open System
open System.Collections.Generic
open FSharp.UMX
open Sortopia.Core
open Sortopia.Sorting
open Sortopia.Models.Sorting
open Sortopia.Evaluation

/// An ancestral model and its identity. Historical evaluations and mutable
/// offspring cursors are deliberately not represented as reconstructed state.
type sorterPoolAncestor = {
    Id: Guid<sorterPoolMemberId>
    Model: sorterModel
    MutationMod: int<mutationMod>
    Birthday: int<generation>
    ParentId: Guid<sorterPoolMemberId> option
    BirthMutationIndex: int<mutationIndex> option
}

module SorterPoolGenealogy =
    let makeMemberId (parentId: Guid<sorterPoolMemberId>) (cursor: int<mutationIndex>) (mutatorId: Guid<sorterModelMutatorId>) : Guid<sorterPoolMemberId> =
        SorterPoolHistory.makeMemberId parentId cursor mutatorId

    // Bind an interval to the exact earlier population, including mutation cursors.
    // Model IDs are the same deterministic identities used by mutation itself.
    let private fingerprint (generation: int<generation>) (testsId: Guid<sortableTestsId>) (pool: sorterPool) : Guid<sorterPoolFingerprint> =
        seq {
            yield box "Sortopia.SurvivorGenealogy/base/v1"
            yield box generation
            yield box testsId
            yield box pool.Id
            yield box pool.RawCeLength
            for m in pool.Members |> Array.sortBy _.Id do
                yield box m.Id
                yield box (SorterModel.getId m.Model)
                yield box m.MutationIndex
                yield box m.MutationMod
                yield box m.Birthday
                // Preserve the fingerprints of snapshots written before lifespan limits.
                if m.Lifespan <> 0<generation> then yield box m.Lifespan
                yield box (m.ParentId |> Option.map UMX.untag |> Option.defaultValue Guid.Empty)
        } |> GuidUtils.guidFromObjs |> UMX.tag

    /// Drop recorded history when continuing with tracking disabled. Saved inputs remain immutable.
    let clear (pool: sorterPool) =
        if pool.Genealogy.IsNone then pool
        else { pool with Genealogy = None
                         Members = pool.Members |> Array.map (fun m -> { m with History = SorterPoolHistory.empty }) }

    /// Anchor new tracking, or rebase after a permanent snapshot has been observed/saved.
    let start generation testsId mutator mutationMod (pool: sorterPool) =
        let genealogy =
            { Version = 1<genealogyVersion>; BaseGeneration = generation; BaseFingerprint = fingerprint generation testsId pool
              MutatorId = SorterModelMutator.getId mutator; MutationMod = mutationMod }
        { pool with Genealogy = Some genealogy
                    Members = pool.Members |> Array.map (fun m -> { m with History = SorterPoolHistory.root m.Id }) }

    // Version 2 anchors the whole population so a migrant can retain its lineage
    // even when its root lived in another pool at the preceding checkpoint.
    let private populationFingerprint (value: sorterPoolSet) =
        seq {
            yield box "Sortopia.SurvivorGenealogy/population/v2"
            yield box value.Generation
            yield box value.TestsId
            match value.Lattice with
            | None -> yield box 0
            | Some lattice ->
                yield box lattice.Lengths.Length
                for length in lattice.Lengths do yield box length
                for KeyValue(id, point) in lattice.Positions do
                    yield box id
                    for coordinate in point.Coords do yield box coordinate
            for pool in value.Pools |> Array.sortBy _.Id do
                yield box (fingerprint value.Generation value.TestsId pool)
        } |> GuidUtils.guidFromObjs |> UMX.tag<sorterPoolFingerprint>

    let startPopulation mutator mutationMod (value: sorterPoolSet) =
        let genealogy = {
            Version = 2<genealogyVersion>; BaseGeneration = value.Generation; BaseFingerprint = populationFingerprint value
            MutatorId = SorterModelMutator.getId mutator; MutationMod = mutationMod }
        let pools = value.Pools |> Array.map (fun pool ->
            { pool with Genealogy = Some genealogy
                        Members = pool.Members |> Array.map (fun m -> { m with History = SorterPoolHistory.root m.Id }) })
        { value with Pools = pools }

    /// Rebuild shared tails from the existing flat snapshot table, then discard
    /// that table and its index. Reject duplicate, cyclic, and unreachable entries.
    let restore (roots: Guid<sorterPoolMemberId> array) (births: sorterPoolBirth array) (pool: sorterPool) =
        let invalid () = invalidArg "value" "Invalid or incomplete survivor genealogy."
        let histories = Dictionary<Guid<sorterPoolMemberId>, sorterPoolHistory>()
        for root in roots do
            if %root = Guid.Empty || not (histories.TryAdd(root, SorterPoolHistory.root root)) then invalid ()
        for birth in births do
            if %birth.Id = Guid.Empty || histories.ContainsKey birth.Id then invalid ()
            match histories.TryGetValue birth.ParentId with
            | false, _ -> invalid ()
            | true, history -> histories.Add(birth.Id, SorterPoolHistory.extend birth.BirthMutationIndex birth.Birthday history)
        let members = pool.Members |> Array.map (fun m ->
            match histories.TryGetValue m.Id with
            | false, _ -> invalid ()
            | true, history -> { m with History = history })
        let needed = HashSet<sorterPoolMutationStep list>(HashIdentity.Reference)
        let neededRoots = HashSet<Guid<sorterPoolMemberId>>()
        for memberValue in members do
            neededRoots.Add memberValue.History.RootId |> ignore
            let mutable cursor = memberValue.History.Steps
            while not (List.isEmpty cursor) && needed.Add cursor do cursor <- cursor.Tail
        if needed.Count <> births.Length || neededRoots.Count <> roots.Length then invalid ()
        // Validate stored intermediate identities too, not just surviving leaves.
        let genealogy = pool.Genealogy |> Option.defaultWith invalid
        for birth in births do
            if birth.Id <> makeMemberId birth.ParentId birth.BirthMutationIndex genealogy.MutatorId then invalid ()
        { pool with Members = members }

    /// Replays only the requested lineage, oldest first, including the snapshot
    /// root and the selected survivor. The original run's mutator is required.
    let reconstructLineageWithCancellation (token: System.Threading.CancellationToken) mutator (previous: sorterPoolSet) (current: sorterPoolSet) poolIndex memberId =
        token.ThrowIfCancellationRequested()
        SorterPoolSet.validate previous |> ignore
        SorterPoolSet.validate current |> ignore
        if poolIndex < 0 || poolIndex >= current.Pools.Length || poolIndex >= previous.Pools.Length then
            invalidArg "poolIndex" "Unknown pool."
        let pool, basePool = current.Pools[poolIndex], previous.Pools[poolIndex]
        let genealogy = pool.Genealogy |> Option.defaultWith (fun () -> invalidArg "current" "This checkpoint has no survivor genealogy.")
        let anchored =
            if genealogy.Version = 2<genealogyVersion> then populationFingerprint previous = genealogy.BaseFingerprint
            else basePool.Id = pool.Id && fingerprint previous.Generation previous.TestsId basePool = genealogy.BaseFingerprint
        if previous.TestsId <> current.TestsId || previous.Generation <> genealogy.BaseGeneration || not anchored then
            invalidArg "previous" "The earlier snapshot does not match this genealogy's anchor."
        if SorterModelMutator.getId mutator <> genealogy.MutatorId then
            invalidArg "mutator" "Use the original genealogy mutator configuration."
        let survivor = pool.Members |> Array.tryFind (fun m -> m.Id = memberId)
                       |> Option.defaultWith (fun () -> invalidArg "memberId" "Unknown surviving member.")
        let path = ResizeArray<sorterPoolMutationStep>()
        for step in survivor.History.Steps do
            token.ThrowIfCancellationRequested()
            path.Add step
        let roots = if genealogy.Version = 2<genealogyVersion> then previous.Pools |> Seq.collect _.Members else basePool.Members :> seq<_>
        let root = roots |> Seq.tryFind (fun m -> m.Id = survivor.History.RootId)
                   |> Option.defaultWith (fun () -> invalidArg "previous" "An ancestor is missing from the earlier snapshot.")
        if root.MutationMod <> genealogy.MutationMod then invalidArg "previous" "The mutation mod differs from the genealogy."
        let lineage = ResizeArray<sorterPoolAncestor>()
        let mutable parent : sorterPoolAncestor =
            { Id = root.Id; Model = root.Model; MutationMod = root.MutationMod; Birthday = root.Birthday; ParentId = root.ParentId; BirthMutationIndex = None }
        lineage.Add parent
        for index = path.Count - 1 downto 0 do
            token.ThrowIfCancellationRequested()
            let birth = path[index]
            let model = SorterModelMutator.makeMutantSorterModelFromIndexAndMod mutator parent.Model
                            birth.BirthMutationIndex genealogy.MutationMod
            parent <- { Id = makeMemberId parent.Id birth.BirthMutationIndex genealogy.MutatorId; Model = model; MutationMod = genealogy.MutationMod
                        Birthday = birth.Birthday; ParentId = Some parent.Id; BirthMutationIndex = Some birth.BirthMutationIndex }
            lineage.Add parent
        if SorterModel.getId parent.Model <> SorterModel.getId survivor.Model then
            invalidArg "current" "Replayed lineage does not match the surviving model."
        lineage.ToArray()

    let reconstructLineage mutator previous current poolIndex memberId =
        reconstructLineageWithCancellation System.Threading.CancellationToken.None mutator previous current poolIndex memberId

    /// Excludes the selected survivor; an unchanged snapshot root has no new ancestors.
    let reconstructAncestors mutator previous current poolIndex memberId =
        let lineage = reconstructLineage mutator previous current poolIndex memberId
        lineage |> Array.take (lineage.Length - 1)
