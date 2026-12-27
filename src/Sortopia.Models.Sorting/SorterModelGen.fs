namespace Sortopia.Models.Sorting

open System
open FSharp.UMX
open Sortopia.Core
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting.Simple

[<RequireQualifiedAccess>]
type activationGenerator =
    | AllActive
    | BoundedInteger of aMax: int * initial: int
    | IndependentBoolean of probability: float
    | PathThreshold of minPathCount: int<stagePathCount>

    member this.Kind =
        match this with
        | AllActive -> activationKind.AllActive
        | BoundedInteger _ -> activationKind.BoundedInteger
        | IndependentBoolean _ -> activationKind.IndependentBoolean
        | PathThreshold _ -> activationKind.PathThreshold

type sorterModelGen =
    private {
        encoding: sorterEncodingGen
        activation: activationGenerator
        rankedOrder: bool
        id: Guid<sorterModelGenId>
    }

    static member create (encoding: sorterEncodingGen) (activation: activationGenerator) =
        if obj.ReferenceEquals(encoding, null) then nullArg "encoding"
        if obj.ReferenceEquals(activation, null) then nullArg "activation"
        let encodingId = SorterEncodingGen.getId encoding
        // These identity strings are part of the random stream for existing runs.
        let derive parts = GuidUtils.guidFromObjs parts |> UMX.tag<sorterModelGenId>
        let id =
            match activation with
            | activationGenerator.AllActive -> encodingId
            | activationGenerator.BoundedInteger (maximum, initial) ->
                if maximum < 0 then invalidArg "aMax" "AMax must be nonnegative."
                if initial < -maximum || initial > maximum then invalidArg "aInitial" "AInitial must be within [-AMax, AMax]."
                derive [box "simpleSorterModelRGen"; box encodingId; box maximum; box initial]
            | activationGenerator.IndependentBoolean probability ->
                if not (Double.IsFinite probability) || probability < 0.0 || probability > 1.0 then
                    invalidArg "activationProbability" "Activation probability must be finite and between 0 and 1."
                let bits = BitConverter.DoubleToInt64Bits(if probability = 0.0 then 0.0 else probability)
                derive [box "simpleSorterModelSGen"; box encodingId; box bits]
            | activationGenerator.PathThreshold minimum ->
                let width = SorterEncodingGen.getChannelCount encoding
                sorterModel.validateMinPathCount width minimum
                derive [ yield box "simpleSorterModelSGen/maxPaths/v1"
                         yield box encodingId
                         if minimum <> Stage.getMaxPairPathCount width then yield box (int minimum) ]
        { encoding = encoding; activation = activation; rankedOrder = false; id = id }

    static member createRanked encoding activation =
        let generator = sorterModelGen.create encoding activation
        let id = GuidUtils.guidFromObjs [box "rankedSorterModelGen/v1"; box generator.Id] |> UMX.tag<sorterModelGenId>
        { generator with rankedOrder = true; id = id }

    static member ranked encoding = sorterModelGen.createRanked encoding activationGenerator.AllActive
    static member allActive encoding = sorterModelGen.create encoding activationGenerator.AllActive
    static member bounded encoding maximum initial =
        sorterModelGen.create encoding (activationGenerator.BoundedInteger (maximum, initial))
    static member independent encoding probability =
        sorterModelGen.create encoding (activationGenerator.IndependentBoolean probability)
    static member createWithMinPathCount encoding minimum =
        sorterModelGen.create encoding (activationGenerator.PathThreshold minimum)
    static member createWithMaxPaths encoding =
        if obj.ReferenceEquals(encoding, null) then nullArg "encoding"
        sorterModelGen.createWithMinPathCount encoding (Stage.getMaxPairPathCount (SorterEncodingGen.getChannelCount encoding))

    member this.Encoding = this.encoding
    member this.Activation = this.activation
    member this.Kind =
        let family = SorterEncodingGen.getKind this.encoding
        if this.rankedOrder then SorterModelKind.ranked family this.activation.Kind else SorterModelKind.create family this.activation.Kind
    member this.Id = this.id
    member this.Prefix = SorterEncodingGen.getPrefix this.encoding
    member this.ChannelCount = SorterEncodingGen.getChannelCount this.encoding
    /// Upper bound before activation.
    member this.CeLength = SorterEncodingGen.getCeLength this.encoding

    member this.MakeEncodingId index = CommonGen.makeSorterModelId this.Id index

    /// The encoding ID seeds generation. The final ranked identity also includes all rank values.
    member this.MakeSorterModelFromId (id: Guid<sorterModelId>) =
        let model = SorterEncodingGen.makeSorterModelFromId id this.encoding
        let length = SorterEncodingModel.getLength model
        let activation =
            match this.activation with
            | activationGenerator.AllActive -> sorterActivation.AllActive
            | activationGenerator.BoundedInteger (maximum, initial) ->
                sorterActivation.BoundedInteger (maximum, Array.create length initial)
            | activationGenerator.PathThreshold minimum -> sorterActivation.PathThreshold minimum
            | activationGenerator.IndependentBoolean probability ->
                let seed = [box "activators"; box id] |> GuidUtils.guidFromObjs
                let rng = (SorterEncodingGen.rngFactory this.encoding).Create seed
                let flags = Array.init length (fun _ -> float (rng.NextUInt()) / 4294967296.0 < probability)
                sorterActivation.IndependentBoolean flags
        if this.rankedOrder then sorterModel.createRanked model activation (rankedSorterModel.initialRanks length)
        else sorterModel.create model activation

    member this.MakeSorterModelFromIndex index =
        this.MakeSorterModelFromId (this.MakeEncodingId index)

    member this.MakeSorterModelId index =
        if this.rankedOrder then (this.MakeSorterModelFromIndex index).Id else this.MakeEncodingId index

module SorterModelGen =
    let getKind (model: sorterModelGen) = model.Kind
    let getPrefix (model: sorterModelGen) = model.Prefix
    let getId (model: sorterModelGen) = model.Id
    let getChannelCount (model: sorterModelGen) = model.ChannelCount
    let getCeLength (model: sorterModelGen) = model.CeLength
    let makeSorterModelFromIndex index (model: sorterModelGen) = model.MakeSorterModelFromIndex index
    let makeSorterModelFromId id (model: sorterModelGen) = model.MakeSorterModelFromId id

    let makeSorterModelsFromIndexSpan (firstIndex: int<sorterCount>) (count: int<sorterCount>) (model: sorterModelGen) =
        Array.init (int count) (fun i -> model.MakeSorterModelFromIndex (UMX.tag (int firstIndex + i)))

    let makeSorterModelsFromIds ids (model: sorterModelGen) = Array.map model.MakeSorterModelFromId ids

    let makeSorterModelSetFromIndexSpan
                           (id: Guid<sorterModelSetId>)
                           (firstIndex:int<sorterCount>)
                           (count: int<sorterCount>)
                           (modelGen: sorterModelGen)
                           : sorterModelSet =
        let sorterModels = makeSorterModelsFromIndexSpan firstIndex count modelGen
        sorterModelSet.create id sorterModels (modelGen |> getCeLength)


    let makeSorterModelSetFromIds
                           (id: Guid<sorterModelSetId>)
                           (modelIds: Guid<sorterModelId> [])
                           (modelGen: sorterModelGen)
                           : sorterModelSet =
        let sorterModels = makeSorterModelsFromIds modelIds modelGen
        sorterModelSet.create id sorterModels (modelGen |> getCeLength)
