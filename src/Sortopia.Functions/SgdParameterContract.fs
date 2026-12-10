namespace Sortopia.Functions

open System
open Sortopia.Runs
open Sortopia.Models.Sorting
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd
open FunctionParameters

/// Required inputs, defaults and validation for Standard SGD.
module internal SgdParameterContract =
    let requiredParameters = [
        // Initial pool construction.
        ParamKey.describe ParamKeys.sorterPoolCountKey
        ParamKey.describe ParamKeys.sorterCountPerPoolKey
        ParamKey.describe ParamKeys.initialSorterModelCountKey
        ParamKey.describe ParamKeys.initialSorterSelectionKey
        // Parent candidates and children for each generation.
        ParamKey.describe ParamKeys.parentSorterFractionKey
        ParamKey.describe ParamKeys.sorterChildCountKey
        // Evolution and evaluation policy.
        ParamKey.describe ParamKeys.mutationModKey
        ParamKey.describe ParamKeys.adjustCeLengthFrequencyKey
        ParamKey.describe ParamKeys.sortedFractionForSizeCutoffKey
        ParamKey.describe ParamKeys.prioritizeNewMutantsKey
        ParamKey.describe ParamKeys.distinctSorterHashesKey
        ParamKey.describe ParamKeys.trackGenealogyKey
        ParamKey.describe ParamKeys.sorterEvalMeasureKey
        // Mutation probabilities and destination weights.
        ParamKey.describe ParamKeys.rngTypeKey
        ParamKey.describe ParamKeys.mutatorVariantKey
        ParamKey.describe ParamKeys.seedModificationRateKey
        ParamKey.describe ParamKeys.modificationRateKey
        ParamKey.describe ParamKeys.orthoRateKey
        ParamKey.describe ParamKeys.paraRateKey
        ParamKey.describe ParamKeys.selfSymRateKey ]

    // MSRS mutates reflection stages directly; it has no unfolding seed.
    let msrsParameters =
        requiredParameters |> List.filter (fun key -> key.Name <> (ParamKey.describe ParamKeys.seedModificationRateKey).Name)

    let private combinationError defaults spans =
        try
            let ints key = inputValues key defaults spans
            let floats key = inputValues key defaults spans
            for count in ints ParamKeys.initialSorterModelCountKey do
                for pools in ints ParamKeys.sorterPoolCountKey do
                    if count < pools then invalidArg "InitialSorterModelCount" "Must be at least SorterPoolCount for every parameter combination."
                    for size in ints ParamKeys.sorterCountPerPoolKey do
                        if int64 count > int64 pools * int64 size then
                            invalidArg "InitialSorterModelCount" "Cannot exceed SorterPoolCount * SorterCountPerPool for any parameter combination."
            let weights = [ParamKeys.orthoRateKey; ParamKeys.paraRateKey; ParamKeys.selfSymRateKey] |> List.map floats
            if weights |> List.forall (List.contains 0.0) then invalidArg "rates" "At least one mutation weight must be positive."
            ""
        with error -> error.Message

    let private defaults (context: parameterDefaultContext) =
        let positive (key: paramKey<int>) =
            context.Current |> List.tryPick (fun binding ->
                if binding.KeyName = key.Name then ParameterValue.tryGet<int> binding.Value else None)
            |> Option.filter (fun value -> value > 0) |> Option.defaultValue 1
        let capacity = int64 (positive ParamKeys.sorterPoolCountKey) * int64 (positive ParamKeys.sorterCountPerPoolKey)
        ParameterDefaults.common context @ [
            ParameterBinding.create ParamKeys.sorterPoolCountKey 1
            ParameterBinding.create ParamKeys.sorterCountPerPoolKey 1
            ParameterBinding.create ParamKeys.initialSorterModelCountKey (int (min (int64 Int32.MaxValue) capacity))
            ParameterBinding.create ParamKeys.parentSorterFractionKey 1.0
            ParameterBinding.create ParamKeys.sorterChildCountKey 1
            ParameterBinding.create ParamKeys.mutationModKey 1
            ParameterBinding.create ParamKeys.adjustCeLengthFrequencyKey 1
            ParameterBinding.create ParamKeys.sortedFractionForSizeCutoffKey 0.99
            ParameterBinding.create ParamKeys.prioritizeNewMutantsKey false
            ParameterBinding.create ParamKeys.distinctSorterHashesKey distinctSorterHashes.None
            ParameterBinding.create ParamKeys.trackGenealogyKey true
            ParameterBinding.create ParamKeys.initialSorterSelectionKey InitialSorterSelection.defaultValue
            ParameterBinding.create ParamKeys.sorterEvalMeasureKey (SorterEvalMeasure.toCompactString SorterEvalMeasure.stageBiasedFilterUnsorted)
            ParameterBinding.create ParamKeys.mutatorVariantKey "V1"
            ParameterBinding.create ParamKeys.seedModificationRateKey 0.
            ParameterBinding.create ParamKeys.modificationRateKey 0.
            ParameterBinding.create ParamKeys.orthoRateKey 1.
            ParameterBinding.create ParamKeys.paraRateKey 1.
            ParameterBinding.create ParamKeys.selfSymRateKey 1. ]
        |> ParameterDefaults.select context

    let private editorRules = Map.ofList [
        ParameterRules.create ParamKeys.distinctSorterHashesKey ["Local"; "Global"; "None"]
            "Local retains the oldest representative of each evaluated sorter hash within each pool; Global retains one across all pools, including migrant copies; None allows duplicates. Applies to survivor selection; Global also filters generation-zero seeds. Local preserves initial selection. Global may empty pools; interacting pools can refill from neighbors." (fun _ -> true)
        ParameterRules.create ParamKeys.trackGenealogyKey ["True"; "False"]
            "Record survivor ancestry back to the previous permanent snapshot. False skips history tracking; snapshots still support continuation and member inspection." (fun _ -> true)
        for key in [ParamKeys.sorterPoolCountKey; ParamKeys.sorterCountPerPoolKey; ParamKeys.sorterChildCountKey; ParamKeys.adjustCeLengthFrequencyKey] do
            ParameterRules.minimum key 1
        ParameterRules.create ParamKeys.initialSorterModelCountKey []
            "Number of distinct source models selected for generation zero. Must be at least SorterPoolCount and at most SorterPoolCount * SorterCountPerPool. Smaller populations are distributed round-robin across pools."
            (fun value -> value >= 1)
        ParameterRules.create ParamKeys.parentSorterFractionKey []
            "Fraction of SorterCountPerPool admitted as parent candidates, ranked by SorterEvalMeasure. The count is floor(ParentSorterFraction * SorterCountPerPool), capped by the available parents. Must be finite and between 0 and 1; 0 admits only children and 1 admits all existing parents. Every member produces children; parent candidates are not guaranteed to survive."
            (fun value -> Double.IsFinite value && value >= 0.0 && value <= 1.0)
        for key in [ParamKeys.seedModificationRateKey; ParamKeys.modificationRateKey] do
            ParameterRules.create key [] "Must be finite and between 0 and 1." (fun n -> Double.IsFinite n && n >= 0. && n <= 1.)
        ParameterRules.create ParamKeys.sortedFractionForSizeCutoffKey []
            "Set the size cutoff to cover this fraction of successful pool members, ranked by their last used comparator. Enter a finite value greater than 0 and at most 1."
            (fun n -> Double.IsFinite n && n > 0. && n <= 1.)
        ParameterRules.create ParamKeys.mutatorVariantKey ["V1"; "V2"] "MSUF4 supports V1 and V2." (fun value -> value = "V1" || value = "V2")
        ParameterRules.create ParamKeys.sorterEvalMeasureKey [] "Enter a valid sorter evaluation measure."
            (fun value -> SorterEvalFunctions.fromCompactString value |> ignore; true)
        ParameterRules.create ParamKeys.initialSorterSelectionKey []
            "Random uses its own RNG and seed. Best uses its own scoring measure and duplicate policy. These settings affect initial selection only."
            (fun value -> InitialSorterSelection.validate value; true)
        for key in [ParamKeys.orthoRateKey; ParamKeys.paraRateKey; ParamKeys.selfSymRateKey] do
            ParameterRules.create key []
                "Finite nonnegative relative mutation weight. OrthoRate, ParaRate, and SelfSymRate are normalized together to choose the destination mode; at least one must be positive. SeedModificationRate and ModificationRate control the attempt probability. Selecting the current mode leaves it unchanged."
                (fun value -> Double.IsFinite value && value >= 0.)
        ]

    let support =
        { ParameterDefaults.support with
            Defaults = defaults; EditorRules = ParameterRules.combine [ParameterRules.common; editorRules]
            CombinationError = combinationError }

    let msrsSupport =
        let rules = Map.ofList [
            ParameterRules.create ParamKeys.mutatorVariantKey ["V1"; "V2"] "MSRS supports V1 and V2." (fun value -> value = "V1" || value = "V2")
            for key in [ParamKeys.orthoRateKey; ParamKeys.paraRateKey; ParamKeys.selfSymRateKey] do
                ParameterRules.create key []
                    "Finite nonnegative relative mutation weight. OrthoRate, ParaRate, and SelfSymRate are normalized together to choose the mutation action; at least one must be positive. ModificationRate controls the attempt probability."
                    (fun value -> Double.IsFinite value && value >= 0.) ]
        { support with EditorRules = ParameterRules.combine [support.EditorRules; rules] }

    let poolParameters parameters =
        parameters |> List.filter (fun key -> key.Name <> ParamKeys.initialSorterSelectionKey.Name && key.Name <> ParamKeys.initialSorterModelCountKey.Name)
        |> fun keys -> keys @ [ParamKey.describe ParamKeys.initialPoolSelectionKey]

    let poolSupport (original: functionParameterSupport) =
        let rules = Map.ofList [
            ParameterRules.create ParamKeys.initialPoolSelectionKey []
                "Select whole pools without replacement. Best ranks eligible members using Mean or BestMember; pools with no members passing the measure's filters are excluded. Ties use pool ID."
                (fun value -> InitialPoolSelection.validate value; true)
            ParameterRules.create ParamKeys.sorterCountPerPoolKey []
                "Evolution capacity per pool. Must accommodate every source member before selection. DistinctSorterHashes selects Local (per pool), Global (all pools), or None for duplicate seed and survivor hashes." (fun value -> value > 0) ]
        { original with
            EditorRules = ParameterRules.combine [original.EditorRules; rules]
            Defaults = fun context ->
                let capacity = context.Related |> List.tryPick (fun binding ->
                    if binding.KeyName = ParamKeys.sorterCountPerPoolKey.Name then ParameterValue.tryGet<int> binding.Value else None)
                               |> Option.filter (fun value -> value > 0) |> Option.defaultValue 100
                original.Defaults context @ [ParameterBinding.create ParamKeys.initialPoolSelectionKey InitialPoolSelection.defaultValue
                                             ParameterBinding.create ParamKeys.sorterCountPerPoolKey capacity]
                |> ParameterDefaults.select context }

    let migrationParameters parameters =
        poolParameters parameters |> List.filter (fun key -> key.Name <> ParamKeys.initialPoolSelectionKey.Name)
        |> fun keys -> keys @ [ParamKey.describe ParamKeys.migrationIntervalKey; ParamKey.describe ParamKeys.migrationCountKey]

    let migrationSupport original =
        let original = poolSupport original
        { original with
            Defaults = fun context ->
                original.Defaults context @ [ParameterBinding.create ParamKeys.migrationIntervalKey 10
                                             ParameterBinding.create ParamKeys.migrationCountKey 1]
                |> ParameterDefaults.select context
            Guidance = fun _ _ -> "Evolve the entire mapped pool set. SorterPoolCount must match the source. Every MigrationInterval completed generations, copy up to MigrationCount top-ranked members to each occupied axis neighbor, then select survivors. Zero MigrationCount disables exchange."
            EditorRules = ParameterRules.combine [original.EditorRules; Map.ofList [
                ParameterRules.minimum ParamKeys.migrationIntervalKey 1
                ParameterRules.minimum ParamKeys.migrationCountKey 0
                ParameterRules.create ParamKeys.sorterPoolCountKey [] "Must equal the number of pools in the source lattice. All source pools participate." (fun count -> count > 0) ]] }

    let scanParameters parameters =
        poolParameters parameters |> List.filter (fun key -> key.Name <> ParamKeys.initialPoolSelectionKey.Name)
        |> fun keys -> keys @ [ParamKey.describe ParamKeys.dwellTimeKey]

    let scanSupport original =
        let original = poolSupport original
        { original with
            Defaults = fun context ->
                original.Defaults context @ [ParameterBinding.create ParamKeys.dwellTimeKey 10]
                |> ParameterDefaults.select context
            Guidance = fun _ _ -> "Scan the entire fully occupied toroidal lattice. Each generation sends mutants one step forward along the active dimension. DwellTime generations per dimension; updates are synchronous."
            EditorRules = ParameterRules.combine [original.EditorRules; Map.ofList [
                ParameterRules.create ParamKeys.dwellTimeKey [] "Positive number of generations per dimension. Start with the first dimension and cycle in order; resuming preserves the scan phase." (fun value -> value > 0)
                ParameterRules.create ParamKeys.sorterPoolCountKey [] "Must equal the number of pools in the source lattice, with a pool at every point." (fun count -> count > 0) ]] }

    let diffuseParameters parameters =
        poolParameters parameters |> List.filter (fun key -> key.Name <> ParamKeys.initialPoolSelectionKey.Name)
        |> fun keys -> keys @ [ParamKey.describe ParamKeys.gridDiffusionSeedKey]

    let diffuseSupport original =
        let original = poolSupport original
        { original with
            Defaults = fun context ->
                original.Defaults context @ [ParameterBinding.create ParamKeys.gridDiffusionSeedKey 0]
                |> ParameterDefaults.select context
            Guidance = fun _ _ -> "Diffuse over the entire fully occupied 2D toroidal lattice. Each synchronous generation sends mutants one step in a shared random direction: up, down, left or right. RngType and GridDiffusionSeed determine the direction sequence."
            EditorRules = ParameterRules.combine [original.EditorRules; Map.ofList [
                ParameterRules.create ParamKeys.gridDiffusionSeedKey [] "Nonnegative seed for grid directions (default 0), independent of mutation randomness. Together with RngType and the generation number, this reproduces the same directions when resuming or extending a run." (fun value -> value >= 0)
                ParameterRules.create ParamKeys.sorterPoolCountKey [] "Must equal the number of pools in the source 2D lattice, with a pool at every point." (fun count -> count > 0) ]] }

    // A fixed schema keeps source-query projections and checkpoint identities
    // independent of editor visibility. Only the selected modes' rules apply.
    let toroidalParameters parameters =
        migrationParameters parameters @ [ParamKey.describe ParamKeys.toroidalModeKey
                                          ParamKey.describe ParamKeys.dwellTimeKey
                                          ParamKey.describe ParamKeys.gridDiffusionSeedKey]

    let toroidalSupport original =
        let migration, scan, diffuse = migrationSupport original, scanSupport original, diffuseSupport original
        let modes defaults spans =
            try
                match inputValues ParamKeys.toroidalModeKey defaults spans with
                | [] -> ToroidalMode.all
                | values -> values
            // Leave fields available while an invalid mode is being repaired.
            with :? ArgumentException -> ToroidalMode.all
        { migration with
            Defaults = fun context ->
                migration.Defaults context @ [ParameterBinding.create ParamKeys.toroidalModeKey toroidalMode.Standard
                                              ParameterBinding.create ParamKeys.dwellTimeKey 10
                                              ParameterBinding.create ParamKeys.gridDiffusionSeedKey 0]
                |> ParameterDefaults.select context
            Guidance = fun _ _ -> "Standard evolves locally and periodically copies top members to occupied neighbors. Scan sends mutants along each axis in turn. Diffuse sends mutants in a shared seeded random direction on a full 2D grid. Changing ToroidalMode starts a separate run; checkpoints continue with their saved mode."
            EditorRules = ParameterRules.combine [migration.EditorRules; scan.EditorRules; diffuse.EditorRules; Map.ofList [
                ParameterRules.create ParamKeys.toroidalModeKey ["Standard"; "Scan"; "Diffuse"]
                    "Standard uses MigrationInterval and MigrationCount; Scan uses DwellTime; Diffuse uses GridDiffusionSeed and RngType. Default: Standard." (fun _ -> true)
                ParameterRules.create ParamKeys.sorterPoolCountKey []
                    "Must match all source pools. Scan requires a full lattice; Diffuse requires a full 2D lattice. Standard also supports sparse lattices." (fun count -> count > 0) ]]
            IsActive = fun defaults spans key ->
                let selected = modes defaults spans
                if key = ParamKeys.migrationIntervalKey.Name || key = ParamKeys.migrationCountKey.Name then List.contains toroidalMode.Standard selected
                elif key = ParamKeys.dwellTimeKey.Name then List.contains toroidalMode.Scan selected
                elif key = ParamKeys.gridDiffusionSeedKey.Name then List.contains toroidalMode.Diffuse selected
                else true }
