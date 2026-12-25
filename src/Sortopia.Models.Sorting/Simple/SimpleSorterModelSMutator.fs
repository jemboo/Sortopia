namespace Sortopia.Models.Sorting.Simple

open System
open FSharp.UMX
open Sortopia.Core
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Models.Sorting.Simple.Ce

/// Direct flips apply only to independent activators. Path-based models derive them from the child.
type simpleSorterModelSMutator =
    private {
        modelMutator: simpleSorterModelMutator
        activatorMutationRate: float
        minPathCount: int<stagePathCount> option
        id: Guid<sorterModelMutatorId>
    }

    static member create (modelMutator: simpleSorterModelMutator) (activatorMutationRate: float) =
        if obj.ReferenceEquals(modelMutator, null) then nullArg "modelMutator"
        if not (Double.IsFinite activatorMutationRate) || activatorMutationRate < 0.0 || activatorMutationRate > 1.0 then
            invalidArg "activatorMutationRate" "Activator mutation rate must be finite and between 0 and 1."
        let id =
            [box "simpleSorterModelSMutator"; box (SimpleSorterModelMutator.getId modelMutator)
             box (BitConverter.DoubleToInt64Bits(if activatorMutationRate = 0.0 then 0.0 else activatorMutationRate))]
            |> GuidUtils.guidFromObjs |> UMX.tag<sorterModelMutatorId>
        { modelMutator = modelMutator; activatorMutationRate = activatorMutationRate; minPathCount = None; id = id }

    static member private pathId modelMutator (minimum: int<stagePathCount>) =
        [box "simpleSorterModelSMutator/minPathCount/v1"; box (SimpleSorterModelMutator.getId modelMutator)
         box (int minimum)]
        |> GuidUtils.guidFromObjs |> UMX.tag<sorterModelMutatorId>

    /// Override the threshold for newly mutated stages only. Retained parents keep their own activation.
    static member createWithMinPathCount (modelMutator: simpleSorterModelMutator) (minimum: int<stagePathCount>) =
        if obj.ReferenceEquals(modelMutator, null) then nullArg "modelMutator"
        if minimum < 0<stagePathCount> then invalidArg "MinPathCount" "MinPathCount must be nonnegative."
        { modelMutator = modelMutator; activatorMutationRate = 0.0; minPathCount = Some minimum
          id = simpleSorterModelSMutator.pathId modelMutator minimum }

    member this.ModelMutator = this.modelMutator
    member this.ActivatorMutationRate = this.activatorMutationRate
    member this.MinPathCount = this.minPathCount
    member this.Id = this.id

    member private this.RngFactory =
        match this.ModelMutator with
        | SmmMsceRandMutate m -> m.RngFactory
        | SmmMssiRandMutate m -> m.RngFactory
        | SmmMsrsRandMutate m -> m.RngFactory
        | SmmMsuf4RandMutate m -> m.RngFactory
        | SmmMsuf6RandMutate m -> m.RngFactory
        | SmmMsufKRandMutate m -> m.RngFactory

    member internal this.MutatorIdFor (parent: simpleSorterModelS) =
        match this.minPathCount, parent.MinPathCount with
        // Legacy MaxPaths mutations derive the identity from the parent's threshold, ignoring the flip rate.
        | None, Some minimum -> simpleSorterModelSMutator.pathId this.ModelMutator minimum
        | _ -> this.Id

    member this.MakeSorterModelId (parent: simpleSorterModelS) index modd =
        CommonMutator.makeSorterModelId (SimpleSorterModelS.getId parent) (this.MutatorIdFor parent) index modd

    member private this.MutateIndependentActivators (parent: simpleSorterModelS) (id: Guid<sorterModelId>) =
        let model, activators =
            match this.ModelMutator, parent.Model with
            | SmmMsceRandMutate mutator, simpleSorterModel.Msce source ->
                // Carry activators through insertion/deletion with their entries. New entries start inactive.
                let rng = mutator.RngFactory.Create %id
                let newCode () = Ce.generateCeCode %mutator.ExcludeSelfCe (int source.ChannelCount) rng.NextIndex
                let entries =
                    Array.zip source.CeCodes parent.Activators
                    |> IndelRates.mutate mutator.IndelRates (fun () -> newCode (), false)
                        (fun (_, activator) -> newCode (), activator) rng.NextFloat
                let codes, values = Array.unzip entries
                msce.create id source.ChannelCount source.Prefix codes |> simpleSorterModel.Msce, values
            | _ ->
                SimpleSorterModelMutator.makeMutantSorterModelFromId this.ModelMutator parent.Model id,
                parent.Activators
        // Separate the activator stream from model mutation; reconstructing by ID remains deterministic.
        let seed = [box "activators"; box id] |> GuidUtils.guidFromObjs
        let rng = this.RngFactory.Create seed
        let values = activators |> Array.map (fun value ->
            if float (rng.NextUInt()) / 4294967296.0 < this.ActivatorMutationRate then not value else value)
        simpleSorterModelS.create model values

    member this.MakeSorterModelFromId (parent: simpleSorterModelS) (id: Guid<sorterModelId>) =
        match this.minPathCount |> Option.orElse parent.MinPathCount with
        | None -> this.MutateIndependentActivators parent id
        | Some minimum ->
            let child = SimpleSorterModelMutator.makeMutantSorterModelFromId this.ModelMutator parent.Model id
            simpleSorterModelS.createWithMinPathCount child minimum

    member this.MakeSorterModelFromIndexAndMod (parent: simpleSorterModelS) index modd =
        this.MakeSorterModelFromId parent (this.MakeSorterModelId parent index modd)
