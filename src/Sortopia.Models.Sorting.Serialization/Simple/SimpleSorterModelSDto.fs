namespace Sortopia.Models.Sorting.Serialization.Simple

open Sortopia.Models.Sorting.Simple
open Sortopia.Sorting

type simpleSorterModelSDto = {
    Model: simpleSorterModelDto
    Activators: bool[]
    MinPathCount: int option
}

module SimpleSorterModelSDto =
    let fromDomain (model: simpleSorterModelS) : simpleSorterModelSDto =
        { Model = SimpleSorterModelDto.fromDomain model.Model
          // Store only the source of truth for each kind of activation.
          Activators = if model.MinPathCount.IsSome then [||] else model.Activators
          MinPathCount = model.MinPathCount |> Option.map int }

    let toDomain (dto: simpleSorterModelSDto) : simpleSorterModelS =
        let model = SimpleSorterModelDto.toDomain dto.Model
        match dto.MinPathCount with
        | Some minimum -> simpleSorterModelS.createWithMinPathCount model (minimum * 1<stagePathCount>)
        | None -> simpleSorterModelS.create model dto.Activators
