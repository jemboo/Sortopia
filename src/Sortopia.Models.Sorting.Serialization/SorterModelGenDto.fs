namespace Sortopia.Models.Sorting.Serialization

open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Serialization.Simple

type sorterModelGenDto =
    | Simple of sorterEncodingGenDto
    | SimpleR of simpleSorterModelRGenDto
    | SimpleS of simpleSorterModelSGenDto
    | Unknown
    | Ranked of sorterModelGenDto

module SorterModelGenDto =
    // Preserve the published MessagePack union tags. No domain model can have an unknown kind.
    let private encode (generator: sorterModelGen) : sorterModelGenDto =
        match generator.Kind.Activation with
        | activationKind.AllActive -> Simple (SorterEncodingGenDto.fromDomain generator.Encoding)
        | activationKind.BoundedInteger -> SimpleR (SimpleSorterModelRGenDto.fromDomain generator)
        | activationKind.IndependentBoolean
        | activationKind.PathThreshold -> SimpleS (SimpleSorterModelSGenDto.fromDomain generator)

    let fromDomain (generator: sorterModelGen) =
        let inner = encode generator
        if generator.Kind.IsRanked then Ranked inner else inner

    let private decode (dto: sorterModelGenDto) : sorterModelGen =
        match dto with
        | Simple encoded -> SorterEncodingGenDto.toDomain encoded |> sorterModelGen.allActive
        | SimpleR bounded -> SimpleSorterModelRGenDto.toDomain bounded
        | SimpleS selected -> SimpleSorterModelSGenDto.toDomain selected
        | Unknown -> invalidArg "dto" "Unknown sorter generator."
        | Ranked _ -> invalidArg "dto" "Nested rankers are invalid."

    let toDomain dto =
        match dto with
        | Ranked inner ->
            let generator = decode inner
            sorterModelGen.createRanked generator.Encoding generator.Activation
        | _ -> decode dto
