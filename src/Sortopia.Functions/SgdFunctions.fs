namespace Sortopia.Functions

open System.Threading.Tasks
open FSharp.UMX
open Sortopia.Core
open Sortopia.Runs
open Sortopia.Sorting.Inputs
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd
open FunctionParameters

module SgdFunctions =
    let private msuf4Kind = SorterModelKind.create sorterEncoding.Msuf4 activationKind.AllActive
    let private msrsKind = SorterModelKind.create sorterEncoding.Msrs activationKind.AllActive
    let private msufKKind = SorterModelKind.create sorterEncoding.MsufK activationKind.AllActive
    let private msufKPaths = SorterModelKind.create sorterEncoding.MsufK activationKind.PathThreshold

    type private populationSource = ModelSource | SelectedPoolSource | ToroidalPoolSource | ToroidalScanSource | ToroidalDiffuseSource | UnifiedToroidalSource

    let private resolveSource source parameters =
        match source with
        | UnifiedToroidalSource ->
            match required ParamKeys.toroidalModeKey parameters |> ToroidalMode.kind with
            | toroidalModeKind.Standard -> ToroidalPoolSource
            | toroidalModeKind.Scan -> ToroidalScanSource
            | toroidalModeKind.Diffuse -> ToroidalDiffuseSource
        | _ -> source

    let private usesLattice = function ToroidalPoolSource | ToroidalScanSource | ToroidalDiffuseSource -> true | _ -> false

    let private familyName kind =
        if kind = msuf4Kind then "MSUF4"
        elif kind = msrsKind then "MSRS"
        elif kind = msufKKind then "MSUF_K"
        elif kind = msufKPaths then "MSUF_K MaxPaths"
        else SorterModelKind.toString kind

    let private modelName kind =
        if kind = msufKPaths then "SimpleS MaxPaths MSUF_K" else $"Simple {familyName kind}"

    let private evolutionDescription =
        " Every AdjustCeLengthFrequency generations, starting at zero, one histogram of successful residents across the entire SorterPoolSet sets the CE cutoff before mutation. " +
        "SortedFractionForSizeCutoff sets the fraction covered. Empty pools receive the same cutoff. With no successful members the previous limits remain in effect. " +
        "Longer successful residents keep their evaluations and compete normally. " +
        "Lifespan sets the maximum number of generations each member can participate in. Zero means unlimited. Members breed on their last turn and then leave before survivor selection. Migration preserves age." +
        " DistinctSorterHashes=Local retains one representative per evaluated sorter hash within each pool; Global retains one across all pools, including migrant copies; None allows duplicates (default). " +
        "Keep the oldest birthday, then lowest member ID, then lowest pool ID. Apply hash filtering after survivor selection and migration. Global also filters generation-zero seeds; Local preserves initial selection as in legacy per-pool SGD. " +
        "When Global removes a duplicate, an eligible resident with an unused hash can reclaim the vacant slot. Interacting pools can refill from incoming mutants or migrants. Independent empty pools remain empty."

    let private accepts kind (model: sorterModel) = model.Kind = kind

    let private modelsType = sortopiaDataType.SorterModelSet ""
    let private testsType = sortopiaDataType.SortableTests ""
    let private poolType = sortopiaDataType.SorterPoolSet ""

    let private inputReference (host: runHost) dataType =
        host.Outputs.Planned |> List.collect _.Dependencies |> List.distinct |> List.filter (fun reference -> reference.DataType = dataType)
        |> function [reference] -> reference | _ -> invalidOp $"Expected exactly one frozen {dataType} input."

    let private readSettings fromPools (host: runHost) : standardSgdSettings =
        let parameters = host.Parameters
        { PoolCount = required ParamKeys.sorterPoolCountKey parameters |> UMX.tag
          SortersPerPool = required ParamKeys.sorterCountPerPoolKey parameters |> UMX.tag
          InitialSorterModelCount = (if fromPools then required ParamKeys.sorterPoolCountKey parameters else required ParamKeys.initialSorterModelCountKey parameters) |> UMX.tag
          InitialSorterSelection = if fromPools then InitialSorterSelection.defaultValue else required ParamKeys.initialSorterSelectionKey parameters
          ParentSorterFraction = required ParamKeys.parentSorterFractionKey parameters
          Lifespan = parameters.TryFind ParamKeys.lifespanKey |> Option.defaultValue 0 |> UMX.tag
          ChildrenPerParent = required ParamKeys.sorterChildCountKey parameters |> UMX.tag
          Generations = EvolutionSampling.target host.Sgd
          MutationMod = required ParamKeys.mutationModKey parameters |> UMX.tag
          AdjustCeLengthFrequency = required ParamKeys.adjustCeLengthFrequencyKey parameters |> UMX.tag
          SortedFractionForSizeCutoff = required ParamKeys.sortedFractionForSizeCutoffKey parameters
          PrioritizeNewMutants = required ParamKeys.prioritizeNewMutantsKey parameters |> UMX.tag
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

    let private initialPools (expected: sorterModelKind option) toroidal (host: runHost) settings tests =
        let reference = inputReference host poolType
        let selection = if toroidal then InitialPoolSelection.defaultValue else required ParamKeys.initialPoolSelectionKey host.Parameters
        let prepare () =
            let source =
                if toroidal then
                    match host.Database.Load reference with
                    | sortopiaStorageData.SorterPoolSet value ->
                        SorterPoolSet.validate value |> ignore
                        if value.Lattice.IsNone then invalidArg "source" "Toroidal evolution requires a lattice mapping."
                        if value.Pools.Length <> int settings.PoolCount then invalidArg "SorterPoolCount" "Must match the entire source pool set for toroidal evolution."
                        value
                    | _ -> invalidOp "Expected source sorter pools."
                else
                    match host.Database with
                    | :? ISelectedPoolSource as store -> store.SelectPools(reference, selection, int settings.PoolCount)
                    | _ ->
                        match host.Database.Load reference with
                        | sortopiaStorageData.SorterPoolSet value -> InitialPoolSelection.selectSet selection (int settings.PoolCount) value
                        | _ -> invalidOp "Expected source sorter pools."
            if source.TestsId <> SortableTests.getId tests then invalidArg "tests" "Pool-seeded evolution requires the source snapshot's exact SortableTests."
            let family = expected |> Option.defaultWith (fun () -> SorterPoolSet.getModelKind source)
            let selected = source.Pools
            for pool in selected do
                host.CancellationToken.ThrowIfCancellationRequested()
                if pool.Members.Length > int settings.SortersPerPool then invalidArg "SorterCountPerPool" "Capacity must accommodate every member of each selected source pool."
                for memberValue in pool.Members do
                    if not (accepts family memberValue.Model) then
                        let actual = $"a {modelName memberValue.Model.Kind} model"
                        invalidArg "source" $"Pool-seeded {familyName family} SGD requires {modelName family} models. The selected SorterPoolSet contains {actual}. Check the SorterPoolSet source project in setup."
                    if SorterModel.getChannelCount memberValue.Model <> SortableTests.getChannelCount tests then invalidArg "source" "Source pool members and tests must have matching channel counts."
            // Selected seeds begin a new ancestry interval. Do not retain the
            // source's potentially large genealogy in the preparation cache.
            { source with Pools = selected |> Array.map SorterPoolGenealogy.clear }, family
        match host.PreparationCache with
        | Some cache ->
            let key = GuidUtils.guidFromObjs [box "StandardSgd/pool-preparation/v2"; box toroidal; box (expected |> Option.map familyName |> Option.defaultValue "source"); box (sprintf "%A" reference);
                                             box (InitialPoolSelection.toString selection); box settings.PoolCount; box settings.SortersPerPool;
                                             box (SortableTests.getId tests)] |> string
            cache.GetOrAdd(key, fun () -> box (prepare ())) :?> (sorterPoolSet * sorterModelKind)
        | _ -> prepare ()

    let private prepareFor (family: sorterModelKind option) sourceMode (host: runHost) =
        let sourceMode = resolveSource sourceMode host.Parameters
        let fromPools = sourceMode <> ModelSource
        let configuration = readSettings fromPools host
        let sourceReference = if fromPools then inputReference host poolType else host.Database.Find modelsType
        let released =
            if host.ResumeSnapshot.IsSome then
                Set.singleton sourceReference
            elif host.PreparationCache.IsSome then
                let tests = loadTests host
                if fromPools then initialPools family (usesLattice sourceMode) host configuration tests |> ignore
                else initialPopulation (Option.get family) host configuration tests |> ignore
                Set.singleton sourceReference
            else Set.empty
        let reference = host.Database.Find testsType
        match host.PreparationCache with
        | Some cache when cache.IsSharedInput reference ->
            loadTests host |> ignore
            // The cache now owns the evaluation view, so the host can release a
            // larger shared Boolean representation before starting evolution.
            Set.add reference released
        | _ -> released

    let private prepare family = prepareFor (Some family)

    let private createMutator (family: sorterModelKind) channels parameters =
        let rng = required ParamKeys.rngTypeKey parameters |> RngType.fromString |> RngFactory.create
        let modification = required ParamKeys.modificationRateKey parameters |> UMX.tag
        let inline weight (key: paramKey<float>) = required key parameters |> UMX.tag
        let ortho () = weight ParamKeys.orthoRateKey
        let para () = weight ParamKeys.paraRateKey
        let selfSym () = weight ParamKeys.selfSymRateKey
        let variant = required ParamKeys.mutatorVariantKey parameters |> MutatorVariant.fromString
        match family.Encoding with
        | sorterEncoding.Msce ->
            SorterEncodingMutator.getMsceModelMutator rng (required ParamKeys.excludeSelfCeKey parameters |> UMX.tag)
                modification (weight ParamKeys.mutationRateKey) (weight ParamKeys.insertionRateKey)
                (weight ParamKeys.deletionRateKey) variant
        | sorterEncoding.Mssi ->
            SorterEncodingMutator.getMssiModelMutator rng (UMX.tag true) modification (ortho ()) (para ()) variant
        | sorterEncoding.Msuf4 | sorterEncoding.Msuf6 ->
            let make =
                if family.Encoding = sorterEncoding.Msuf4 then SorterEncodingMutator.getMsuf4ModelMutator
                else SorterEncodingMutator.getMsuf6ModelMutator
            make channels rng (UMX.tag true)
                (required ParamKeys.seedModificationRateKey parameters |> UMX.tag)
                modification (ortho ()) (para ()) (selfSym ()) variant
        | sorterEncoding.MsufK ->
            // Snapshots made with the original contract shared the unfolding weights.
            let seedOrtho, seedPara, seedSelfSym =
                match parameters.TryFind ParamKeys.seedOrthoRateKey, parameters.TryFind ParamKeys.seedParaRateKey,
                      parameters.TryFind ParamKeys.seedSelfSymRateKey with
                | None, None, None -> ortho (), para (), selfSym ()
                | Some o, Some p, Some s -> UMX.tag o, UMX.tag p, UMX.tag s
                | _ -> invalidArg "parameters" "Supply all three MSRS seed mutation weights."
            SorterEncodingMutator.getMsufKModelMutator rng
                (required ParamKeys.seedModificationRateKey parameters |> UMX.tag)
                modification seedOrtho seedPara seedSelfSym (ortho ()) (para ()) (selfSym ()) variant
        | sorterEncoding.Msrs ->
            SorterEncodingMutator.getMsrsModelMutator rng (UMX.tag true)
                modification (ortho ()) (para ()) (selfSym ()) variant
        |> fun underlying ->
            match family.Activation with
            | activationKind.PathThreshold ->
                match parameters.TryFind ParamKeys.minPathCountKey with
                | Some count ->
                    let minimum = UMX.tag count
                    sorterModel.validateMinPathCount channels minimum
                    sorterModelMutator.createWithMinPathCount underlying minimum
                // Version 1 runs and their saved snapshots inherited the parent's threshold.
                | None -> sorterModelMutator.inheritPaths underlying
            | activationKind.AllActive -> sorterModelMutator.allActive underlying
            | activationKind.IndependentBoolean -> sorterModelMutator.independent underlying (required ParamKeys.activatorMutationRateKey parameters)
            | activationKind.BoundedInteger -> sorterModelMutator.bounded underlying (required ParamKeys.activatorMutationRateKey parameters)

        |> fun mutator ->
            if family.IsRanked then sorterModelMutator.withRanker mutator (required ParamKeys.rankerMutationRateKey parameters)
            else mutator

    let validateToroidalParameters kind parameters =
        let keys = SgdParameterContract.parametersFor kind
        let error = FunctionParameters.validationError keys parameters
        if error <> "" then invalidArg "parameters" $"The source is {SorterModelKind.toString kind}. {error}"
        FunctionParameterSupport.inputError (SgdParameterContract.sourceSupport (Some kind))
            (parameters.ParamMap |> Map.toList |> List.map snd) [] |> FunctionValidation.require

    let private evolve (family: sorterModelKind option) sourceMode (host: runHost) (sampler: EvolutionSampler) (plan: evolutionSamplingPlan) =
        let sourceMode = resolveSource sourceMode host.Parameters
        let fromPools = sourceMode <> ModelSource
        let mode =
            match sourceMode with
            | ToroidalPoolSource | ToroidalScanSource | ToroidalDiffuseSource -> Some (ToroidalModeParameters.read host.Parameters)
            | _ -> None
        let diffuse seed = { RngType = required ParamKeys.rngTypeKey host.Parameters |> RngType.fromString; GridDiffusionSeed = seed }
        let tests = loadTests host
        let configuration = readSettings fromPools host
        let mutatorFor kind =
            if family.IsNone then validateToroidalParameters kind host.Parameters
            createMutator kind (SortableTests.getChannelCount tests) host.Parameters
        let snapshotGenerations = plan.Snapshots |> Array.map fst |> Set.ofArray
        let observe (snapshot: sorterPoolSet) =
            sampler.Observe snapshot
            // Publish checkpoints before notifying callers, which may cancel at a boundary.
            if Set.contains snapshot.Generation snapshotGenerations || int snapshot.Generation % SgdRun.tempInterval (EvolutionSampling.requireControls host.Sgd) = 0 then
                host.GenerationProgress |> Option.iter (fun report -> report (int snapshot.Generation))
        let options = EvaluationScheduling.options host.EvaluationParallelism host.EvaluationBudget host.CancellationToken
        match host.ResumeSnapshot with
        | Some snapshot ->
            let mutator = mutatorFor (family |> Option.defaultWith (fun () -> SorterPoolSet.getModelKind snapshot))
            let configuration = if fromPools then { configuration with InitialSorterModelCount = snapshot.Pools |> Array.sumBy (fun pool -> pool.Members.Length) |> UMX.tag } else configuration
            match mode with
            | Some (toroidalMode.Standard migration) -> StandardSgd.resumeObservedMigratingWithSnapshots migration snapshotGenerations observe options configuration mutator snapshot tests
            | Some (toroidalMode.Scan scan) -> StandardSgd.resumeObservedScanningWithSnapshots scan snapshotGenerations observe options configuration mutator snapshot tests
            | Some (toroidalMode.Diffuse seed) -> StandardSgd.resumeObservedDiffusingWithSnapshots (diffuse seed) snapshotGenerations observe options configuration mutator snapshot tests
            | None -> StandardSgd.resumeObservedWithSnapshots snapshotGenerations observe options configuration mutator snapshot tests
        | None when fromPools ->
            let source, kind = initialPools family (usesLattice sourceMode) host configuration tests
            let mutator = mutatorFor kind
            match mode with
            | Some (toroidalMode.Standard migration) -> StandardSgd.runObservedMigratingPoolsWithSnapshots migration snapshotGenerations observe options configuration mutator source tests
            | Some (toroidalMode.Scan scan) -> StandardSgd.runObservedScanningPoolsWithSnapshots scan snapshotGenerations observe options configuration mutator source tests
            | Some (toroidalMode.Diffuse seed) -> StandardSgd.runObservedDiffusingPoolsWithSnapshots (diffuse seed) snapshotGenerations observe options configuration mutator source tests
            | None -> StandardSgd.runObservedPoolsWithSnapshots snapshotGenerations observe options configuration mutator source tests
        | None ->
            let kind = Option.get family
            StandardSgd.runObservedPreparedWithSnapshots snapshotGenerations observe options configuration (mutatorFor kind) (initialPopulation kind host configuration tests) tests

    /// Use the same family-specific mutation rules for snapshot analysis and evolution.
    let modelMutator parameters (model: sorterModel) =
        createMutator model.Kind model.ChannelCount parameters

    /// Recreate the original mutation configuration from saved snapshot query values.
    let snapshotMutator parameters (snapshot: sorterPoolSet) =
        SorterPoolSet.validate snapshot |> ignore
        snapshot.Pools |> Array.tryPick (fun pool -> pool.Members |> Array.tryHead |> Option.map _.Model)
        |> Option.defaultWith (fun () -> invalidArg "snapshot" "An empty population has no member ancestry to reconstruct.")
        |> modelMutator parameters

    let private executeFor family sourceMode (host: runHost) =
        let basis = host.Outputs.Planned |> List.find (fun output -> output.DataType = poolType)
        let plan = EvolutionSampling.planForRun host.Parameters basis host.Reporting host.Sgd
        let sampler = EvolutionSampler(host.Parameters, plan, host.Database, host.CancellationToken,
                                       ?resumeGeneration = (host.ResumeSnapshot |> Option.map _.Generation),
                                       tempSnapshotInterval = (SgdRun.tempInterval (EvolutionSampling.requireControls host.Sgd) |> UMX.tag))
        evolve family sourceMode host sampler plan |> sampler.Complete

    let private execute family = executeFor (Some family)

    let private definition family version parameters support =
        FunctionDefinition.results version parameters
            [{ DataType = poolType; ParameterKeys = parameters |> List.map _.Name; Dependencies = [modelsType; testsType] }] support (execute family ModelSource)
        |> fun definition -> { definition with Prepare = prepare family ModelSource; SupportsEvolutionReporting = true }
        |> FunctionDefinition.describe (String.concat " " [
            $"Run GeneSort's fixed-pool Standard SGD on copied Simple {familyName family} models and sortable tests."
            "InitialSorterSelection is a typed choice: Random carries its own RNG and seed; Best carries its scoring measure and duplicate policy. Ties use model ID."
            "SorterEvalMeasure and DistinctSorterHashes control selection during evolution, independently of initial selection."
            "Source ranking is shared across mutation combinations."
            "Pools use disjoint initial models."
            "InitialSorterModelCount selects the total starting models. It must be between SorterPoolCount and SorterPoolCount * SorterCountPerPool. Smaller initial populations are distributed round-robin; SorterCountPerPool remains the evolution capacity."
            "ParentSorterFraction is a finite fraction from 0 to 1, defaulting to 1. Each generation admits floor(ParentSorterFraction * SorterCountPerPool) existing parents, or all available parents if fewer, to compete alongside children. Parents are ranked by SorterEvalMeasure. Every member produces children, and parent candidates are not guaranteed to survive final selection. Zero admits only children; one admits all existing parents."
            "Channel count comes from the tests."
            "Evolution and checkpoints retain compact V1 evaluations; fixed prefixes remain included in their metrics."
            "TrackGenealogy (default true) retains compact survivor genealogy back to the previous permanent snapshot; ancestor models can be replayed with the original mutator. Set false to skip ancestry tracking."
            "SnapshotInterval and SnapshotCount are run properties: the target is their product, with generation zero saved separately."
            "SnapshotInterval is fixed after parameter generation; increase SnapshotCount to continue from the latest complete checkpoint."
            "Temp snapshot controls the interval of replaceable resume checkpoints, including pending pool summaries; its default is 10 generations."
            "Pool summaries use an independent schedule."; evolutionDescription ])

    // Persisted contract versions participate in output identities.
    let standardMsuf4Simple =
        definition msuf4Kind "17" SgdParameterContract.requiredParameters SgdParameterContract.support

    let standardMsrsSimple =
        definition msrsKind "11" SgdParameterContract.msrsParameters SgdParameterContract.msrsSupport

    let private poolDefinition family version parameters support =
        let parameters = SgdParameterContract.poolParameters parameters
        FunctionDefinition.results version parameters
            [{ DataType = poolType; ParameterKeys = parameters |> List.map _.Name; Dependencies = [poolType; testsType] }]
            (SgdParameterContract.poolSupport support) (execute family SelectedPoolSource)
        |> fun definition -> { definition with Prepare = prepare family SelectedPoolSource; SupportsEvolutionReporting = true }
        |> FunctionDefinition.describe ($"Start a new Simple {familyName family} evolution run from whole pools selected from a saved SorterPoolSet. " +
            "InitialPoolSelection supports seeded Random and Best with Mean or BestMember scores over eligible members. Selection is without replacement; ties use pool ID. " +
            "Use the exact source SortableTests. Preserve member models, evaluations, mutation cursors and each pool's comparator cutoff. SorterCountPerPool must accommodate every selected member. " +
            "Generation and birthdays start at zero, parent links and genealogy are rebased, and this run's mutation settings apply. " +
            "The frozen setup dependency identifies the source snapshot; pool and starting member IDs identify their source counterparts. " +
            "Snapshots, summaries, temporary checkpoints and extensions use this run's own generation count." + evolutionDescription)

    let fromPoolsMsuf4Simple = poolDefinition msuf4Kind "2" SgdParameterContract.requiredParameters SgdParameterContract.support
    let fromPoolsMsrsSimple = poolDefinition msrsKind "2" SgdParameterContract.msrsParameters SgdParameterContract.msrsSupport

    let private migrationDefinition family parameters support =
        let parameters = SgdParameterContract.migrationParameters parameters
        FunctionDefinition.results "4" parameters
            [{ DataType = poolType; ParameterKeys = parameters |> List.map _.Name; Dependencies = [poolType; testsType] }]
            (SgdParameterContract.migrationSupport support) (execute family ToroidalPoolSource)
        |> fun definition -> { definition with Prepare = prepare family ToroidalPoolSource; SupportsEvolutionReporting = true }
        |> FunctionDefinition.describe ($"Evolve every pool in a saved toroidal lattice using Simple {familyName family} models and the exact source SortableTests. " +
            "SorterPoolCount must match the entire source and SorterCountPerPool must accommodate its members. " +
            "Every MigrationInterval completed generations (default 10), synchronously copy up to MigrationCount best members (default 1) to each occupied one-step axis neighbor, including wraparound. " +
            "Rank exports by SorterEvalMeasure with member-ID ties; reevaluate candidates at each destination's CE limit and apply normal survivor selection. Empty sites and self-neighbors are skipped; duplicate member identities are merged. " +
            "Set MigrationInterval or MigrationCount to zero to disable migration. Copies retain their model, identity, mutation cursor and ancestry." + evolutionDescription)

    let toroidalStandardMsuf4Simple = migrationDefinition msuf4Kind SgdParameterContract.requiredParameters SgdParameterContract.support
    let toroidalStandardMsrsSimple = migrationDefinition msrsKind SgdParameterContract.msrsParameters SgdParameterContract.msrsSupport

    let private scanDefinition family parameters support =
        let parameters = SgdParameterContract.scanParameters parameters
        FunctionDefinition.results "3" parameters
            [{ DataType = poolType; ParameterKeys = parameters |> List.map _.Name; Dependencies = [poolType; testsType] }]
            (SgdParameterContract.scanSupport support) (execute family ToroidalScanSource)
        |> fun definition -> { definition with Prepare = prepare family ToroidalScanSource; SupportsEvolutionReporting = true }
        |> FunctionDefinition.describe ($"Scan a fully occupied d-dimensional toroidal lattice using Simple {familyName family} models and the exact source SortableTests. " +
            "SorterPoolCount must match the source and SorterCountPerPool must accommodate its members. Axis lengths may differ. " +
            "DwellTime (positive, default 10 generations) starts on dimension zero, advances through the dimensions in order, then repeats. " +
            "Each generation is synchronous: every starting member breeds mutants which compete at the +1 neighbor along the active axis, with wraparound. " +
            "ParentSorterFraction admits residents of each receiving pool to compete with incoming children evaluated at the shared CE limit. " +
            "Singleton axes send children to the same pool. Pool positions and identities stay fixed. " +
            "Generation zero begins a new scan; checkpoints and extensions preserve the scan phase. Cross-pool genealogy and ordinary snapshots, summaries and heat maps are supported. " +
            "Scan destinations run in parallel within the shared CPU budget. Each worker processes one pool's bounded mutation/evaluation batches sequentially; all workers finish before global survivor selection. Directional neighbor indices are prepared once per run." + evolutionDescription)

    let toroidalScanMsuf4Simple = scanDefinition msuf4Kind SgdParameterContract.requiredParameters SgdParameterContract.support
    let toroidalScanMsrsSimple = scanDefinition msrsKind SgdParameterContract.msrsParameters SgdParameterContract.msrsSupport

    let private diffuseDefinition family parameters support =
        let parameters = SgdParameterContract.diffuseParameters parameters
        FunctionDefinition.results "3" parameters
            [{ DataType = poolType; ParameterKeys = parameters |> List.map _.Name; Dependencies = [poolType; testsType] }]
            (SgdParameterContract.diffuseSupport support) (execute family ToroidalDiffuseSource)
        |> fun definition -> { definition with Prepare = prepare family ToroidalDiffuseSource; SupportsEvolutionReporting = true }
        |> FunctionDefinition.describe ($"Diffuse over a fully occupied two-dimensional toroidal lattice using Simple {familyName family} models and the exact source SortableTests. " +
            "SorterPoolCount must match the source and SorterCountPerPool must accommodate its members. Axis lengths may differ. " +
            "Each generation chooses one shared direction uniformly from +x, -x, +y and -y, using RngType and GridDiffusionSeed (nonnegative, default 0). There is no DwellTime or separate migration phase. " +
            "Every starting member breeds mutants which compete at the chosen neighbor, with wraparound and synchronous updates. " +
            "ParentSorterFraction admits residents of each receiving pool to compete with incoming children evaluated at the shared CE limit. Singleton axes send children to the same pool. " +
            "Grid randomness is independent of mutation randomness. Directions derive from the seed and completed generation count; checkpoints and extensions preserve the sequence without replaying RNG state. " +
            "Pool-level parallelism, CPU budgets, cross-pool genealogy, snapshots, summaries and heat maps work as for toroidal scan. Pool identities and positions stay fixed." + evolutionDescription)

    let toroidalDiffuseMsuf4Simple = diffuseDefinition msuf4Kind SgdParameterContract.requiredParameters SgdParameterContract.support
    let toroidalDiffuseMsrsSimple = diffuseDefinition msrsKind SgdParameterContract.msrsParameters SgdParameterContract.msrsSupport

    let private toroidalDefinition family version parameters support =
        let parameters = SgdParameterContract.toroidalParameters parameters
        let support = SgdParameterContract.toroidalSupport support
        let explicitMinimum = parameters |> List.exists (fun key -> key.Name = ParamKeys.minPathCountKey.Name)
        let activation =
            if explicitMinimum then SgdParameterContract.mutantPathGuidance + " "
            elif family = msufKPaths then
                "Each child inherits MinPathCount from its parent and reselects suffix stages after mutation, starting with the final prefix stage. "
            else ""
        FunctionDefinition.results version parameters
            [{ DataType = poolType; ParameterKeys = parameters |> List.map _.Name; Dependencies = [poolType; testsType] }]
            (if explicitMinimum then SgdParameterContract.withMutantPaths support else support) (execute family UnifiedToroidalSource)
        |> fun definition -> { definition with Prepare = prepare family UnifiedToroidalSource; SupportsEvolutionReporting = true }
        |> FunctionDefinition.describe ($"Evolve the entire toroidal pool set using {modelName family} models and the exact source SortableTests. " + activation +
            "Standard supports sparse lattices. Set MigrationInterval or MigrationCount to zero to disable migration. " +
            "Scan uses dwell time and requires a full lattice. Diffuse uses a grid diffusion seed and requires a full 2D lattice. " +
            "RngType is shared with mutation. Each sweep value contains a complete mode and its case settings. " +
            "Checkpoints and extensions retain that complete mode configuration and direction phase. Changing it creates a separate run." + evolutionDescription)

    let toroidalMsuf4Simple = toroidalDefinition msuf4Kind "2" SgdParameterContract.requiredParameters SgdParameterContract.support
    let toroidalMsrsSimple = toroidalDefinition msrsKind "2" SgdParameterContract.msrsParameters SgdParameterContract.msrsSupport

    let standardMsufKSimple = definition msufKKind "2" SgdParameterContract.msufKParameters SgdParameterContract.msufKSupport
    let fromPoolsMsufKSimple = poolDefinition msufKKind "3" SgdParameterContract.msufKParameters SgdParameterContract.msufKSupport
    let toroidalMsufKSimple = toroidalDefinition msufKKind "3" SgdParameterContract.msufKParameters SgdParameterContract.msufKSupport
    let toroidalMsufKSimpleSMaxPaths =
        toroidalDefinition msufKPaths "2"
            (SgdParameterContract.msufKParameters @ [ParamKey.describe ParamKeys.minPathCountKey]) SgdParameterContract.msufKSupport

    let legacyToroidalMsufKSimpleSMaxPaths = toroidalDefinition msufKPaths "1" SgdParameterContract.msufKParameters SgdParameterContract.msufKSupport
    let legacyStandardMsufK = definition msufKKind "1" SgdParameterContract.requiredParameters SgdParameterContract.msufKSupport
    let legacyFromPoolsMsufK = poolDefinition msufKKind "2" SgdParameterContract.requiredParameters SgdParameterContract.msufKSupport
    let legacyToroidalMsufK = toroidalDefinition msufKKind "2" SgdParameterContract.requiredParameters SgdParameterContract.msufKSupport

    let private sourceToroidal kind =
        let parameters, deferred =
            match kind with
            | Some selected -> SgdParameterContract.parametersFor selected, Set.empty
            | None -> SgdParameterContract.allToroidalParameters, SgdParameterContract.sourceSpecificKeys
        FunctionDefinition.resultsWithSourceKeys deferred "1" parameters
            [{ DataType = poolType; ParameterKeys = parameters |> List.map _.Name; Dependencies = [poolType; testsType] }]
            (SgdParameterContract.sourceSupport kind) (executeFor None UnifiedToroidalSource)
        |> fun definition -> { definition with Prepare = prepareFor None UnifiedToroidalSource; SupportsEvolutionReporting = true }
        |> FunctionDefinition.describe ("Evolve the complete toroidal lattice using its source encoding and activation. " +
            "Choose Standard, Scan or Diffuse with ToroidalMode. Select one source model kind and its matching SortableTests. " +
            "Mutation settings apply only to new children." + evolutionDescription)

    let toroidal = sourceToroidal None
    let toroidalForKind kind = sourceToroidal (Some kind)
