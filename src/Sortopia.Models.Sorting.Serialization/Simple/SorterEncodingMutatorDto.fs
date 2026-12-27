
namespace Sortopia.Models.Sorting.Serialization.Simple

open Sortopia.Models.Sorting.Serialization.Simple.Ce
open Sortopia.Models.Sorting.Serialization.Simple.Rs
open Sortopia.Models.Sorting.Serialization.Simple.Si
open Sortopia.Models.Sorting.Serialization.Simple.Uf4
open Sortopia.Models.Sorting.Serialization.Simple.Uf6
open Sortopia.Models.Sorting.Serialization.Simple.UfK
open Sortopia.Models.Sorting.Simple

type sorterEncodingMutatorDto =
    | MsceRandMutate of msceRandMutateDto
    | MssiRandMutate of mssiRandMutateDto
    | MsrsRandMutate of msrsRandMutateDto
    | Msuf4RandMutate of msuf4RandMutateDto
    | Msuf6RandMutate of msuf6RandMutateDto
    | MsufKRandMutate of msufKRandMutateDto

module SorterEncodingMutatorDto =

    let fromDomain (sorterModelMutator: sorterEncodingMutator) : sorterEncodingMutatorDto =
        match sorterModelMutator with
        | sorterEncodingMutator.SmmMsceRandMutate msceRandMutate ->
            MsceRandMutate (MsceRandMutateDto.fromDomain msceRandMutate)
        | sorterEncodingMutator.SmmMssiRandMutate mssiRandMutate ->
            MssiRandMutate (MssiRandMutateDto.fromDomain mssiRandMutate)
        | sorterEncodingMutator.SmmMsrsRandMutate msrsRandMutate ->
            MsrsRandMutate (MsrsRandMutateDto.fromDomain msrsRandMutate)
        | sorterEncodingMutator.SmmMsuf4RandMutate msuf4RandMutate ->
            Msuf4RandMutate (Msuf4RandMutateDto.fromDomain msuf4RandMutate)
        | sorterEncodingMutator.SmmMsuf6RandMutate msuf6RandMutate ->
            Msuf6RandMutate (Msuf6RandMutateDto.fromDomain msuf6RandMutate)
        | sorterEncodingMutator.SmmMsufKRandMutate msufKRandMutate ->
            MsufKRandMutate (MsufKRandMutateDto.fromDomain msufKRandMutate)

    let toDomain (dto: sorterEncodingMutatorDto) : sorterEncodingMutator =
        try
            match dto with
            | MsceRandMutate msceRandMutateDto ->
                sorterEncodingMutator.SmmMsceRandMutate (MsceRandMutateDto.toDomain msceRandMutateDto)
            | MssiRandMutate mssiRandGenDto ->
                sorterEncodingMutator.SmmMssiRandMutate (MssiRandMutateDto.toDomain mssiRandGenDto)
            | MsrsRandMutate msrsRandGenDto ->
                sorterEncodingMutator.SmmMsrsRandMutate (MsrsRandMutateDto.toDomain msrsRandGenDto)
            | Msuf4RandMutate msuf4RandGenDto ->
                sorterEncodingMutator.SmmMsuf4RandMutate (Msuf4RandMutateDto.toDomain msuf4RandGenDto)
            | Msuf6RandMutate msuf6RandGenDto ->
                sorterEncodingMutator.SmmMsuf6RandMutate (Msuf6RandMutateDto.toDomain msuf6RandGenDto)
            | MsufKRandMutate msufKRandGenDto ->
                sorterEncodingMutator.SmmMsufKRandMutate (MsufKRandMutateDto.toDomain msufKRandGenDto)
        with
        | ex -> failwith $"Failed to convert sorterModelMutatorDto: {ex.Message}"
