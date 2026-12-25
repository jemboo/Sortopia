namespace Sortopia.Models.Sorting.Serialization.Simple

open Sortopia.Models.Sorting.Simple
open Sortopia.Sorting

type simpleSorterModelSGenDto = {
    ModelGen: simpleSorterModelGenDto
    ActivationProbability: float
    // Absent in existing probability-based generators, where it defaults to false.
    UseMaxPaths: bool
    MinPathCount: int option
}

module SimpleSorterModelSGenDto =
    let fromDomain (generator: simpleSorterModelSGen) =
        let modelGen = SimpleSorterModelGenDto.fromDomain generator.ModelGen
        match generator.Activation with
        | simpleSActivation.Probability probability ->
            { ModelGen = modelGen; ActivationProbability = probability; UseMaxPaths = false; MinPathCount = None }
        | simpleSActivation.MaxPaths minimum ->
            { ModelGen = modelGen; ActivationProbability = 0.; UseMaxPaths = true; MinPathCount = Some (int minimum) }

    let toDomain (dto: simpleSorterModelSGenDto) =
        let modelGen = SimpleSorterModelGenDto.toDomain dto.ModelGen
        match dto.UseMaxPaths, dto.MinPathCount with
        | true, Some minimum -> simpleSorterModelSGen.createWithMinPathCount modelGen (minimum * 1<stagePathCount>)
        | true, None -> simpleSorterModelSGen.createWithMaxPaths modelGen
        | false, None -> simpleSorterModelSGen.create modelGen dto.ActivationProbability
        | false, Some _ -> invalidArg "MinPathCount" "MinPathCount requires MaxPaths activation."
