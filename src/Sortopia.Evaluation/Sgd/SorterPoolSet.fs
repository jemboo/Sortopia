namespace Sortopia.Evaluation.Sgd

open System
open System.Collections.Generic
open FSharp.UMX
open Sortopia.Sorting
open Sortopia.Models.Sorting
open Sortopia.Evaluation

/// A completed, evaluated member. MutationIndex advances even when its children lose.
type sorterPoolMember = {
    Id: Guid<sorterPoolMemberId>
    Model: sorterModel
    MutationIndex: int
    MutationMod: int
    Birthday: int
    ParentId: Guid<sorterPoolMemberId> option
    Evaluation: sorterEval
}

/// One deterministic birth, without retaining the ancestor's model or evaluation.
[<Struct>]
type sorterPoolBirth = {
    Id: Guid<sorterPoolMemberId>
    ParentId: Guid<sorterPoolMemberId>
    BirthMutationIndex: int
    Birthday: int
}

/// Only roots and births reachable from the current survivors are retained.
type sorterPoolGenealogy = {
    Version: int
    BaseGeneration: int
    BaseFingerprint: Guid
    MutatorId: Guid<sorterModelMutatorId>
    MutationMod: int
    Roots: Guid<sorterPoolMemberId> array
    Births: sorterPoolBirth array
}

type sorterPool = {
    Id: Guid<sorterPoolId>
    RawCeLength: int
    Members: sorterPoolMember array
    Genealogy: sorterPoolGenealogy option
}

/// Population at one generation; model prefixes and mutation cursors are preserved.
/// Sampled history is stored separately as SorterPoolSummarySet results.
type sorterPoolSet = {
    Generation: int
    TestsId: Guid<sortableTestsId>
    Pools: sorterPool array
}

module SorterPoolSet =
    let private validateGenealogy generation (pool: sorterPool) (genealogy: sorterPoolGenealogy) =
        let invalid () = invalidArg "value" "Invalid or incomplete survivor genealogy."
        if isNull (box genealogy) || genealogy.Version <> 1
           || genealogy.BaseGeneration < 0 || genealogy.BaseGeneration > generation
           || genealogy.BaseFingerprint = Guid.Empty || %genealogy.MutatorId = Guid.Empty
           || isNull genealogy.Roots || isNull genealogy.Births then invalid ()
        let roots = HashSet<Guid<sorterPoolMemberId>>()
        let births = Dictionary<Guid<sorterPoolMemberId>, sorterPoolBirth>()
        for root in genealogy.Roots do
            if %root = Guid.Empty || not (roots.Add root) then invalid ()
        // Births are in parent-before-child order. This also rejects cycles.
        for birth in genealogy.Births do
            if %birth.Id = Guid.Empty || roots.Contains birth.Id || births.ContainsKey birth.Id
               || birth.BirthMutationIndex < 0 || birth.Birthday < genealogy.BaseGeneration
               || birth.Birthday >= generation then invalid ()
            match births.TryGetValue birth.ParentId with
            | true, parent when parent.Birthday < birth.Birthday -> ()
            | false, _ when roots.Contains birth.ParentId -> ()
            | _ -> invalid ()
            births.Add(birth.Id, birth)
        let needed = HashSet<Guid<sorterPoolMemberId>>()
        for memberValue in pool.Members do
            if memberValue.MutationMod <> genealogy.MutationMod then invalid ()
            match births.TryGetValue memberValue.Id with
            | true, birth when memberValue.ParentId = Some birth.ParentId && memberValue.Birthday = birth.Birthday -> ()
            | false, _ when roots.Contains memberValue.Id -> ()
            | _ -> invalid ()
            let mutable cursor = memberValue.Id
            let mutable visiting = true
            while visiting && needed.Add cursor do
                match births.TryGetValue cursor with
                | true, birth -> cursor <- birth.ParentId
                | _ -> visiting <- false
        if needed.Count <> roots.Count + births.Count then invalid ()

    /// Compact legacy evaluations without changing models, identities or cursors.
    let toV1 (value: sorterPoolSet) =
        let pools = value.Pools |> Array.map (fun pool ->
            if pool.Members |> Array.forall (fun m -> match m.Evaluation with sorterEval.V1 _ -> true | _ -> false) then pool
            else
                let members = pool.Members |> Array.map (fun m -> { m with Evaluation = SorterEval.toV1 m.Evaluation })
                { pool with Members = members })
        { value with Pools = pools }

    let validate (value: sorterPoolSet) =
        if value.Generation < 0 || %value.TestsId = Guid.Empty then invalidArg "value" "Invalid SGD generation or tests identity."
        if isNull value.Pools || value.Pools.Length = 0 then invalidArg "value" "An SGD result needs pools."
        let unique name ids =
            if ids |> Array.contains Guid.Empty || (Array.distinct ids).Length <> ids.Length then
                invalidArg "value" $"Invalid or duplicate {name} identities."
        unique "pool" (value.Pools |> Array.map (fun pool -> %pool.Id))
        for pool in value.Pools do
            if pool.RawCeLength < 0 || isNull pool.Members || pool.Members.Length = 0 then invalidArg "value" "Invalid SGD pool."
            unique "member" (pool.Members |> Array.map (fun memberValue -> %memberValue.Id))
            for memberValue in pool.Members do
                if memberValue.MutationIndex < 0 || memberValue.Birthday < 0 || memberValue.Birthday > value.Generation then
                    invalidArg "value" "Invalid SGD mutation cursor or birthday."
                if SorterModel.getChannelCount memberValue.Model <> SorterEval.getChannelCount memberValue.Evaluation then
                    invalidArg "value" "SGD model and evaluation widths differ."
            pool.Genealogy |> Option.iter (validateGenealogy value.Generation pool)
        value
