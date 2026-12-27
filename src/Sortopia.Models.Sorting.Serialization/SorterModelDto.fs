namespace Sortopia.Models.Sorting.Serialization

open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Serialization.Simple

type UnknownDto = UnknownDto

type sorterModelDto =
    | Simple of sorterEncodingModelDto
    | Unknown of UnknownDto
    | SimpleR of simpleSorterModelRDto
    | SimpleS of simpleSorterModelSDto
    | Ranked of sorterModelDto * uint64[]

module SorterModelDto =

    // Preserve the published MessagePack union tags. No domain model can have an unknown kind.
    let private encode (model: sorterModel) : sorterModelDto =
        match model.Kind.Activation with
        | activationKind.AllActive -> Simple (SorterEncodingModelDto.fromDomain model.Encoding)
        | activationKind.BoundedInteger -> SimpleR (SimpleSorterModelRDto.fromDomain model)
        | activationKind.IndependentBoolean
        | activationKind.PathThreshold -> SimpleS (SimpleSorterModelSDto.fromDomain model)

    let fromDomain (model: sorterModel) =
        let inner = encode model
        match model.Ranking with
        | None -> inner
        | Some ranked -> Ranked (inner, ranked.Ranker)

    let private decode (dto: sorterModelDto) : sorterModel =
        match dto with
        | Simple encoded -> SorterEncodingModelDto.toDomain encoded |> sorterModel.allActive
        | SimpleR bounded -> SimpleSorterModelRDto.toDomain bounded
        | SimpleS selected -> SimpleSorterModelSDto.toDomain selected
        | Unknown _ -> invalidArg "dto" "Unknown sorter model."
        | Ranked _ -> invalidArg "dto" "Nested rankers are invalid."

    let toDomain dto =
        match dto with
        // Build the derived mask only once, after the ranks are available.
        | Ranked (SimpleS selected, ranks) ->
            sorterModel.createRanked (SorterEncodingModelDto.toDomain selected.Model)
                (SimpleSorterModelSDto.activation selected) ranks
        | Ranked (inner, ranks) -> sorterModel.withRanker (decode inner) ranks
        | _ -> decode dto
