namespace Sortopia.Models.Sorting.Serialization.Simple

open Sortopia.Models.Sorting
open Sortopia.Sorting

type simpleSorterModelSGenDto = {
    ModelGen: sorterEncodingGenDto
    ActivationProbability: float
    // Absent in existing probability-based generators, where it defaults to false.
    UseMaxPaths: bool
    MinPathCount: int option
}

module SimpleSorterModelSGenDto =
    let fromDomain (generator: sorterModelGen) =
        let modelGen = SorterEncodingGenDto.fromDomain generator.Encoding
        match generator.Activation with
        | activationGenerator.IndependentBoolean probability ->
            { ModelGen = modelGen; ActivationProbability = probability; UseMaxPaths = false; MinPathCount = None }
        | activationGenerator.PathThreshold minimum ->
            { ModelGen = modelGen; ActivationProbability = 0.; UseMaxPaths = true; MinPathCount = Some (int minimum) }
        | _ -> invalidArg "generator" "Expected Boolean or path activation."

    let toDomain (dto: simpleSorterModelSGenDto) =
        let modelGen = SorterEncodingGenDto.toDomain dto.ModelGen
        match dto.UseMaxPaths, dto.MinPathCount with
        | true, Some minimum -> sorterModelGen.createWithMinPathCount modelGen (minimum * 1<stagePathCount>)
        | true, None -> sorterModelGen.createWithMaxPaths modelGen
        | false, None -> sorterModelGen.independent modelGen dto.ActivationProbability
        | false, Some _ -> invalidArg "MinPathCount" "MinPathCount requires MaxPaths activation."
