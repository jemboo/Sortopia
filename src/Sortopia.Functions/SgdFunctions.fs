namespace Sortopia.Functions

open System.Threading.Tasks
open FSharp.UMX
open Sortopia.Core
open Sortopia.Runs
open Sortopia.Runs
open Sortopia.Sorting.Inputs
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd
open FunctionParameters

module SgdFunctions =
    type private modelFamily = Msuf4 | Msrs

    let private familyName = function Msuf4 -> "MSUF4" | Msrs -> "MSRS"

    let private accepts family = function
        | sorterModel.Simple (simpleSorterModel.Msuf4 _) -> family = Msuf4
        | sorterModel.Simple (simpleSorterModel.Msrs _) -> family = Msrs
        | _ -> false

    let private modelsType = sortopiaDataType.SorterModelSet ""
    let private testsType = sortopiaDataType.SortableTests ""
    let private poolType = sortopiaDataType.SorterPoolSet ""

    let private readSettings (host: runHost) : standardSgdSettings =
        let parameters = host.Parameters
        { PoolCount = required ParamKeys.sorterPoolCountKey parameters
          SortersPerPool = required ParamKeys.sorterCountPerPoolKey parameters
          InitialSorterModelCount = required ParamKeys.initialSorterModelCountKey parameters
          InitialSorterSelection = required ParamKeys.initialSorterSelectionKey parameters
          ParentSorterFraction = required ParamKeys.parentSorterFractionKey parameters
          ChildrenPerParent = required ParamKeys.sorterChildCountKey parameters
          Generations = EvolutionSampling.target host.Sgd
          MutationMod = required ParamKeys.mutationModKey parameters
          AdjustCeLengthFrequency = required ParamKeys.adjustCeLengthFrequencyKey parameters
          SortedFractionForSizeCutoff = required ParamKeys.sortedFractionForSizeCutoffKey parameters
          PrioritizeNewMutants = required ParamKeys.prioritizeNewMutantsKey parameters
          DistinctSorterHashes = required ParamKeys.distinctSorterHashesKey parameters
          TrackGenealogy = required ParamKeys.trackGenealogyKey parameters
          SelectionMeasure = required ParamKeys.sorterEvalMeasureKey parameters |> SorterEvalFunctions.fromCompactString }

    let private loadTests (host: runHost) =
        let reference = host.Database.Find testsType
        let prepare () =
            match host.Database.Load reference with
            | sortopiaStorageData.SortableTests tests -> StandardSgd.prepareTests host.CancellationToken tests
            | _ -> invalidOp "Expected setup sortable tests."
        match host.PreparationCache with
        | Some cache when cache.IsSharedInput reference ->
            // Cache only common inputs: a sweep over distinct datasets must not
            // retain every converted dataset until the end of the batch.
            let key = "StandardSgd/tests/v1/" + sprintf "%A" reference
            cache.GetOrAdd(key, fun () -> box (prepare ())) :?> sortableTests
        | _ -> prepare ()

    let private initialPopulation family (host: runHost) settings tests =
        let prepare () =
            let models =
                match host.Database.Load(host.Database.Find modelsType) with
                | sortopiaStorageData.SorterModelSet value -> value
                | _ -> invalidOp "Expected setup sorter models."
            EvaluationInputs.validateCopiedModels (SortableTests.getChannelCount tests) models
            if models.SorterModels |> Array.exists (accepts family >> not) then
                invalidArg "models" $"Standard {familyName family} SGD requires Simple {familyName family} source models."
            StandardSgd.prepareInitialPopulation
                (EvaluationScheduling.options host.EvaluationParallelism host.EvaluationBudget host.CancellationToken) settings models tests
        match host.PreparationCache with
        | Some cache ->
            // Both sampled and ranked seeds depend on sources and selection settings,
            // not mutation parameters. Cache only selected models and evaluations.
            let references = [host.Database.Find modelsType; host.Database.Find testsType]
            let key = GuidUtils.guidFromObjs [box "StandardSgd/preparation/v5"; box (familyName family); box (sprintf "%A" references);
                                             box (InitialSorterSelection.toString settings.InitialSorterSelection);
                                             box settings.PoolCount; box settings.SortersPerPool;
                                             box settings.InitialSorterModelCount] |> string
            cache.GetOrAdd(key, fun () -> box (prepare ())) :?> preparedSgdPopulation
        | _ -> prepare ()

    let private prepare family (host: runHost) =
        let configuration = readSettings host
        let released =
            if host.ResumeSnapshot.IsSome then
                Set.singleton (host.Database.Find modelsType)
            elif host.PreparationCache.IsSome then
                let tests = loadTests host
                initialPopulation family host configuration tests |> ignore
                Set.singleton (host.Database.Find modelsType)
            else Set.empty
        let reference = host.Database.Find testsType
        match host.PreparationCache with
        | Some cache when cache.IsSharedInput reference ->
            loadTests host |> ignore
            // The cache now owns the evaluation view, so the host can release a
            // larger shared Boolean representation before starting evolution.
            Set.add reference released
        | _ -> released

    let private createMutator family channels parameters =
        let rng = required ParamKeys.rngTypeKey parameters |> RngType.fromString |> RngFactory.create
        let modification = required ParamKeys.modificationRateKey parameters |> UMX.tag
        let ortho = required ParamKeys.orthoRateKey parameters |> UMX.tag
        let para = required ParamKeys.paraRateKey parameters |> UMX.tag
        let selfSym = required ParamKeys.selfSymRateKey parameters |> UMX.tag
        let variant = required ParamKeys.mutatorVariantKey parameters |> MutatorVariant.fromString
        match family with
        | Msuf4 ->
            SimpleSorterModelMutator.getMsuf4ModelMutator channels rng (UMX.tag true)
                (required ParamKeys.seedModificationRateKey parameters |> UMX.tag)
                modification ortho para selfSym variant
        | Msrs ->
            SimpleSorterModelMutator.getMsrsModelMutator rng (UMX.tag true)
                modification ortho para selfSym variant
        |> sorterModelMutator.Simple

    let private evolve family (host: runHost) (sampler: EvolutionSampler) (plan: evolutionSamplingPlan) =
        let tests = loadTests host
        let configuration = readSettings host
        let mutator = createMutator family (SortableTests.getChannelCount tests) host.Parameters
        let snapshotGenerations = plan.Snapshots |> Array.map fst |> Set.ofArray
        let observe (snapshot: sorterPoolSet) =
            sampler.Observe snapshot
            // Publish checkpoints before notifying callers, which may cancel at a boundary.
            if Set.contains snapshot.Generation snapshotGenerations || snapshot.Generation % SgdRun.tempInterval (EvolutionSampling.requireControls host.Sgd) = 0 then
                host.GenerationProgress |> Option.iter (fun report -> report snapshot.Generation)
        let options = EvaluationScheduling.options host.EvaluationParallelism host.EvaluationBudget host.CancellationToken
        match host.ResumeSnapshot with
        | Some snapshot -> StandardSgd.resumeObservedWithSnapshots snapshotGenerations observe options configuration mutator snapshot tests
        | None -> StandardSgd.runObservedPreparedWithSnapshots snapshotGenerations observe options configuration mutator (initialPopulation family host configuration tests) tests

    /// Recreate the original mutation configuration from saved snapshot query values.
    let snapshotMutator parameters (snapshot: sorterPoolSet) =
        SorterPoolSet.validate snapshot |> ignore
        let model = snapshot.Pools[0].Members[0].Model
        let family =
            match model with
            | sorterModel.Simple (simpleSorterModel.Msuf4 _) -> Msuf4
            | sorterModel.Simple (simpleSorterModel.Msrs _) -> Msrs
            | _ -> invalidArg "snapshot" "Snapshot inspection supports Standard MSUF4 and MSRS runs."
        createMutator family (SorterModel.getChannelCount model) parameters

    let private execute family (host: runHost) =
        let basis = host.Outputs.Planned |> List.find (fun output -> output.DataType = poolType)
        let plan = EvolutionSampling.planForRun host.Parameters basis host.Reporting host.Sgd
        let sampler = EvolutionSampler(host.Parameters, plan, host.Database, host.CancellationToken,
                                       ?resumeGeneration = (host.ResumeSnapshot |> Option.map _.Generation),
                                       tempSnapshotInterval = SgdRun.tempInterval (EvolutionSampling.requireControls host.Sgd))
        evolve family host sampler plan |> sampler.Complete

    let private definition family version parameters support =
        FunctionDefinition.results version parameters
            [{ DataType = poolType; ParameterKeys = parameters |> List.map _.Name; Dependencies = [modelsType; testsType] }] support (execute family)
        |> fun definition -> { definition with Prepare = prepare family }
        |> FunctionDefinition.describe (String.concat " " [
            $"Run GeneSort's fixed-pool Standard SGD on copied Simple {familyName family} models and sortable tests."
            "InitialSorterSelection is a typed choice: Random carries its own RNG and seed; Best carries its scoring measure and duplicate policy. Ties use model ID."
            "SorterEvalMeasure and DistinctSorterHashes control selection during evolution, independently of initial selection."
            "Source ranking is shared across mutation combinations."
            "Pools use disjoint initial models."
            "InitialSorterModelCount selects the total starting models. It must be between SorterPoolCount and SorterPoolCount * SorterCountPerPool. Smaller initial populations are distributed round-robin; SorterCountPerPool remains the evolution capacity."
            "ParentSorterFraction is a finite fraction from 0 to 1, defaulting to 1. Each generation admits floor(ParentSorterFraction * SorterCountPerPool) existing parents, or all available parents if fewer, to compete alongside children. Parents are ranked by SorterEvalMeasure. Every member produces children, and parent candidates are not guaranteed to survive final selection. Zero admits only children; one admits all existing parents."
            "Mutate, evaluate, adjust CE limits, and select survivors."
            "SortedFractionForSizeCutoff sets the fraction of successful pool members covered by the comparator size cutoff at each adjustment."
            "Channel count comes from the tests."
            "Evolution and checkpoints retain compact V1 evaluations; fixed prefixes remain included in their metrics."
            "TrackGenealogy (default true) retains compact survivor genealogy back to the previous permanent snapshot; ancestor models can be replayed with the original mutator. Set false to skip ancestry tracking."
            "SnapshotInterval and SnapshotCount are run properties: the target is their product, with generation zero saved separately."
            "SnapshotInterval is fixed after parameter generation; increase SnapshotCount to continue from the latest complete checkpoint."
            "Temp snapshot controls the interval of replaceable resume checkpoints, including pending pool summaries; its default is 10 generations."
            "Pool summaries use an independent schedule." ])

    // Persisted contract versions participate in output identities.
    let standardMsuf4Simple =
        definition Msuf4 "16" SgdParameterContract.requiredParameters SgdParameterContract.support

    let standardMsrsSimple =
        definition Msrs "10" SgdParameterContract.msrsParameters SgdParameterContract.msrsSupport
