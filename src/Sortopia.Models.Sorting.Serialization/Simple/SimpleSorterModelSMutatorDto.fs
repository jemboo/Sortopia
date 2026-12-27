namespace Sortopia.Models.Sorting.Serialization.Simple

open Sortopia.Models.Sorting
open Sortopia.Sorting

type simpleSorterModelSMutatorDto = {
    ModelMutator: sorterEncodingMutatorDto
    ActivatorMutationRate: float
    MinPathCount: int option
}

module SimpleSorterModelSMutatorDto =
    let fromDomain (mutator: sorterModelMutator) =
        let encoding = SorterEncodingMutatorDto.fromDomain mutator.Encoding
        match mutator.Activation with
        | activationMutation.IndependentBoolean rate ->
            { ModelMutator = encoding; ActivatorMutationRate = rate; MinPathCount = None }
        | activationMutation.PathThreshold (Some minimum) ->
            { ModelMutator = encoding; ActivatorMutationRate = 0.; MinPathCount = Some (int minimum) }
        | _ -> invalidArg "mutator" "Use SorterModelMutatorDto for other activation settings."

    let toDomain (dto: simpleSorterModelSMutatorDto) =
        let underlying = SorterEncodingMutatorDto.toDomain dto.ModelMutator
        match dto.MinPathCount with
        | Some minimum -> sorterModelMutator.createWithMinPathCount underlying (minimum * 1<stagePathCount>)
        | None -> sorterModelMutator.independent underlying dto.ActivatorMutationRate

    /// Old S mutators with no explicit threshold need their parent to disambiguate inheritance.
    let forParent (parent: sorterModel) (dto: simpleSorterModelSMutatorDto) =
        match parent.Kind.Activation, dto.MinPathCount with
        | activationKind.PathThreshold, None ->
            sorterModelMutator.inheritPaths (SorterEncodingMutatorDto.toDomain dto.ModelMutator)
        | _ -> toDomain dto
