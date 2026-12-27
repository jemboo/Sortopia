namespace Sortopia.Models.Sorting.Serialization.Simple

open Sortopia.Models.Sorting

type simpleSorterModelRGenDto = {
    ModelGen: sorterEncodingGenDto
    AMax: int
    AInitial: int
}

module SimpleSorterModelRGenDto =
    let fromDomain (generator: sorterModelGen) =
        match generator.Activation with
        | activationGenerator.BoundedInteger (maximum, initial) ->
            { ModelGen = SorterEncodingGenDto.fromDomain generator.Encoding
              AMax = maximum; AInitial = initial }
        | _ -> invalidArg "generator" "Expected bounded activators."

    let toDomain (dto: simpleSorterModelRGenDto) =
        sorterModelGen.bounded (SorterEncodingGenDto.toDomain dto.ModelGen) dto.AMax dto.AInitial
