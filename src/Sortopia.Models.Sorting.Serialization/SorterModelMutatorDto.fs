namespace Sortopia.Models.Sorting.Serialization

open Sortopia.Sorting
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Serialization.Simple

[<RequireQualifiedAccess>]
type activationMutationDto =
    | AllActive
    | BoundedInteger of float
    | IndependentBoolean of float
    | PathThreshold of int option
    | Ranked of activationMutationDto * float

type sorterModelMutatorDto = {
    Encoding: sorterEncodingMutatorDto
    Activation: activationMutationDto
}

module SorterModelMutatorDto =
    let fromDomain (mutator: sorterModelMutator) =
        let activation =
            match mutator.Activation with
            | activationMutation.AllActive -> activationMutationDto.AllActive
            | activationMutation.BoundedInteger rate -> activationMutationDto.BoundedInteger rate
            | activationMutation.IndependentBoolean rate -> activationMutationDto.IndependentBoolean rate
            | activationMutation.PathThreshold minimum -> activationMutationDto.PathThreshold (Option.map int minimum)
        let activation =
            match mutator.RankerMutationRate with
            | Some rate -> activationMutationDto.Ranked (activation, rate)
            | None -> activation
        { Encoding = SorterEncodingMutatorDto.fromDomain mutator.Encoding; Activation = activation }

    let toDomain (dto: sorterModelMutatorDto) =
        let inner, ranking =
            match dto.Activation with
            | activationMutationDto.Ranked (activation, rate) -> activation, Some rate
            | activation -> activation, None
        let activation =
            match inner with
            | activationMutationDto.Ranked _ -> invalidArg "dto" "Nested rankers are invalid."
            | activationMutationDto.AllActive -> activationMutation.AllActive
            | activationMutationDto.BoundedInteger rate -> activationMutation.BoundedInteger rate
            | activationMutationDto.IndependentBoolean rate -> activationMutation.IndependentBoolean rate
            | activationMutationDto.PathThreshold minimum ->
                activationMutation.PathThreshold (minimum |> Option.map (fun v -> v * 1<stagePathCount>))
        let mutator = sorterModelMutator.create (SorterEncodingMutatorDto.toDomain dto.Encoding) activation
        match ranking with
        | Some rate -> sorterModelMutator.withRanker mutator rate
        | None -> mutator
