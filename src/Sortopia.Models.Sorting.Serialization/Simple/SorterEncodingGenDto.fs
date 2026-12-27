
namespace Sortopia.Models.Sorting.Serialization.Simple

open Sortopia.Models.Sorting.Serialization.Simple.Ce
open Sortopia.Models.Sorting.Serialization.Simple.Rs
open Sortopia.Models.Sorting.Serialization.Simple.Si
open Sortopia.Models.Sorting.Serialization.Simple.Uf4
open Sortopia.Models.Sorting.Serialization.Simple.Uf6
open Sortopia.Models.Sorting.Serialization.Simple.UfK
open Sortopia.Models.Sorting.Simple

type sorterEncodingGenDto =
    | MsceRandGen of msceRandGenDto
    | MssiRandGen of mssiRandGenDto
    | MsrsRandGen of msrsRandGenDto
    | Msuf4RandGen of msuf4RandGenDto
    | Msuf6RandGen of msuf6RandGenDto
    | MsufKRandGen of msufKRandGenDto

module SorterEncodingGenDto =

    let fromDomain (sorterModelGen: sorterEncodingGen) : sorterEncodingGenDto =
        match sorterModelGen with
        | sorterEncodingGen.SmmMsceRandGen msceRandGen ->
            MsceRandGen (MsceRandGenDto.fromDomain msceRandGen)
        | sorterEncodingGen.SmmMssiRandGen mssiRandGen ->
            MssiRandGen (MssiRandGenDto.fromDomain mssiRandGen)
        | sorterEncodingGen.SmmMsrsRandGen msrsRandGen ->
            MsrsRandGen (MsrsRandGenDto.fromDomain msrsRandGen)
        | sorterEncodingGen.SmmMsuf4RandGen msuf4RandGen ->
            Msuf4RandGen (Msuf4RandGenDto.fromDomain msuf4RandGen)
        | sorterEncodingGen.SmmMsuf6RandGen msuf6RandGen ->
            Msuf6RandGen (Msuf6RandGenDto.fromDomain msuf6RandGen)
        | sorterEncodingGen.SmmMsufKRandGen msufKRandGen ->
            MsufKRandGen (MsufKRandGenDto.fromDomain msufKRandGen)

    let toDomain (dto: sorterEncodingGenDto) : sorterEncodingGen =
        try
            match dto with
            | MsceRandGen msceRandGenDto ->
                sorterEncodingGen.SmmMsceRandGen (MsceRandGenDto.toDomain msceRandGenDto)
            | MssiRandGen mssiRandGenDto ->
                sorterEncodingGen.SmmMssiRandGen (MssiRandGenDto.toDomain mssiRandGenDto |> Result.toOption |> Option.get )
            | MsrsRandGen msrsRandGenDto ->
                sorterEncodingGen.SmmMsrsRandGen (MsrsRandGenDto.toDomain msrsRandGenDto)
            | Msuf4RandGen msuf4RandGenDto ->
                sorterEncodingGen.SmmMsuf4RandGen (Msuf4RandGenDto.toDomain msuf4RandGenDto)
            | Msuf6RandGen msuf6RandGenDto ->
                sorterEncodingGen.SmmMsuf6RandGen (Msuf6RandGenDto.toDomain msuf6RandGenDto)
            | MsufKRandGen msufKRandGenDto ->
                sorterEncodingGen.SmmMsufKRandGen (MsufKRandGenDto.toDomain msufKRandGenDto)
        with
        | ex -> failwith $"Failed to convert sorterModelGenDto: {ex.Message}"
