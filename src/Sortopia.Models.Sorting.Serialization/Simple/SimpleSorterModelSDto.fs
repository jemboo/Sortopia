namespace Sortopia.Models.Sorting.Serialization.Simple

open Sortopia.Models.Sorting
open Sortopia.Sorting

type simpleSorterModelSDto = {
    Model: sorterEncodingModelDto
    Activators: bool[]
    MinPathCount: int option
}

module SimpleSorterModelSDto =
    let fromDomain (model: sorterModel) : simpleSorterModelSDto =
        let encoding = SorterEncodingModelDto.fromDomain model.Encoding
        match model.Activation with
        | sorterActivation.IndependentBoolean flags ->
            { Model = encoding; Activators = flags; MinPathCount = None }
        | sorterActivation.PathThreshold minimum ->
            { Model = encoding; Activators = [||]; MinPathCount = Some (int minimum) }
        | _ -> invalidArg "model" "Expected Boolean or path activation."

    let internal activation (dto: simpleSorterModelSDto) =
        match dto.MinPathCount with
        | Some minimum -> sorterActivation.PathThreshold (minimum * 1<stagePathCount>)
        | None -> sorterActivation.IndependentBoolean dto.Activators

    let toDomain (dto: simpleSorterModelSDto) : sorterModel =
        sorterModel.create (SorterEncodingModelDto.toDomain dto.Model) (activation dto)
