namespace Sortopia.Models.Sorting.Serialization.Simple

open Sortopia.Models.Sorting.Simple
open Sortopia.Sorting

type simpleSorterModelSMutatorDto = {
    ModelMutator: simpleSorterModelMutateDto
    ActivatorMutationRate: float
    MinPathCount: int option
}

module SimpleSorterModelSMutatorDto =
    let fromDomain (mutator: simpleSorterModelSMutator) =
        { ModelMutator = SimpleSorterModelMutateDto.fromDomain mutator.ModelMutator
          ActivatorMutationRate = mutator.ActivatorMutationRate
          MinPathCount = mutator.MinPathCount |> Option.map int }

    let toDomain (dto: simpleSorterModelSMutatorDto) =
        let underlying = SimpleSorterModelMutateDto.toDomain dto.ModelMutator
        match dto.MinPathCount with
        | Some minimum -> simpleSorterModelSMutator.createWithMinPathCount underlying (minimum * 1<stagePathCount>)
        | None -> simpleSorterModelSMutator.create underlying dto.ActivatorMutationRate
