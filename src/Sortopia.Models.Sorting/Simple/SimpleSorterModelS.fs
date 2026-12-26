namespace Sortopia.Models.Sorting.Simple

open FSharp.UMX
open Sortopia.Sorting
open Sortopia.Sorting.Networks

/// A simple model paired with one boolean activator per underlying array entry.
/// Only entries with true activators contribute to the sorter.
[<NoComparison>]
type simpleSorterModelS =
    private {
        model: simpleSorterModel
        activators: bool[]
        minPathCount: int<stagePathCount> option
    }

    static member create (model: simpleSorterModel) (activators: bool[]) : simpleSorterModelS =
        if obj.ReferenceEquals(model, null) then nullArg "model"
        if isNull activators then nullArg "activators"
        let values = Array.copy activators
        let expectedLength = SimpleSorterModel.getLength model
        if values.Length <> expectedLength then
            invalidArg "activators" (sprintf "Expected %d activators for the model's underlying array, got %d." expectedLength values.Length)
        { model = model; activators = values; minPathCount = None }

    static member validateMinPathCount (channels: int<channelCount>) (minimum: int<stagePathCount>) =
        let maximum = Stage.getMaxPairPathCount channels
        if minimum < 0<stagePathCount> || minimum > maximum then
            invalidArg "MinPathCount" $"MinPathCount must be between 0 and {maximum} for {channels} channels."

    /// Compare suffix stages with the last active stage, starting at the end of the fixed prefix.
    /// With no prefix, the first suffix stage is active unconditionally.
    static member createWithMinPathCount (model: simpleSorterModel) (minimum: int<stagePathCount>) : simpleSorterModelS =
        if obj.ReferenceEquals(model, null) then nullArg "model"
        simpleSorterModelS.validateMinPathCount (SimpleSorterModel.getChannelCount model) minimum
        let prefix = SimpleSorterModel.prefixStages model |> Seq.tryLast
        let packed =
            match model with
            | MsufK m -> m.TryPathActivators(prefix, minimum)
            | _ -> ValueNone
        let activators =
            match packed with
            | ValueSome values -> values
            | ValueNone ->
                let values = Array.zeroCreate<bool> (SimpleSorterModel.getLength model)
                let mutable lastActive = prefix
                let mutable offset = 0
                for candidate in SimpleSorterModel.suffixStages model do
                    // MSCE has one activator per CE. All other models have one per stage.
                    let entries = match model with Msce _ -> int candidate.CeLength | _ -> 1
                    match lastActive with
                    | Some previous when Stage.getPathCount previous candidate < minimum -> ()
                    | _ ->
                        Array.fill values offset entries true
                        lastActive <- Some candidate
                    offset <- offset + entries
                values
        { model = model; activators = activators; minPathCount = Some minimum }

    static member createWithMaxPaths (model: simpleSorterModel) : simpleSorterModelS =
        if obj.ReferenceEquals(model, null) then nullArg "model"
        let maximum = Stage.getMaxPairPathCount (SimpleSorterModel.getChannelCount model)
        simpleSorterModelS.createWithMinPathCount model maximum

    member this.Prefix = SimpleSorterModel.getPrefix this.model
    member this.Model = this.model
    /// None means independent Boolean activators. Some means they are derived from the stages.
    member this.MinPathCount = this.minPathCount
    /// Return a copy so callers cannot invalidate the activator values.
    member this.Activators = Array.copy this.activators

    /// Filter model entries first, expand them in source order, then apply the CE limit.
    member private this.MakeSuffix (maxCeLength: int<ceLength> option) =
        let active entries =
            entries |> Array.indexed
            |> Array.choose (fun (index, entry) -> if this.activators.[index] then Some entry else None)
        let truncate ces = ModelPrefix.truncate maxCeLength ces
        match this.model with
        | Msce model -> model.CeCodes |> active |> Array.map Ce.fromIndex |> truncate
        | Mssi model -> model.Perm_Sis |> active |> Array.collect ModelPrefix.expandPermutation |> truncate
        | Msrs model -> model.Perm_Rss |> active |> Array.collect (fun entry -> Ce.fromPermSi entry.PermSi) |> truncate
        | Msuf4 model -> model.SelectedStages (fun i -> this.activators[i]) |> Array.concat |> truncate
        | Msuf6 model -> model.TwoOrbitUnfolder6s |> active |> Array.collect (fun entry -> Ce.fromPermSi entry.MakePerm_Si) |> truncate
        | MsufK model -> model.SelectedSuffix(this.activators, maxCeLength)

    member this.MakeSorter (maxCeLength: int<ceLength> option) : sorter =
        let suffix = this.MakeSuffix maxCeLength
        ModelPrefix.materialize (SimpleSorterModel.getId this.model)
            (SimpleSorterModel.getChannelCount this.model) this.Prefix suffix

module SimpleSorterModelS =
    let getPrefix (model: simpleSorterModelS) = model.Prefix

    let getId (model: simpleSorterModelS) = SimpleSorterModel.getId model.Model

    let getChannelCount (model: simpleSorterModelS) = SimpleSorterModel.getChannelCount model.Model

    let getCeLength (model: simpleSorterModelS) : int<ceLength> =
        let activeCount = model.Activators |> Array.filter id |> Array.length
        match model.Model with
        | Msce _ -> UMX.tag activeCount
        | _ -> UMX.tag (activeCount * int (getChannelCount model) / 2)

    let getStageLength (model: simpleSorterModelS) : int<stageLength> =
        let activeCount = model.Activators |> Array.filter id |> Array.length
        match model.Model with
        | Msce _ -> UMX.tag (2 * activeCount / int (getChannelCount model))
        | _ -> UMX.tag activeCount

    let makeSorter (maxCeLength: int<ceLength> option) (model: simpleSorterModelS) : sorter =
        model.MakeSorter maxCeLength
