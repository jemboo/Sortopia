namespace Sortopia.Models.Sorting

open System
open FSharp.UMX
open Sortopia.Core
open Sortopia.Sorting
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting.Simple

[<RequireQualifiedAccess; NoComparison>]
type sorterActivation =
    | AllActive
    | BoundedInteger of aMax: int * activators: int[]
    | IndependentBoolean of activators: bool[]
    | PathThreshold of minPathCount: int<stagePathCount>

    member this.Kind =
        match this with
        | AllActive -> activationKind.AllActive
        | BoundedInteger _ -> activationKind.BoundedInteger
        | IndependentBoolean _ -> activationKind.IndependentBoolean
        | PathThreshold _ -> activationKind.PathThreshold

    member internal this.Snapshot() =
        match this with
        | BoundedInteger (maximum, values) -> BoundedInteger (maximum, Array.copy values)
        | IndependentBoolean values -> IndependentBoolean (Array.copy values)
        | _ -> this

/// One unsigned rank per suffix unit, in encoding order. The fixed prefix is outside the ranker.
[<NoComparison>]
type rankedSorterModel =
    private {
        encoding: sorterEncodingModel
        ranker: uint64[]
        id: Guid<sorterModelId>
    }

    /// Floor(i * UInt64.MaxValue / (count - 1)), without overflow or rounding to double.
    static member initialRanks count =
        if count < 0 then invalidArg "count" "A rank count cannot be negative."
        let d = uint64 (max 1 (count - 1))
        let step, remainder = UInt64.MaxValue / d, UInt64.MaxValue % d
        Array.init count (fun i -> uint64 i * step + (uint64 i * remainder) / d)

    static member create (encoding: sorterEncodingModel) (ranker: uint64[]) =
        if obj.ReferenceEquals(encoding, null) then nullArg "encoding"
        if isNull ranker then nullArg "ranker"
        let length = SorterEncodingModel.getLength encoding
        if ranker.Length <> length then
            invalidArg "ranker" $"Expected one rank for each of the {length} encoding units, got {ranker.Length}."
        let ranks = Array.copy ranker
        let id =
            seq {
                yield box "rankedSorterModel/v1"
                yield box (SorterEncodingModel.getId encoding)
                yield box ranks.Length
                for rank in ranks do yield box (int64 rank)
            } |> GuidUtils.guidFromObjs |> UMX.tag<sorterModelId>
        { encoding = encoding; ranker = ranks; id = id }

    member x.Encoding = x.encoding
    member x.Ranker = Array.copy x.ranker
    member internal x.Ranks = x.ranker
    member x.Id = x.id
    member x.Order =
        let indices = Array.init x.ranker.Length id
        Array.sortInPlaceWith (fun i j ->
            let c = compare x.ranker[i] x.ranker[j]
            if c = 0 then compare i j else c) indices
        indices
    member internal x.MakeSuffix limit = SorterEncodingModel.orderedSuffix x.Order limit x.encoding
    member x.MakeSorter limit =
        ModelPrefix.materialize x.id (SorterEncodingModel.getChannelCount x.encoding)
            (SorterEncodingModel.getPrefix x.encoding) (x.MakeSuffix limit)

/// The threshold is the durable state. Its derived mask is computed once per encoding, never mutated.
[<NoComparison>]
type sorterModel =
    private {
        encoding: sorterEncodingModel
        activation: sorterActivation
        ranking: rankedSorterModel option
        pathMask: bool[]
    }

    static member validateMinPathCount (channels: int<channelCount>) (minimum: int<stagePathCount>) =
        let maximum = Stage.getMaxPairPathCount channels
        if minimum < 0<stagePathCount> || minimum > maximum then
            invalidArg "MinPathCount" $"MinPathCount must be between 0 and {maximum} for {channels} channels."

    static member private build (encoding: sorterEncodingModel) (activation: sorterActivation) (ranking: rankedSorterModel option) =
        if obj.ReferenceEquals(encoding, null) then nullArg "encoding"
        if obj.ReferenceEquals(activation, null) then nullArg "activation"
        let checkLength (values: 'a[]) =
            if isNull values then nullArg "activators"
            let expected = SorterEncodingModel.getLength encoding
            if values.Length <> expected then
                invalidArg "activators" $"Expected {expected} activators for the encoding, got {values.Length}."
        let pathMask =
            match activation with
            | sorterActivation.AllActive -> Array.empty
            | sorterActivation.BoundedInteger (maximum, values) ->
                if maximum < 0 then invalidArg "aMax" "AMax must be nonnegative."
                checkLength values
                if Array.exists (fun v -> v < -maximum || v > maximum) values then
                    invalidArg "activators" "Activators must be within [-AMax, AMax]."
                Array.empty
            | sorterActivation.IndependentBoolean values ->
                checkLength values
                Array.empty
            | sorterActivation.PathThreshold minimum ->
                sorterModel.validateMinPathCount (SorterEncodingModel.getChannelCount encoding) minimum
                SorterEncodingModel.pathMask minimum (ranking |> Option.map _.Order) encoding
        { encoding = encoding; activation = activation.Snapshot(); pathMask = pathMask; ranking = ranking }

    static member create encoding activation = sorterModel.build encoding activation None
    static member createRanked encoding activation ranker =
        sorterModel.build encoding activation (Some (rankedSorterModel.create encoding ranker))
    static member withRanker (model: sorterModel) ranker = sorterModel.createRanked model.Encoding model.ActivationState ranker

    static member fromRanked (ranked: rankedSorterModel) =
        if obj.ReferenceEquals(ranked, null) then nullArg "ranked"
        sorterModel.build ranked.Encoding sorterActivation.AllActive (Some ranked)
    static member ranked encoding ranker = sorterModel.fromRanked (rankedSorterModel.create encoding ranker)
    static member allActive encoding = sorterModel.create encoding sorterActivation.AllActive
    static member bounded encoding maximum values =
        sorterModel.create encoding (sorterActivation.BoundedInteger (maximum, values))
    static member independent encoding flags =
        sorterModel.create encoding (sorterActivation.IndependentBoolean flags)
    static member createWithMinPathCount encoding minimum =
        sorterModel.create encoding (sorterActivation.PathThreshold minimum)
    static member createWithMaxPaths encoding =
        if obj.ReferenceEquals(encoding, null) then nullArg "encoding"
        sorterModel.createWithMinPathCount encoding (Stage.getMaxPairPathCount (SorterEncodingModel.getChannelCount encoding))

    member this.Encoding = this.encoding
    member this.Activation = this.activation.Snapshot()
    member internal this.ActivationState = this.activation
    member this.Ranking = this.ranking
    member this.Kind =
        let family = SorterEncodingModel.getKind this.encoding
        if this.ranking.IsSome then SorterModelKind.ranked family this.activation.Kind else SorterModelKind.create family this.activation.Kind
    member this.Id =
        match this.ranking with
        | Some ranked -> ranked.Id
        | None -> SorterEncodingModel.getId this.encoding
    member this.Prefix = SorterEncodingModel.getPrefix this.encoding
    member this.ChannelCount = SorterEncodingModel.getChannelCount this.encoding
    member this.MinPathCount =
        match this.activation with
        | sorterActivation.PathThreshold minimum -> Some minimum
        | _ -> None

    /// Returns an independent array, including inactive entries that may reactivate in a descendant.
    member this.ActiveMask =
        match this.activation with
        | sorterActivation.AllActive -> Array.create (SorterEncodingModel.getLength this.encoding) true
        | sorterActivation.BoundedInteger (_, values) -> Array.map (fun v -> v > 0) values
        | sorterActivation.IndependentBoolean values -> Array.copy values
        | sorterActivation.PathThreshold _ -> Array.copy this.pathMask

    member internal this.ActiveCount =
        let count predicate values = Array.sumBy (fun v -> if predicate v then 1 else 0) values
        match this.activation with
        | sorterActivation.AllActive -> SorterEncodingModel.getLength this.encoding
        | sorterActivation.BoundedInteger (_, values) -> count (fun v -> v > 0) values
        | sorterActivation.IndependentBoolean values -> count id values
        | sorterActivation.PathThreshold _ -> count id this.pathMask

    member private this.MakeSuffix (limit: int<ceLength> option) =
        match this.ranking, this.activation with
        | Some ranked, sorterActivation.AllActive -> ranked.MakeSuffix limit
        | Some ranked, _ ->
            let mask = this.ActiveMask
            let order = ranked.Order |> Array.filter (fun i -> mask[i])
            SorterEncodingModel.orderedSuffix order limit this.encoding
        | None, sorterActivation.AllActive -> SorterEncodingModel.fullSuffix limit this.encoding
        | None, sorterActivation.BoundedInteger _ -> SorterEncodingModel.selectedSuffix this.ActiveMask limit this.encoding
        | None, sorterActivation.IndependentBoolean mask -> SorterEncodingModel.selectedSuffix mask limit this.encoding
        | None, sorterActivation.PathThreshold _ -> SorterEncodingModel.selectedSuffix this.pathMask limit this.encoding

    member this.MakeSorter limit =
        ModelPrefix.materialize this.Id this.ChannelCount this.Prefix (this.MakeSuffix limit)

    /// Prepared inputs already include the prefix. Keep the complete sorter's identity
    /// without allocating a combined CE array just to strip the prefix off again.
    member this.MakeEvaluationSuffix limit =
        let suffix = this.MakeSuffix limit
        let id = ModelPrefix.materializedId this.Id this.ChannelCount this.Prefix suffix
        sorter.create id this.ChannelCount suffix

module SorterModel =
    let getKind (model: sorterModel) = model.Kind
    let getPrefix (model: sorterModel) = model.Prefix
    let getChannelCount (model: sorterModel) = model.ChannelCount
    let getId (model: sorterModel) = model.Id

    let getStageLength (model: sorterModel) : int<stageLength> =
        match model.ActivationState, model.Encoding with
        | sorterActivation.AllActive, encoding -> SorterEncodingModel.getStageLength encoding
        | _, Msce _ -> UMX.tag (2 * model.ActiveCount / int model.ChannelCount)
        | _ -> UMX.tag model.ActiveCount

    let getCeLength (model: sorterModel) : int<ceLength> =
        match model.ActivationState, model.Encoding with
        | sorterActivation.AllActive, encoding -> SorterEncodingModel.getCeLength encoding
        | _, Msce _ -> UMX.tag model.ActiveCount
        | _ -> UMX.tag (model.ActiveCount * int model.ChannelCount / 2)

    let makeSorter (model: sorterModel) maxCeCount = model.MakeSorter maxCeCount

    let withPrefix prefix (model: sorterModel) =
        let encoding = SorterEncodingModel.withPrefix prefix model.Encoding
        if obj.ReferenceEquals(encoding, model.Encoding) then model
        else
            match model.Ranking with
            | Some ranked -> sorterModel.createRanked encoding model.ActivationState ranked.Ranks
            | None -> sorterModel.create encoding model.ActivationState

    let requireAllActive (model: sorterModel) =
        match model.ActivationState with
        | sorterActivation.AllActive when model.Ranking.IsNone -> model.Encoding
        | _ -> invalidArg "model" "Expected an all-active sorter model."
