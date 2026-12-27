namespace Sortopia.Models.Sorting.Serialization.Simple

open Sortopia.Models.Sorting

type simpleSorterModelRDto = {
    Model: sorterEncodingModelDto
    AMax: int
    Activators: int[]
}

module SimpleSorterModelRDto =
    let fromDomain (model: sorterModel) : simpleSorterModelRDto =
        match model.Activation with
        | sorterActivation.BoundedInteger (maximum, values) ->
            { Model = SorterEncodingModelDto.fromDomain model.Encoding
              AMax = maximum; Activators = values }
        | _ -> invalidArg "model" "Expected bounded activators."

    let toDomain (dto: simpleSorterModelRDto) : sorterModel =
        sorterModel.bounded (SorterEncodingModelDto.toDomain dto.Model) dto.AMax dto.Activators
