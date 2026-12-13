namespace Sortopia.Evaluation.Sgd

open System
open System.Threading.Tasks
open FSharp.UMX
open Sortopia.Core
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Inputs
open Sortopia.Models.Sorting
open Sortopia.Evaluation

/// Generation-zero pools laid out with the x coordinate advancing first.
module ToroidalPoolSet =
    let poolCount (width: int<latticeDistance>) (height: int<latticeDistance>) : int<sorterPoolCount> =
        if width < 1<latticeDistance> || height < 1<latticeDistance> then
            invalidArg "lengths" "Lattice width and height must be positive."
        let count = int64 width * int64 height
        if count > int64 Array.MaxLength then
            invalidArg "lengths" "The lattice has too many sites to materialize its pools."
        int count |> UMX.tag

    let selectionCount width height (membersPerPool: int<sorterCount>) : int<sorterCount> =
        let pools = poolCount width height
        if membersPerPool < 1<sorterCount> then invalidArg "SorterCountPerPool" "Must be positive."
        let count = int64 pools * int64 membersPerPool
        if count > int64 Array.MaxLength then invalidArg "SorterCountPerPool" "The selected population is too large."
        int count |> UMX.tag

    let private prepareTests (options: ParallelOptions) (source: sorterModel array) tests =
        options.CancellationToken.ThrowIfCancellationRequested()
        for model in source do
            if SorterModel.getChannelCount model <> SortableTests.getChannelCount tests then
                invalidArg "models" "The models and tests must have the same channel count."
        StandardSgd.prepareTests options.CancellationToken tests

    let private assemble (options: ParallelOptions) width height sourceId testsId rawCeLength
                         (source: sorterModel array) (evaluations: sorterEval array) =
        let count = poolCount width height
        let pools = Array.init (int count) (fun poolIndex ->
            options.CancellationToken.ThrowIfCancellationRequested()
            let poolId = GuidUtils.guidFromObjs [box "Sortopia.ToroidalPoolSet/pool/v1"; box sourceId; box testsId;
                                                box width; box height; box poolIndex] |> UMX.tag
            let members = [| for index in poolIndex .. int count .. source.Length - 1 do
                                 let model = source[index]
                                 yield {
                                     Id = GuidUtils.guidFromObjs [box poolId; box (SorterModel.getId model)] |> UMX.tag
                                     Model = model; Evaluation = evaluations[index]; MutationIndex = 0<mutationIndex>; MutationMod = 0<mutationMod>
                                     Birthday = 0<generation>; Lifespan = 0<generation>; ParentId = None; History = SorterPoolHistory.empty } |]
            { Id = poolId; RawCeLength = rawCeLength; Members = members; Genealogy = None })
        let positions = pools |> Array.mapi (fun index pool ->
            pool.Id, latticePoint.create [|UMX.tag (index % int width); UMX.tag (index / int width)|]) |> Map.ofArray
        { Generation = 0<generation>; TestsId = testsId; Pools = pools; Lattice = None }
        |> SorterPoolSet.withLattice [|width; height|] positions

    /// Assign every source model once, in SorterModels order, to pool index modulo
    /// width * height. Evaluate members with the same CE limit as initial SGD pools.
    let create (options: ParallelOptions) width height (models: sorterModelSet) tests =
        options.CancellationToken.ThrowIfCancellationRequested()
        let count = poolCount width height
        if models.Count < int count then
            invalidArg "models" "The source must contain at least one model per lattice site."
        let source = models.SorterModels
        let evaluationTests = prepareTests options source tests
        let rawCeLength = int models.RawCeLength |> UMX.tag<ceIndex>
        let evaluations = StandardSgd.evaluateModels options evaluationTests rawCeLength source
        assemble options width height models.Id (SortableTests.getId tests) rawCeLength source evaluations

    /// Select exactly width * height * membersPerPool models, then distribute in
    /// selection order (rank order for Best), using each selected model once.
    let createSelected (options: ParallelOptions) width height membersPerPool selection (models: sorterModelSet) tests =
        options.CancellationToken.ThrowIfCancellationRequested()
        let count = selectionCount width height membersPerPool
        if models.Count < int count then invalidArg "models" $"Selection needs {count} models; the source contains {models.Count}."
        let evaluationTests = prepareTests options models.SorterModels tests
        let rawCeLength = int models.RawCeLength |> UMX.tag<ceIndex>
        let evaluate = StandardSgd.evaluateModels options evaluationTests rawCeLength
        let selected, evaluations = InitialSorterSelection.select selection (int count) models evaluate
        let evaluations = evaluations |> Option.defaultWith (fun () -> evaluate selected)
        let sourceId = GuidUtils.guidFromObjs [box "Sortopia.ToroidalPoolSet/selection/v1"; box models.Id;
                                              box count; box (InitialSorterSelection.toString selection)]
        assemble options width height sourceId (SortableTests.getId tests) rawCeLength selected evaluations

    /// Fill at most the lattice capacity, using each selected model once. Empty
    /// sites are retained when fewer models than sites are selected.
    let createToroidal (options: ParallelOptions) width height membersPerPool (initialCount: int<sorterCount>) selection (models: sorterModelSet) tests =
        options.CancellationToken.ThrowIfCancellationRequested()
        if initialCount < 1<sorterCount> then invalidArg "InitialSorterCount" "Must be positive."
        let count = min initialCount (selectionCount width height membersPerPool)
        let evaluationTests = prepareTests options models.SorterModels tests
        let rawCeLength = int models.RawCeLength |> UMX.tag<ceIndex>
        let evaluate = StandardSgd.evaluateModels options evaluationTests rawCeLength
        let selected, evaluations = InitialSorterSelection.selectUpTo selection (int count) models evaluate
        let evaluations = evaluations |> Option.defaultWith (fun () -> evaluate selected)
        // Preserve the identities of both historical initializers for equivalent selections.
        let sourceId =
            match selection with
            | initialSorterSelection.InOrder when selected.Length = models.Count -> UMX.untag models.Id
            | _ -> GuidUtils.guidFromObjs [box "Sortopia.ToroidalPoolSet/selection/v1"; box models.Id;
                                          box selected.Length; box (InitialSorterSelection.toString selection)]
        assemble options width height sourceId (SortableTests.getId tests) rawCeLength selected evaluations
