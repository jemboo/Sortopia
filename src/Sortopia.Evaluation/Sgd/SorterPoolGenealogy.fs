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
    MutationMod: int
    Birthday: int
    ParentId: Guid<sorterPoolMemberId> option
}

module SorterPoolGenealogy =
    let makeMemberId (parentId: Guid<sorterPoolMemberId>) (cursor: int) (mutatorId: Guid<sorterModelMutatorId>) : Guid<sorterPoolMemberId> =
        GuidUtils.guidFromObjs [box parentId; box cursor; box mutatorId] |> UMX.tag

    // Bind an interval to the exact earlier population, including mutation cursors.
    // Model IDs are the same deterministic identities used by mutation itself.
    let private fingerprint (generation: int) (testsId: Guid<sortableTestsId>) (pool: sorterPool) =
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
                yield box (m.ParentId |> Option.map UMX.untag |> Option.defaultValue Guid.Empty)
        } |> GuidUtils.guidFromObjs

    /// Called only after a permanent snapshot has been observed/saved.
    let start generation testsId mutator mutationMod (pool: sorterPool) =
        let genealogy =
            { Version = 1; BaseGeneration = generation; BaseFingerprint = fingerprint generation testsId pool
              MutatorId = SorterModelMutator.getId mutator; MutationMod = mutationMod
              Roots = pool.Members |> Array.map _.Id |> Array.sort; Births = [||] }
        { pool with Genealogy = Some genealogy }

    /// Losing offspring never enter the history. Shared ancestors are visited once.
    let retain (newBirths: sorterPoolBirth array) (pool: sorterPool) =
        let genealogy = pool.Genealogy |> Option.defaultWith (fun () -> invalidOp "Missing genealogy anchor.")
        let births = Dictionary<Guid<sorterPoolMemberId>, sorterPoolBirth>(genealogy.Births.Length + newBirths.Length)
        for birth in genealogy.Births do births.Add(birth.Id, birth)
        for birth in newBirths do births.Add(birth.Id, birth)
        let needed = HashSet<Guid<sorterPoolMemberId>>()
        for survivor in pool.Members do
            let mutable cursor = survivor.Id
            let mutable visiting = true
            while visiting && needed.Add cursor do
                match births.TryGetValue cursor with
                | true, birth -> cursor <- birth.ParentId
                | _ -> visiting <- false
        let retained =
            { genealogy with
                Roots = genealogy.Roots |> Array.filter needed.Contains
                Births = Array.append (genealogy.Births |> Array.filter (fun birth -> needed.Contains birth.Id))
                                     (newBirths |> Array.filter (fun birth -> needed.Contains birth.Id)) }
        { pool with Genealogy = Some retained }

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
        if previous.TestsId <> current.TestsId || previous.Generation <> genealogy.BaseGeneration
           || basePool.Id <> pool.Id || fingerprint previous.Generation previous.TestsId basePool <> genealogy.BaseFingerprint then
            invalidArg "previous" "The earlier snapshot does not match this genealogy's anchor."
        if SorterModelMutator.getId mutator <> genealogy.MutatorId then
            invalidArg "mutator" "Use the original genealogy mutator configuration."
        let survivor = pool.Members |> Array.tryFind (fun m -> m.Id = memberId)
                       |> Option.defaultWith (fun () -> invalidArg "memberId" "Unknown surviving member.")
        let births = Dictionary<Guid<sorterPoolMemberId>, sorterPoolBirth>()
        for birth in genealogy.Births do births.Add(birth.Id, birth)
        let path = ResizeArray<sorterPoolBirth>()
        let mutable cursor = memberId
        let mutable visiting = true
        while visiting do
            token.ThrowIfCancellationRequested()
            match births.TryGetValue cursor with
            | true, birth -> path.Add birth; cursor <- birth.ParentId
            | _ -> visiting <- false
        let root = basePool.Members |> Array.tryFind (fun m -> m.Id = cursor)
                   |> Option.defaultWith (fun () -> invalidArg "previous" "An ancestor is missing from the earlier snapshot.")
        if root.MutationMod <> genealogy.MutationMod then invalidArg "previous" "The mutation mod differs from the genealogy."
        let lineage = ResizeArray<sorterPoolAncestor>()
        let mutable parent : sorterPoolAncestor =
            { Id = root.Id; Model = root.Model; MutationMod = root.MutationMod; Birthday = root.Birthday; ParentId = root.ParentId }
        lineage.Add parent
        for index = path.Count - 1 downto 0 do
            token.ThrowIfCancellationRequested()
            let birth = path[index]
            if birth.Id <> makeMemberId birth.ParentId birth.BirthMutationIndex genealogy.MutatorId then
                invalidArg "current" "A genealogy birth has an inconsistent identity."
            let model = SorterModelMutator.makeMutantSorterModelFromIndexAndMod mutator parent.Model
                            (UMX.tag birth.BirthMutationIndex) (UMX.tag genealogy.MutationMod)
            parent <- { Id = birth.Id; Model = model; MutationMod = genealogy.MutationMod
                        Birthday = birth.Birthday; ParentId = Some birth.ParentId }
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
