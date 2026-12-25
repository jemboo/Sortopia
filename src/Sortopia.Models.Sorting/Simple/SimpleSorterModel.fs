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


type simpleSorterModel =
     | Msce of msce
     | Mssi of mssi
     | Msrs of msrs
     | Msuf4 of msuf4
     | Msuf6 of msuf6
     | MsufK of msuf_k


module SimpleSorterModel =

    /// Number of entries in the model's underlying array, before expanding to comparison elements.
    let getLength (model: simpleSorterModel) : int =
        match model with
        | Msce model -> int model.CeLength
        | Mssi model -> int model.StageLength
        | Msrs model -> int model.StageLength
        | Msuf4 model -> int model.StageLength
        | Msuf6 model -> int model.StageLength
        | MsufK model -> int model.StageLength

    let getPrefix (model: simpleSorterModel) : ce array =
        match model with
        | Msce model -> model.Prefix
        | Mssi model -> model.Prefix
        | Msrs model -> model.Prefix
        | Msuf4 model -> model.Prefix
        | Msuf6 model -> model.Prefix
        | MsufK model -> model.Prefix

    let getId (model: simpleSorterModel) : Guid<sorterModelId> =
        match model with
        | Msce msce -> msce.Id
        | Mssi mssi -> mssi.Id
        | Msrs msrs -> msrs.Id
        | Msuf4 msuf4 -> msuf4.Id
        | Msuf6 msuf6 -> msuf6.Id
        | MsufK msufK -> msufK.Id

    let makeSorter (maxCeLength: int<ceLength> option) (model: simpleSorterModel)  : sorter =
        match model with
        | Msce msce -> msce.MakeSorter(maxCeLength)
        | Mssi mssi -> mssi.MakeSorter(maxCeLength)
        | Msrs msrs -> msrs.MakeSorter(maxCeLength)
        | Msuf4 msuf4 -> msuf4.MakeSorter(maxCeLength)
        | Msuf6 msuf6 -> msuf6.MakeSorter(maxCeLength)
        | MsufK msufK -> msufK.MakeSorter(maxCeLength)

    let getChannelCount (model: simpleSorterModel) : int<channelCount> =
        match model with
        | Msce msce -> msce.ChannelCount
        | Mssi mssi -> mssi.ChannelCount
        | Msrs msrs -> msrs.ChannelCount
        | Msuf4 msuf4 -> msuf4.ChannelCount
        | Msuf6 msuf6 -> msuf6.ChannelCount
        | MsufK msufK -> msufK.ChannelCount

    /// Group the fixed prefix in source order, independently of the suffix.
    let internal prefixStages (model: simpleSorterModel) : stage seq =
        let prefix = getPrefix model
        if Array.isEmpty prefix then Seq.empty
        else stageSequence.createFromCes prefix (getChannelCount model)

    /// Preserve native suffix boundaries. Only MSCE needs to group a flat CE stream.
    let internal suffixStages (model: simpleSorterModel) : stage seq =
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
    let withPrefix (prefix: ce array) (model: simpleSorterModel) : simpleSorterModel =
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

    let getCeLength (model: simpleSorterModel) : int<ceLength> =
        match model with
        | Msce msce -> msce.CeLength
        | Mssi mssi -> mssi.CeLength
        | Msrs msrs -> msrs.CeLength
        | Msuf4 msuf4 -> msuf4.CeLength
        | Msuf6 msuf6 -> msuf6.CeLength
        | MsufK msufK -> msufK.CeLength

    let getStageLength (model: simpleSorterModel) : int<stageLength> =
        match model with
        | Msce msce -> msce.StageLength
        | Mssi mssi -> mssi.StageLength
        | Msrs msrs -> msrs.StageLength
        | Msuf4 msuf4 -> msuf4.StageLength
        | Msuf6 msuf6 -> msuf6.StageLength
        | MsufK msufK -> msufK.StageLength
