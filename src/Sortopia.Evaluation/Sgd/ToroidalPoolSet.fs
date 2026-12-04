namespace Sortopia.Evaluation.Sgd

open System
open System.Threading.Tasks
open FSharp.UMX
open Sortopia.Core
open Sortopia.Permutations
open Sortopia.Sorting.Inputs
open Sortopia.Models.Sorting

/// Generation-zero pools laid out with the x coordinate advancing first.
module ToroidalPoolSet =
    let poolCount width height =
        if width < 1 || height < 1 then
            invalidArg "lengths" "Lattice width and height must be positive."
        let count = int64 width * int64 height
        if count > int64 Array.MaxLength then
            invalidArg "lengths" "The lattice has too many sites to materialize its pools."
        int count

    /// Assign every source model once, in SorterModels order, to pool index modulo
    /// width * height. Evaluate members with the same CE limit as initial SGD pools.
    let create (options: ParallelOptions) width height (models: sorterModelSet) tests =
        options.CancellationToken.ThrowIfCancellationRequested()
        let count = poolCount width height
        if models.Count < count then
            invalidArg "models" "The source must contain at least one model per lattice site."
        let source = models.SorterModels
        let testsId = SortableTests.getId tests
        for model in source do
            if SorterModel.getChannelCount model <> SortableTests.getChannelCount tests then
                invalidArg "models" "The models and tests must have the same channel count."
        let evaluationTests = StandardSgd.prepareTests options.CancellationToken tests
        let rawCeLength = int models.RawCeLength
        let evaluations = StandardSgd.evaluateModels options evaluationTests rawCeLength source
        let pools = Array.init count (fun poolIndex ->
            options.CancellationToken.ThrowIfCancellationRequested()
            let poolId = GuidUtils.guidFromObjs [box "Sortopia.ToroidalPoolSet/pool/v1"; box models.Id; box testsId;
                                                box width; box height; box poolIndex] |> UMX.tag
            let members = [| for index in poolIndex .. count .. source.Length - 1 do
                                 let model = source[index]
                                 yield {
                                     Id = GuidUtils.guidFromObjs [box poolId; box (SorterModel.getId model)] |> UMX.tag
                                     Model = model; Evaluation = evaluations[index]; MutationIndex = 0; MutationMod = 0
                                     Birthday = 0; ParentId = None; History = SorterPoolHistory.empty } |]
            { Id = poolId; RawCeLength = rawCeLength; Members = members; Genealogy = None })
        let positions = pools |> Array.mapi (fun index pool ->
            pool.Id, latticePoint.create [|index % width; index / width|]) |> Map.ofArray
        { Generation = 0; TestsId = testsId; Pools = pools; Lattice = None; MigrationLog = None }
        |> SorterPoolSet.withLattice [|width; height|] positions
