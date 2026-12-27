namespace Sortopia.Models.Sorting

open System
open FSharp.UMX
open Sortopia.Core
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting.Simple

[<RequireQualifiedAccess>]
type activationMutation =
    | AllActive
    | BoundedInteger of stepProbability: float
    | IndependentBoolean of flipProbability: float
    /// None inherits the parent's threshold. Some overrides it for the offspring only.
    | PathThreshold of minPathCount: int<stagePathCount> option

    member this.Kind =
        match this with
        | AllActive -> activationKind.AllActive
        | BoundedInteger _ -> activationKind.BoundedInteger
        | IndependentBoolean _ -> activationKind.IndependentBoolean
        | PathThreshold _ -> activationKind.PathThreshold

module private ActivationMutation =
    // Keep the same identity inputs and the same independent random stream as saved runs.
    let rateId name encodingId rate =
        if not (Double.IsFinite rate) || rate < 0.0 || rate > 1.0 then
            invalidArg "activatorMutationRate" "Activator mutation rate must be finite and between 0 and 1."
        let bits = BitConverter.DoubleToInt64Bits(if rate = 0.0 then 0.0 else rate)
        [box name; box encodingId; box bits] |> GuidUtils.guidFromObjs |> UMX.tag<sorterModelMutatorId>

    let pathId encodingId (minimum: int<stagePathCount>) =
        [box "simpleSorterModelSMutator/minPathCount/v1"; box encodingId; box (int minimum)]
        |> GuidUtils.guidFromObjs |> UMX.tag<sorterModelMutatorId>

    let rng encoding id =
        let seed = [box "activators"; box id] |> GuidUtils.guidFromObjs
        (SorterEncodingMutator.rngFactory encoding).Create seed

    let rankId inner rate =
        if not (Double.IsFinite rate) || rate < 0. || rate > 1. then
            invalidArg "RankerMutationRate" "RankerMutationRate must be finite and between zero and one."
        rateId "rankedSorterModelMutator/v1" inner rate

type sorterModelMutator =
    private {
        encoding: sorterEncodingMutator
        activation: activationMutation
        ranking: float option
        id: Guid<sorterModelMutatorId>
    }

    static member create (encoding: sorterEncodingMutator) (activation: activationMutation) =
        if obj.ReferenceEquals(encoding, null) then nullArg "encoding"
        if obj.ReferenceEquals(activation, null) then nullArg "activation"
        let encodingId = SorterEncodingMutator.getId encoding
        let id =
            match activation with
            | activationMutation.AllActive -> encodingId
            | activationMutation.BoundedInteger rate -> ActivationMutation.rateId "simpleSorterModelRMutator" encodingId rate
            | activationMutation.IndependentBoolean rate -> ActivationMutation.rateId "simpleSorterModelSMutator" encodingId rate
            | activationMutation.PathThreshold None -> ActivationMutation.rateId "simpleSorterModelSMutator" encodingId 0.0
            | activationMutation.PathThreshold (Some minimum) ->
                if minimum < 0<stagePathCount> then invalidArg "MinPathCount" "MinPathCount must be nonnegative."
                ActivationMutation.pathId encodingId minimum
        { encoding = encoding; activation = activation; ranking = None; id = id }

    static member withRanker (mutator: sorterModelMutator) rate =
        if mutator.ranking.IsSome then invalidArg "mutator" "The mutator already has ranked ordering."
        { mutator with ranking = Some rate; id = ActivationMutation.rankId mutator.Id rate }

    static member ranked encoding rate =
        sorterModelMutator.withRanker (sorterModelMutator.create encoding activationMutation.AllActive) rate

    static member allActive encoding = sorterModelMutator.create encoding activationMutation.AllActive
    static member bounded encoding rate = sorterModelMutator.create encoding (activationMutation.BoundedInteger rate)
    static member independent encoding rate = sorterModelMutator.create encoding (activationMutation.IndependentBoolean rate)
    static member inheritPaths encoding = sorterModelMutator.create encoding (activationMutation.PathThreshold None)
    static member createWithMinPathCount encoding minimum =
        sorterModelMutator.create encoding (activationMutation.PathThreshold (Some minimum))

    member this.Encoding = this.encoding
    member this.Activation = this.activation
    member this.RankerMutationRate = this.ranking
    member this.Kind =
        let family = SorterEncodingMutator.getKind this.encoding
        if this.ranking.IsSome then SorterModelKind.ranked family this.activation.Kind else SorterModelKind.create family this.activation.Kind
    member this.Id = this.id

    member private this.CheckParent (parent: sorterModel) =
        if this.Kind <> parent.Kind then invalidArg "parent" "Mutator and parent must have matching encodings, activation kinds and ordering."

    member internal this.MutatorIdFor (parent: sorterModel) =
        this.CheckParent parent
        match this.activation, parent.ActivationState with
        | activationMutation.PathThreshold None, sorterActivation.PathThreshold minimum ->
            let id = ActivationMutation.pathId (SorterEncodingMutator.getId this.encoding) minimum
            match this.ranking with Some rate -> ActivationMutation.rankId id rate | None -> id
        | _ -> this.Id

    member this.MakeEncodingId (parent: sorterModel) index modd =
        CommonMutator.makeSorterModelId parent.Id (this.MutatorIdFor parent) index modd

    member private this.Mutate (parent: sorterModel) (id: Guid<sorterModelId>) =
        // Only MSCE can change the number of units. Carry the original indices through
        // that one mutation pass so ranks and activators follow the very same edits.
        let child, origins =
            match parent.Encoding, this.activation, this.ranking with
            | Msce _, activationMutation.AllActive, None
            | Msce _, activationMutation.PathThreshold _, None ->
                SorterEncodingMutator.makeMutantSorterModelFromId this.encoding parent.Encoding id, None
            | Msce _, _, _ ->
                let indices = Array.init (SorterEncodingModel.getLength parent.Encoding) (fun i -> i)
                let child, indices = SorterEncodingMutator.mutateWithEntries this.encoding parent.Encoding id -1 indices
                child, Some indices
            | _ -> SorterEncodingMutator.makeMutantSorterModelFromId this.encoding parent.Encoding id, None
        let carry initial (values: 'a[]) =
            match origins with
            | None -> values
            | Some indices -> Array.map (fun i -> if i < 0 then initial () else values[i]) indices
        let activation =
            match this.activation, parent.ActivationState with
            | activationMutation.AllActive, sorterActivation.AllActive -> sorterActivation.AllActive
            | activationMutation.PathThreshold minimum, sorterActivation.PathThreshold inherited ->
                sorterActivation.PathThreshold (defaultArg minimum inherited)
            | activationMutation.IndependentBoolean rate, sorterActivation.IndependentBoolean flags ->
                let rng = ActivationMutation.rng this.encoding id
                let flip value = if float (rng.NextUInt()) / 4294967296.0 < rate then not value else value
                sorterActivation.IndependentBoolean (carry (fun () -> false) flags |> Array.map flip)
            | activationMutation.BoundedInteger rate, sorterActivation.BoundedInteger (maximum, flags) ->
                let rng = ActivationMutation.rng this.encoding id
                let step value =
                    if maximum = 0 || rate = 0.0 || rng.NextFloat() >= rate then value
                    else
                        let delta = if rng.NextIndex 2 = 0 then -1L else 1L
                        int (max (-int64 maximum) (min (int64 maximum) (int64 value + delta)))
                sorterActivation.BoundedInteger (maximum, carry (fun () -> 0) flags |> Array.map step)
            | _ -> invalidArg "parent" "Mutator and parent activation kinds differ."
        match this.ranking, parent.Ranking with
        | Some rate, Some ranked ->
            let seed = GuidUtils.guidFromObjs [box "ranker/mutation/v1"; box id]
            let rng = (SorterEncodingMutator.rngFactory this.encoding).Create seed
            let flip rank =
                if rate = 1. || (rate > 0. && rng.NextFloat() < rate) then rank ^^^ (1UL <<< rng.NextIndex 64)
                else rank
            let ranks = carry rng.NextULong ranked.Ranks |> Array.map flip
            sorterModel.createRanked child activation ranks
        | None, None -> sorterModel.create child activation
        | _ -> invalidArg "parent" "Mutator and parent ordering differ."

    member this.MakeSorterModelFromId parent id =
        this.CheckParent parent
        this.Mutate parent id

    member this.MakeSorterModelFromIndexAndMod parent index modd =
        this.Mutate parent (this.MakeEncodingId parent index modd)

    member this.MakeSorterModelId parent index modd =
        if this.ranking.IsSome then (this.MakeSorterModelFromIndexAndMod parent index modd).Id
        else this.MakeEncodingId parent index modd

module SorterModelMutator =
    let getKind (mutator: sorterModelMutator) = mutator.Kind
    let getId (mutator: sorterModelMutator) = mutator.Id

    let makeMutantIdToParentIdMap (mutator: sorterModelMutator) (parents: sorterModel[]) count modd =
        parents |> Array.collect (fun parent ->
            Array.init count (fun index ->
                mutator.MakeSorterModelId parent (UMX.tag index) modd, parent.Id))
        |> Map.ofArray

    let makeMutantSorterModelFromIndexAndMod (mutator: sorterModelMutator) parent index modd =
        mutator.MakeSorterModelFromIndexAndMod parent index modd

    let makeMutantSorterModelFromId (mutator: sorterModelMutator) parent id =
        mutator.MakeSorterModelFromId parent id
