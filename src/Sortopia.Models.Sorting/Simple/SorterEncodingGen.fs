namespace Sortopia.Models.Sorting.Simple

open FSharp.UMX
open Sortopia.Core
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Models.Sorting.Simple.Ce
open Sortopia.Models.Sorting.Simple.Rs
open Sortopia.Models.Sorting.Simple.Si
open Sortopia.Models.Sorting.Simple.Uf4
open Sortopia.Models.Sorting.Simple.Uf6
open Sortopia.Models.Sorting.Simple.UfK


type sorterEncodingGen =
     | SmmMsceRandGen of msceRandGen
     | SmmMssiRandGen of mssiRandGen
     | SmmMsrsRandGen of msrsRandGen
     | SmmMsuf4RandGen of msuf4RandGen
     | SmmMsuf6RandGen of msuf6RandGen
     | SmmMsufKRandGen of msufKRandGen


module SorterEncodingGen =

    let getKind (encoding: sorterEncodingGen) =
        match encoding with
        | SmmMsceRandGen _ -> sorterEncoding.Msce
        | SmmMssiRandGen _ -> sorterEncoding.Mssi
        | SmmMsrsRandGen _ -> sorterEncoding.Msrs
        | SmmMsuf4RandGen _ -> sorterEncoding.Msuf4
        | SmmMsuf6RandGen _ -> sorterEncoding.Msuf6
        | SmmMsufKRandGen _ -> sorterEncoding.MsufK

    let internal rngFactory (encoding: sorterEncodingGen) =
        match encoding with
        | SmmMsceRandGen value -> value.RngFactory
        | SmmMssiRandGen value -> value.RngFactory
        | SmmMsrsRandGen value -> value.RngFactory
        | SmmMsuf4RandGen value -> value.RngFactory
        | SmmMsuf6RandGen value -> value.RngFactory
        | SmmMsufKRandGen value -> value.RngFactory

    /// Convenience dispatch for equal probabilities; custom initialization lives in each model module.
    let makeUniform rngFactory channelCount prefix stageLength modelType excludeSelfCe =
        match modelType with
        | sorterEncoding.Msce -> MsceRandGen.create rngFactory channelCount prefix stageLength excludeSelfCe |> SmmMsceRandGen
        | sorterEncoding.Mssi -> MssiRandGen.create rngFactory channelCount prefix stageLength |> SmmMssiRandGen
        | sorterEncoding.Msrs -> MsrsRandGen.createUniform rngFactory channelCount prefix stageLength |> SmmMsrsRandGen
        | sorterEncoding.Msuf4 -> Msuf4RandGen.createUniform rngFactory channelCount prefix stageLength |> SmmMsuf4RandGen
        | sorterEncoding.Msuf6 -> Msuf6RandGen.createUniform rngFactory channelCount prefix stageLength |> SmmMsuf6RandGen
        | sorterEncoding.MsufK -> MsufKRandGen.createUniform rngFactory channelCount prefix stageLength |> SmmMsufKRandGen

    let getPrefix (model: sorterEncodingGen) : ce array =
        match model with
        | SmmMsceRandGen model -> model.Prefix
        | SmmMssiRandGen model -> model.Prefix
        | SmmMsrsRandGen model -> model.Prefix
        | SmmMsuf4RandGen model -> model.Prefix
        | SmmMsuf6RandGen model -> model.Prefix
        | SmmMsufKRandGen model -> model.Prefix

    let getId (model:sorterEncodingGen) : Guid<sorterModelGenId> =
        match model with
        | SmmMsceRandGen msce -> msce.Id
        | SmmMssiRandGen mssi -> mssi.Id
        | SmmMsrsRandGen msrs -> msrs.Id
        | SmmMsuf4RandGen msuf4 -> msuf4.Id
        | SmmMsuf6RandGen msuf6 -> msuf6.Id
        | SmmMsufKRandGen msufK -> msufK.Id


    let getChannelCount (model: sorterEncodingGen) : int<channelCount> =
        match model with
        | SmmMsceRandGen msce -> msce.ChannelCount
        | SmmMssiRandGen mssi -> mssi.ChannelCount
        | SmmMsrsRandGen msrs -> msrs.ChannelCount
        | SmmMsuf4RandGen msuf4 -> msuf4.ChannelCount
        | SmmMsuf6RandGen msuf6 -> msuf6.ChannelCount
        | SmmMsufKRandGen msufK -> msufK.ChannelCount


    let getCeLength (model: sorterEncodingGen) : int<ceLength> =
        match model with
        | SmmMsceRandGen msce -> msce.CeLength
        | SmmMssiRandGen mssi -> mssi.CeLength
        | SmmMsrsRandGen msrs -> msrs.CeLength
        | SmmMsuf4RandGen msuf4 -> msuf4.CeLength
        | SmmMsuf6RandGen msuf6 -> msuf6.CeLength
        | SmmMsufKRandGen msufK -> msufK.CeLength


    let makeSorterModelFromIndex (index: int<sortingGenIndex>)  (model: sorterEncodingGen) : sorterEncodingModel =
        match model with
        | SmmMsceRandGen msce -> msce.MakeSorterModelFromIndex index |> sorterEncodingModel.Msce
        | SmmMssiRandGen mssi -> mssi.MakeSorterModelFromIndex index |> sorterEncodingModel.Mssi
        | SmmMsrsRandGen msrs -> msrs.MakeSorterModelFromIndex index |> sorterEncodingModel.Msrs
        | SmmMsuf4RandGen msuf4 -> msuf4.MakeSorterModelFromIndex index |> sorterEncodingModel.Msuf4
        | SmmMsuf6RandGen msuf6 -> msuf6.MakeSorterModelFromIndex index |> sorterEncodingModel.Msuf6
        | SmmMsufKRandGen msufK -> msufK.MakeSorterModelFromIndex index |> sorterEncodingModel.MsufK


    let makeSorterModelFromId (id: Guid<sorterModelId>) (model: sorterEncodingGen) : sorterEncodingModel =
        match model with
        | SmmMsceRandGen msce -> msce.MakeSorterModelFromId id |> sorterEncodingModel.Msce
        | SmmMssiRandGen mssi -> mssi.MakeSorterModelFromId id |> sorterEncodingModel.Mssi
        | SmmMsrsRandGen msrs -> msrs.MakeSorterModelFromId id |> sorterEncodingModel.Msrs
        | SmmMsuf4RandGen msuf4 -> msuf4.MakeSorterModelFromId id |> sorterEncodingModel.Msuf4
        | SmmMsuf6RandGen msuf6 -> msuf6.MakeSorterModelFromId id |> sorterEncodingModel.Msuf6
        | SmmMsufKRandGen msufK -> msufK.MakeSorterModelFromId id |> sorterEncodingModel.MsufK


    let makeSorterModelsFromIndexSpan (firstIndex:int<sorterCount>)
                       (count: int<sorterCount>)
                       (model: sorterEncodingGen) : sorterEncodingModel[] =
        [| for i in 0 .. %count - 1 ->
                makeSorterModelFromIndex
                        ((%firstIndex + i) |> UMX.tag<sortingGenIndex>)
                        model
        |]


    let makeSorterModelsFromIds (ids:Guid<sorterModelId> seq)
                       (model: sorterEncodingGen) : sorterEncodingModel[] =
        [| for id in ids -> makeSorterModelFromId id model |]
