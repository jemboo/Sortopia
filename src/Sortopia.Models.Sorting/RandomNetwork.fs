namespace Sortopia.Models.Sorting

open System
open FSharp.UMX
open Sortopia.Core
open Sortopia.Sorting
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting.Simple
open Sortopia.Models.Sorting.Simple.Ce

/// Generator adapter that retains each generated stage and handles odd-width involutions.
module RandomNetwork =
    let private powerOfTwo n = n > 0 && (n &&& (n - 1)) = 0

    let supportsWidth kind width =
        match kind with
        | "msce" | "mssi" -> width >= 2
        | "msrs" -> width >= 4 && width % 2 = 0
        | "msuf_k" -> SorterEncoding.supportsChannelCount width sorterEncoding.MsufK
        | "msuf4" -> width >= 4 && powerOfTwo width
        | "msuf6" -> width >= 12 && width % 3 = 0 && powerOfTwo (width / 3)
        | _ -> false

    /// Size is CE count for msce, stage count otherwise. A supplied ID permits exact replay.
    let generateModel (kind: string) (width: int) (size: int) (id: Guid) =
        if not (supportsWidth kind width) then invalidArg "width" "Channel count is not supported by the selected generator."
        if size < 1 then invalidArg "size" "Count must be positive."
        let channels = UMX.tag<channelCount> width
        let modelId = UMX.tag<sorterModelId> id
        if kind = "msce" then
            let gen = msceRandGen.create rngFactory.SmxFactory channels [||] (UMX.tag true) (UMX.tag size)
            sorterEncodingModel.Msce (gen.MakeSorterModelFromId modelId)
        else
            let modelType =
                match kind with
                | "mssi" -> sorterEncoding.Mssi
                | "msrs" -> sorterEncoding.Msrs
                | "msuf4" -> sorterEncoding.Msuf4
                | "msuf_k" -> sorterEncoding.MsufK
                | _ -> sorterEncoding.Msuf6
            let generator = SorterEncodingGen.makeUniform rngFactory.SmxFactory channels [||] (UMX.tag size) modelType (UMX.tag true)
            SorterEncodingGen.makeSorterModelFromId modelId generator

    /// Include the fixed prefix while retaining the suffix's native stage boundaries.
    let toStages (model: sorterEncodingModel) =
        let channels = SorterEncodingModel.getChannelCount model
        let stages = Seq.append (SorterEncodingModel.prefixStages model) (SorterEncodingModel.suffixStages model)
        stageSequence.createFromStages (Seq.toArray stages) channels

    /// Include inactive units in execution order for annotated network diagrams.
    let modelStages (model: sorterModel) =
        let order = model.Ranking |> Option.map _.Order
        let stages = Seq.append (SorterEncodingModel.prefixStages model.Encoding) (SorterEncodingModel.orderedStages order model.Encoding)
        stageSequence.createFromStages (Seq.toArray stages) model.ChannelCount

    let generate kind width size id = generateModel kind width size id |> toStages

    /// Use each model family's native mutation, preserving the number of CEs or stages.
    let createMutator (model: sorterEncodingModel) (rate: float) =
        if not (rate > 0.0 && rate <= 1.0) then invalidArg "rate" "Mutation rate must be in (0, 1]."
        let rng = rngFactory.SmxFactory
        let width = SorterEncodingModel.getChannelCount model
        let excludeSelf = UMX.tag<excludeSelfCe> true
        let modification = UMX.tag<modificationRate> rate
        match model with
        | sorterEncodingModel.Msce _ ->
            SorterEncodingMutator.getMsceModelMutator rng excludeSelf modification (UMX.tag 1.) (UMX.tag 0.) (UMX.tag 0.) mutatorVariant.V1
        | sorterEncodingModel.Mssi _ ->
            SorterEncodingMutator.getMssiModelMutator rng excludeSelf modification (UMX.tag 1.) (UMX.tag 1.) mutatorVariant.V1
        | sorterEncodingModel.Msrs _ ->
            SorterEncodingMutator.getMsrsModelMutator rng excludeSelf modification (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) mutatorVariant.V1
        | sorterEncodingModel.Msuf4 _ ->
            SorterEncodingMutator.getMsuf4ModelMutator width rng excludeSelf (UMX.tag rate) modification (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) mutatorVariant.V2
        | sorterEncodingModel.MsufK _ ->
            SorterEncodingMutator.getMsufKModelMutator rng (UMX.tag rate) modification
                (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) mutatorVariant.V2
        | sorterEncodingModel.Msuf6 _ ->
            SorterEncodingMutator.getMsuf6ModelMutator width rng excludeSelf (UMX.tag rate) modification (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) mutatorVariant.V1
