namespace Sortopia.Models.Sorting.Simple

open System
open FSharp.UMX
open Sortopia.Core
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple

[<RequireQualifiedAccess>]
type simpleSActivation =
    | Probability of float
    | MaxPaths of minPathCount: int<stagePathCount>

/// Generates a simple model and selects its initial Boolean suffix activators.
type simpleSorterModelSGen =
    private {
        modelGen: simpleSorterModelGen
        activation: simpleSActivation
        id: Guid<sorterModelGenId>
    }

    static member create (modelGen: simpleSorterModelGen) (activationProbability: float) =
        if obj.ReferenceEquals(modelGen, null) then nullArg "modelGen"
        if not (Double.IsFinite activationProbability) || activationProbability < 0.0 || activationProbability > 1.0 then invalidArg "activationProbability" "Activation probability must be finite and between 0 and 1."
        let id =
            [box "simpleSorterModelSGen"; box (SimpleSorterModelGen.getId modelGen)
             box (BitConverter.DoubleToInt64Bits(if activationProbability = 0.0 then 0.0 else activationProbability))]
            |> GuidUtils.guidFromObjs |> UMX.tag<sorterModelGenId>
        { modelGen = modelGen; activation = simpleSActivation.Probability activationProbability; id = id }

    static member createWithMinPathCount (modelGen: simpleSorterModelGen) (minimum: int<stagePathCount>) =
        if obj.ReferenceEquals(modelGen, null) then nullArg "modelGen"
        let width = SimpleSorterModelGen.getChannelCount modelGen
        simpleSorterModelS.validateMinPathCount width minimum
        // Preserve the original index sequence at the exact maximum.
        let id =
            [ yield box "simpleSorterModelSGen/maxPaths/v1"
              yield box (SimpleSorterModelGen.getId modelGen)
              if minimum <> Stage.getMaxPairPathCount width then yield box (int minimum) ]
            |> GuidUtils.guidFromObjs |> UMX.tag<sorterModelGenId>
        { modelGen = modelGen; activation = simpleSActivation.MaxPaths minimum; id = id }

    static member createWithMaxPaths (modelGen: simpleSorterModelGen) =
        if obj.ReferenceEquals(modelGen, null) then nullArg "modelGen"
        let maximum = Stage.getMaxPairPathCount (SimpleSorterModelGen.getChannelCount modelGen)
        simpleSorterModelSGen.createWithMinPathCount modelGen maximum

    member this.Prefix = SimpleSorterModelGen.getPrefix this.modelGen
    member this.ModelGen = this.modelGen
    member this.Activation = this.activation
    member this.ActivationProbability =
        match this.activation with
        | simpleSActivation.Probability probability -> probability
        | simpleSActivation.MaxPaths _ -> invalidOp "MaxPaths has no activation probability."
    member this.Id = this.id
    member this.ChannelCount = SimpleSorterModelGen.getChannelCount this.ModelGen
    /// Maximum CE capacity; the generated sorter's actual length depends on its activators.
    member this.CeLength = SimpleSorterModelGen.getCeLength this.ModelGen

    member private this.RngFactory =
        match this.ModelGen with
        | SmmMsceRandGen g -> g.RngFactory
        | SmmMssiRandGen g -> g.RngFactory
        | SmmMsrsRandGen g -> g.RngFactory
        | SmmMsuf4RandGen g -> g.RngFactory
        | SmmMsuf6RandGen g -> g.RngFactory
        | SmmMsufKRandGen g -> g.RngFactory

    member this.MakeSorterModelId (index: int<sortingGenIndex>) : Guid<sorterModelId> =
        CommonGen.makeSorterModelId this.Id index

    member this.MakeSorterModelFromId (id: Guid<sorterModelId>) =
        let model = SimpleSorterModelGen.makeSorterModelFromId id this.ModelGen
        match this.activation with
        | simpleSActivation.MaxPaths minimum -> simpleSorterModelS.createWithMinPathCount model minimum
        | simpleSActivation.Probability probability ->
            let seed = [box "activators"; box id] |> GuidUtils.guidFromObjs
            let rng = this.RngFactory.Create seed
            let activators = Array.init (SimpleSorterModel.getLength model) (fun _ -> float (rng.NextUInt()) / 4294967296.0 < probability)
            simpleSorterModelS.create model activators

    member this.MakeSorterModelFromIndex (index: int<sortingGenIndex>) =
        this.MakeSorterModelFromId (this.MakeSorterModelId index)
