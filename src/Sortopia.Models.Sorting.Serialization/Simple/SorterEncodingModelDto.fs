
namespace Sortopia.Models.Sorting.Serialization.Simple

open Sortopia.Models.Sorting.Simple
open Sortopia.Models.Sorting.Serialization.Simple.Ce
open Sortopia.Models.Sorting.Serialization.Simple.Rs
open Sortopia.Models.Sorting.Serialization.Simple.Si
open Sortopia.Models.Sorting.Serialization.Simple.Uf4
open Sortopia.Models.Sorting.Serialization.Simple.Uf6
open Sortopia.Models.Sorting.Serialization.Simple.UfK

type sorterEncodingModelDto =
    | Msce of msceDto
    | Mssi of mssiDto
    | Msrs of msrsDto
    | Msuf4 of msuf4Dto
    | Msuf6 of msuf6Dto
    | MsufK of msufKDto
    // Append only: the existing MessagePack union tags are persisted in checkpoints.
    | Msuf4Packed32 of packedMsuf4Dto
    | MsufKPacked20 of packedMsufK20Dto

module SorterEncodingModelDto =

    let fromDomain (ssm: sorterEncodingModel) : sorterEncodingModelDto =
        match ssm with
        | sorterEncodingModel.Msce msce -> Msce (MsceDto.fromDomain msce)
        | sorterEncodingModel.Mssi mssi -> Mssi (MssiDto.fromDomain mssi)
        | sorterEncodingModel.Msrs msrs -> Msrs (MsrsDto.fromDomain msrs)
        | sorterEncodingModel.Msuf4 model ->
            match Msuf4Dto.tryPack model with
            | ValueSome packed -> Msuf4Packed32 packed
            | ValueNone -> Msuf4 (Msuf4Dto.fromDomain model)
        | sorterEncodingModel.Msuf6 msuf6 -> Msuf6 (Msuf6Dto.fromDomain msuf6)
        | sorterEncodingModel.MsufK model ->
            match MsufKDto.tryPack model with
            | ValueSome packed -> MsufKPacked20 packed
            | ValueNone -> MsufK (MsufKDto.fromDomain model)

    let toDomain (dto: sorterEncodingModelDto) : sorterEncodingModel =
        try
            match dto with
            | Msce msceDto -> sorterEncodingModel.Msce (MsceDto.toDomain msceDto)
            | Mssi mssiDto -> sorterEncodingModel.Mssi (MssiDto.toDomain mssiDto)
            | Msrs msrsDto -> sorterEncodingModel.Msrs (MsrsDto.toDomain msrsDto)
            | Msuf4 msuf4Dto -> sorterEncodingModel.Msuf4 (Msuf4Dto.toDomain msuf4Dto)
            | Msuf4Packed32 packed -> sorterEncodingModel.Msuf4 (Msuf4Dto.unpack packed)
            | MsufKPacked20 packed -> sorterEncodingModel.MsufK (MsufKDto.unpack packed)
            | Msuf6 msuf6Dto -> sorterEncodingModel.Msuf6 (Msuf6Dto.toDomain msuf6Dto)
            | MsufK msufKDto -> sorterEncodingModel.MsufK (MsufKDto.toDomain msufKDto)
        with
        | ex -> failwith $"Failed to convert SorterModelDto: {ex.Message}"
