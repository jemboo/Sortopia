namespace Sortopia.Models.Sorting.Simple

open System
open FSharp.UMX
open Sortopia.Core

open Sortopia.Sorting
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple.Ce
open Sortopia.Models.Sorting.Simple.Rs
open Sortopia.Models.Sorting.Simple.Si
open Sortopia.Models.Sorting.Simple.Uf4
open Sortopia.Models.Sorting.Simple.Uf6
open Sortopia.Models.Sorting.Simple.UfK


type sorterEncodingModel =
     | Msce of msce
     | Mssi of mssi
     | Msrs of msrs
     | Msuf4 of msuf4
     | Msuf6 of msuf6
     | MsufK of msuf_k


module SorterEncodingModel =

    let getKind (encoding: sorterEncodingModel) =
        match encoding with
        | Msce _ -> sorterEncoding.Msce
        | Mssi _ -> sorterEncoding.Mssi
        | Msrs _ -> sorterEncoding.Msrs
        | Msuf4 _ -> sorterEncoding.Msuf4
        | Msuf6 _ -> sorterEncoding.Msuf6
        | MsufK _ -> sorterEncoding.MsufK

    /// Number of entries in the model's underlying array, before expanding to comparison elements.
    let getLength (model: sorterEncodingModel) : int =
        match model with
        | Msce model -> int model.CeLength
        | Mssi model -> int model.StageLength
        | Msrs model -> int model.StageLength
        | Msuf4 model -> int model.StageLength
        | Msuf6 model -> int model.StageLength
        | MsufK model -> int model.StageLength

    let getPrefix (model: sorterEncodingModel) : ce array =
        match model with
        | Msce model -> model.Prefix
        | Mssi model -> model.Prefix
        | Msrs model -> model.Prefix
        | Msuf4 model -> model.Prefix
        | Msuf6 model -> model.Prefix
        | MsufK model -> model.Prefix

    let getId (model: sorterEncodingModel) : Guid<sorterModelId> =
        match model with
        | Msce msce -> msce.Id
        | Mssi mssi -> mssi.Id
        | Msrs msrs -> msrs.Id
        | Msuf4 msuf4 -> msuf4.Id
        | Msuf6 msuf6 -> msuf6.Id
        | MsufK msufK -> msufK.Id

    let makeSorter (maxCeLength: int<ceLength> option) (model: sorterEncodingModel)  : sorter =
        match model with
        | Msce msce -> msce.MakeSorter(maxCeLength)
        | Mssi mssi -> mssi.MakeSorter(maxCeLength)
        | Msrs msrs -> msrs.MakeSorter(maxCeLength)
        | Msuf4 msuf4 -> msuf4.MakeSorter(maxCeLength)
        | Msuf6 msuf6 -> msuf6.MakeSorter(maxCeLength)
        | MsufK msufK -> msufK.MakeSorter(maxCeLength)

    let getChannelCount (model: sorterEncodingModel) : int<channelCount> =
        match model with
        | Msce msce -> msce.ChannelCount
        | Mssi mssi -> mssi.ChannelCount
        | Msrs msrs -> msrs.ChannelCount
        | Msuf4 msuf4 -> msuf4.ChannelCount
        | Msuf6 msuf6 -> msuf6.ChannelCount
        | MsufK msufK -> msufK.ChannelCount

    /// Group the fixed prefix in source order, independently of the suffix.
    let internal prefixStages (model: sorterEncodingModel) : stage seq =
        let prefix = getPrefix model
        if Array.isEmpty prefix then Seq.empty
        else stageSequence.createFromCes prefix (getChannelCount model)

    /// Preserve native suffix boundaries. Only MSCE needs to group a flat CE stream.
    let internal suffixStages (model: sorterEncodingModel) : stage seq =
        let width = getChannelCount model
        let makeStage ces = stage.create ces width
        let fromPermutation = ModelPrefix.expandPermutation >> makeStage
        match model with
        | Msce m -> stageSequence.createFromCes (m.CeCodes |> Seq.map Ce.fromIndex) width
        | Mssi m -> m.Perm_Sis |> Seq.map fromPermutation
        | Msrs m -> m.Perm_Rss |> Seq.map (fun p -> fromPermutation p.PermSi)
        | Msuf4 m -> m.SelectedStages (fun _ -> true) |> Seq.map makeStage
        | Msuf6 m -> m.TwoOrbitUnfolder6s |> Seq.map (fun p -> fromPermutation p.MakePerm_Si)
        | MsufK m -> m.SelectedStages (fun _ -> true) |> Seq.map makeStage

    /// Explicitly replace a fixed prefix, retaining the suffix and deriving a new model identity.
    /// Mutators never call this: their offspring inherit the original prefix unchanged.
    let withPrefix (prefix: ce array) (model: sorterEncodingModel) : sorterEncodingModel =
        let width = getChannelCount model
        let prefix = ModelPrefix.snapshot width prefix
        if prefix = getPrefix model then model else
        let id =
            seq {
                yield box "Sortopia.Models.Sorting/replacePrefix/v1"
                yield box (UMX.untag (getId model))
                yield! ModelPrefix.hashValues prefix
            } |> GuidUtils.guidFromObjs |> UMX.tag<sorterModelId>
        match model with
        | Msce m -> msce.create id width prefix m.CeCodes |> Msce
        | Mssi m -> mssi.create id width prefix m.Perm_Sis |> Mssi
        | Msrs m -> msrs.create id width prefix m.Perm_Rss |> Msrs
        | Msuf4 m -> m.WithPrefix(id, prefix) |> Msuf4
        | Msuf6 m -> msuf6.create id width prefix m.TwoOrbitUnfolder6s |> Msuf6
        | MsufK m -> m.WithPrefix(id, prefix) |> MsufK

    let getCeLength (model: sorterEncodingModel) : int<ceLength> =
        match model with
        | Msce msce -> msce.CeLength
        | Mssi mssi -> mssi.CeLength
        | Msrs msrs -> msrs.CeLength
        | Msuf4 msuf4 -> msuf4.CeLength
        | Msuf6 msuf6 -> msuf6.CeLength
        | MsufK msufK -> msufK.CeLength

    let getStageLength (model: sorterEncodingModel) : int<stageLength> =
        match model with
        | Msce msce -> msce.StageLength
        | Mssi mssi -> mssi.StageLength
        | Msrs msrs -> msrs.StageLength
        | Msuf4 msuf4 -> msuf4.StageLength
        | Msuf6 msuf6 -> msuf6.StageLength
        | MsufK msufK -> msufK.StageLength

    let internal orderedStages (order: int[] option) (model: sorterEncodingModel) =
        match order, model with
        | None, _ -> suffixStages model
        | Some indices, Msce m ->
            let codes = m.CeCodes
            stageSequence.createFromCes (indices |> Seq.map (fun i -> Ce.fromIndex codes[i])) m.ChannelCount
        | Some indices, _ ->
            let stages = suffixStages model |> Seq.toArray
            indices |> Seq.map (fun i -> stages[i])

    /// Compare against the last active stage, starting at the end of the fixed prefix.
    let internal pathMask minimum (order: int[] option) (model: sorterEncodingModel) =
        let prefix = prefixStages model |> Seq.tryLast
        let packed =
            match model, order with
            | MsufK m, None -> m.TryPathActivators(prefix, minimum)
            | _ -> ValueNone
        match packed with
        | ValueSome values -> values
        | ValueNone ->
            let values = Array.zeroCreate<bool> (getLength model)
            let mutable lastActive = prefix
            let mutable offset = 0
            for candidate in orderedStages order model do
                // MSCE has one activator per CE. All other models have one per stage.
                let entries = match model with Msce _ -> int candidate.CeLength | _ -> 1
                match lastActive with
                | Some previous when Stage.getPathCount previous candidate < minimum -> ()
                | _ ->
                    match order with
                    | None -> Array.fill values offset entries true
                    | Some indices ->
                        for i = offset to offset + entries - 1 do values[indices[i]] <- true
                    lastActive <- Some candidate
                offset <- offset + entries
            values

    let internal fullSuffix limit (model: sorterEncodingModel) =
        match model with
        | Msce m -> m.MakeSuffix limit
        | Mssi m -> m.MakeSuffix limit
        | Msrs m -> m.MakeSuffix limit
        | Msuf4 m -> m.MakeSuffix limit
        | Msuf6 m -> m.MakeSuffix limit
        | MsufK m -> m.MakeSuffix limit

    /// Rank indices address encoding units, never individual CEs inside a stage.
    /// Copy directly from the packed caches, including a partial final stage.
    let internal orderedSuffix (order: int[]) (limit: int<ceLength> option) (model: sorterEncodingModel) =
        let maximum = limit |> Option.map int |> Option.defaultValue Int32.MaxValue
        if maximum < 0 then invalidArg "limit" "Suffix CE limit must be nonnegative."
        let stages expand =
            seq { for i in order do yield! expand i } |> Seq.truncate maximum |> Seq.toArray
        let packed copy =
            let width = int (getChannelCount model) / 2
            let target = Array.zeroCreate<ce> (min maximum (width * order.Length))
            for offset in 0 .. width .. target.Length - 1 do
                copy (order[offset / width], target, offset, min width (target.Length - offset))
            target
        match model with
        | Msce m ->
            let codes = m.CeCodes
            Array.init (min order.Length maximum) (fun i -> Ce.fromIndex codes[order[i]])
        | Mssi m ->
            let entries = m.Perm_Sis
            stages (fun i -> ModelPrefix.expandPermutation entries[i])
        | Msrs m ->
            let entries = m.Perm_Rss
            stages (fun i -> Ce.fromPermSi entries[i].PermSi)
        | Msuf4 m -> packed m.CopyStage
        | Msuf6 m ->
            let entries = m.TwoOrbitUnfolder6s
            stages (fun i -> Ce.fromPermSi entries[i].MakePerm_Si)
        | MsufK m -> packed m.CopyStage

    /// Filter entries before expansion and truncation. The prefix never consumes the CE budget.
    let internal selectedSuffix (mask: bool[]) (maxCeLength: int<ceLength> option) (model: sorterEncodingModel) =
        let active entries =
            entries |> Array.indexed
            |> Array.choose (fun (index, entry) -> if mask.[index] then Some entry else None)
        let truncate ces = ModelPrefix.truncate maxCeLength ces
        match model with
        | Msce model -> model.CeCodes |> active |> Array.map Ce.fromIndex |> truncate
        | Mssi model -> model.Perm_Sis |> active |> Array.collect ModelPrefix.expandPermutation |> truncate
        | Msrs model -> model.Perm_Rss |> active |> Array.collect (fun entry -> Ce.fromPermSi entry.PermSi) |> truncate
        | Msuf4 model -> model.SelectedStages (fun i -> mask[i]) |> Array.concat |> truncate
        | Msuf6 model -> model.TwoOrbitUnfolder6s |> active |> Array.collect (fun entry -> Ce.fromPermSi entry.MakePerm_Si) |> truncate
        | MsufK model -> model.SelectedSuffix(mask, maxCeLength)
