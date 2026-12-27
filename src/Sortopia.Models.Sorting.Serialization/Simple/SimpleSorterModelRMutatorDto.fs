namespace Sortopia.Models.Sorting.Serialization.Simple

open Sortopia.Models.Sorting

type simpleSorterModelRMutatorDto = {
    ModelMutator: sorterEncodingMutatorDto
    ActivatorMutationRate: float
}

module SimpleSorterModelRMutatorDto =
    let fromDomain (mutator: sorterModelMutator) =
        match mutator.Activation with
        | activationMutation.BoundedInteger rate ->
            { ModelMutator = SorterEncodingMutatorDto.fromDomain mutator.Encoding
              ActivatorMutationRate = rate }
        | _ -> invalidArg "mutator" "Expected bounded activators."

    let toDomain (dto: simpleSorterModelRMutatorDto) =
        sorterModelMutator.bounded
            (SorterEncodingMutatorDto.toDomain dto.ModelMutator) dto.ActivatorMutationRate
