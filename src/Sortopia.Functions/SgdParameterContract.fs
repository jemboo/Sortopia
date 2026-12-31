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
        ParamKey.describe ParamKeys.lifespanKey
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

    let private seedWeights = [ParamKeys.seedOrthoRateKey; ParamKeys.seedParaRateKey; ParamKeys.seedSelfSymRateKey]
    let private actionWeights = [ParamKeys.orthoRateKey; ParamKeys.paraRateKey; ParamKeys.selfSymRateKey]
    let msufKParameters = requiredParameters @ List.map ParamKey.describe seedWeights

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
            if actionWeights |> List.forall (floats >> List.contains 0.) then invalidArg "rates" "At least one mutation weight must be positive."
            ""
        with error -> error.Message

    let private defaultMeasure = SorterEvalMeasure.toCompactString SorterEvalMeasure.stageBiasedFilterUnsorted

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
            ParameterBinding.create ParamKeys.lifespanKey 0
            ParameterBinding.create ParamKeys.sorterChildCountKey 1
            ParameterBinding.create ParamKeys.mutationModKey 1
            ParameterBinding.create ParamKeys.adjustCeLengthFrequencyKey 1
            ParameterBinding.create ParamKeys.sortedFractionForSizeCutoffKey 0.99
            ParameterBinding.create ParamKeys.prioritizeNewMutantsKey false
            ParameterBinding.create ParamKeys.distinctSorterHashesKey distinctSorterHashes.None
            ParameterBinding.create ParamKeys.trackGenealogyKey true
            ParameterBinding.create ParamKeys.initialSorterSelectionKey InitialSorterSelection.defaultValue
            for key in [ParamKeys.sorterEvalMeasureKey; ParamKeys.sorterEvalLKey; ParamKeys.sorterEvalRKey] do
                ParameterBinding.create key defaultMeasure
            ParameterBinding.create ParamKeys.mutatorVariantKey "V1"
            ParameterBinding.create ParamKeys.seedModificationRateKey 0.
            ParameterBinding.create ParamKeys.modificationRateKey 0.
            ParameterBinding.create ParamKeys.orthoRateKey 1.
            ParameterBinding.create ParamKeys.paraRateKey 1.
            ParameterBinding.create ParamKeys.selfSymRateKey 1. ]
        |> ParameterDefaults.select context

    let private editorRules = Map.ofList [
        ParameterRules.create ParamKeys.lifespanKey []
            "Maximum generations a member can stay in the pool. Zero means unlimited. A lifespan of 1 lets each member breed once. Migration preserves age."
            (fun value -> value >= 0)
        ParameterRules.create ParamKeys.distinctSorterHashesKey ["Local"; "Global"; "None"]
            "Local keeps the oldest representative of each evaluated sorter hash in each pool. Global keeps one across all pools, including migrant copies and generation-zero seeds. When Global rejects a replacement, an eligible resident with an unused hash can return. None allows duplicates." (fun _ -> true)
        ParameterRules.create ParamKeys.trackGenealogyKey ["True"; "False"]
            "Record survivor ancestry back to the previous permanent snapshot. False skips history tracking; snapshots still support continuation and member inspection." (fun _ -> true)
        for key in [ParamKeys.sorterPoolCountKey; ParamKeys.sorterCountPerPoolKey; ParamKeys.sorterChildCountKey] do
            ParameterRules.minimum key 1
        ParameterRules.create ParamKeys.adjustCeLengthFrequencyKey []
            "Number of generations between shared CE cutoff adjustments. The first adjustment uses the generation-zero residents before breeding. Enter a positive integer."
            (fun value -> value >= 1)
        ParameterRules.create ParamKeys.initialSorterModelCountKey []
            "Number of distinct source models selected for generation zero. Must be at least SorterPoolCount and at most SorterPoolCount * SorterCountPerPool. Smaller populations are distributed round-robin across pools."
            (fun value -> value >= 1)
        ParameterRules.create ParamKeys.parentSorterFractionKey []
            "Fraction of SorterCountPerPool admitted as parent candidates, ranked by the pool's evaluation measure. The count is floor(ParentSorterFraction * SorterCountPerPool), capped by the available parents. Enter a value from 0 (only children) to 1 (all existing parents). Every member produces children. Parent candidates still compete for survival."
            (fun value -> Double.IsFinite value && value >= 0.0 && value <= 1.0)
        for key in [ParamKeys.seedModificationRateKey; ParamKeys.modificationRateKey] do
            ParameterRules.create key [] "Must be finite and between 0 and 1." (fun n -> Double.IsFinite n && n >= 0. && n <= 1.)
        ParameterRules.create ParamKeys.sortedFractionForSizeCutoffKey []
            "Use one CE cutoff covering this fraction of all successful residents across the SorterPoolSet, ranked by last used comparator. Enter a finite value greater than 0 and at most 1."
            (fun n -> Double.IsFinite n && n > 0. && n <= 1.)
        ParameterRules.create ParamKeys.mutatorVariantKey ["V1"; "V2"] "MSUF4 supports V1 and V2." (fun value -> value = "V1" || value = "V2")
        ParameterRules.create ParamKeys.sorterEvalMeasureKey [] "Enter a valid sorter evaluation measure."
            (fun value -> SorterEvalFunctions.fromCompactString value |> ignore; true)
        ParameterRules.create ParamKeys.initialSorterSelectionKey []
            "Random uses its own RNG and seed. Best uses its own scoring measure and duplicate policy. These settings affect initial selection only."
            (fun value -> InitialSorterSelection.validate value; true)
        for key in actionWeights do
            ParameterRules.create key []
                "Finite nonnegative relative mutation weight. OrthoRate, ParaRate, and SelfSymRate are normalized together to choose the destination mode; at least one must be positive. SeedModificationRate and ModificationRate control the attempt probability. Selecting the current mode leaves it unchanged."
                (fun value -> Double.IsFinite value && value >= 0.)
        ]

    let support =
        { ParameterDefaults.support with
            Defaults = defaults; EditorRules = ParameterRules.combine [ParameterRules.common; editorRules]
            CombinationError = combinationError }

    let msufKSupport =
        let seedDefaults _ = seedWeights |> List.map (fun key -> ParameterBinding.create key 1.)
        let validate defaults spans =
            if seedWeights |> List.forall (fun key -> inputValues key defaults spans |> List.contains 0.) then
                "At least one MSRS seed mutation weight must be positive for every parameter combination."
            else combinationError defaults spans
        { support with Defaults = ParameterDefaults.combine [defaults; seedDefaults]; CombinationError = validate }
        |> ParameterRules.withRules (Map.ofList [
            for level, keys in ["MSRS seed", seedWeights; "unfolding", actionWeights] do
                for key in keys do
                    ParameterRules.create key []
                        $"Relative {level} mutation weight. Only the three {level} weights are normalized together. Supply finite nonnegative weights with a positive sum."
                        (fun n -> Double.IsFinite n && n >= 0.)
            ParameterRules.create ParamKeys.mutatorVariantKey ["V1"; "V2"]
                "V1 uses ModificationRate for each unfolding step. V2 interpolates from the seed rate for multiple steps."
                (fun value -> value = "V1" || value = "V2")
            ParameterRules.create ParamKeys.seedModificationRateKey []
                "Probability of attempting an MSRS mutation on each seed. SeedOrthoRate, SeedParaRate and SeedSelfSymRate choose the action."
                (fun value -> Double.IsFinite value && value >= 0. && value <= 1.)
            ParameterRules.create ParamKeys.modificationRateKey []
                "Probability of attempting a change to each unfolding decision. OrthoRate, ParaRate and SelfSymRate choose its destination. Ignored when no unfolding is needed."
                (fun value -> Double.IsFinite value && value >= 0. && value <= 1.) ])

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

    let toroidalParameters parameters =
        poolParameters parameters |> List.filter (fun key -> key.Name <> ParamKeys.initialPoolSelectionKey.Name)
        |> fun keys -> keys @ [ParamKey.describe ParamKeys.toroidalModeKey]

    let private modeSupport expected original =
        let original = poolSupport original
        let initial = expected |> Option.defaultValue toroidalModeKind.Standard |> ToroidalMode.defaultForKind
        let hint = "Standard carries migration interval/count; Scan carries dwell time; Diffuse carries the grid diffusion seed."
        { original with
            Defaults = fun context ->
                original.Defaults context @ [ParameterBinding.create ParamKeys.toroidalModeKey initial]
                |> ParameterDefaults.select context
            Guidance = fun _ _ -> "ToroidalMode is one value containing a mode and its settings. Standard migrates members periodically; Scan cycles over lattice directions; Diffuse chooses a shared seeded direction. Each run-span entry is a complete mode configuration."
            EditorRules = ParameterRules.combine [original.EditorRules; Map.ofList [
                ParameterRules.create ParamKeys.toroidalModeKey []
                    (expected |> Option.map (fun mode -> $"This function requires {ToroidalModeKind.toString mode}. {hint}") |> Option.defaultValue hint)
                    (fun mode -> expected |> Option.forall (fun expected -> ToroidalMode.kind mode = expected))
                ParameterRules.minimum ParamKeys.sorterPoolCountKey 1 ]] }

    let toroidalSupport original = modeSupport None original

    let mutantPathGuidance =
        "MinPathCount applies only to new mutants. Starting members and surviving parents keep their current activation. " +
        "Each mutant compares suffix stages with the last active stage, starting at the final prefix stage. Zero enables every stage."

    let withMutantPaths (original: functionParameterSupport) =
        let paths = ModelGenerators.maxPaths
        { original with
            Defaults = ParameterDefaults.combine [original.Defaults; paths.Defaults]
            Guidance = fun defaults spans -> mutantPathGuidance + " " + original.Guidance defaults spans
            CombinationError = fun defaults spans ->
                match original.CombinationError defaults spans with
                | "" ->
                    try
                        paths.ValidateCombinations defaults spans
                        ""
                    with :? ArgumentException as error -> error.Message
                | error -> error }
        |> ParameterRules.withRules (Map.ofList [
            ParameterRules.create ParamKeys.minPathCountKey [] mutantPathGuidance (fun n -> n >= 0) ])

    let migrationParameters parameters = toroidalParameters parameters
    let scanParameters parameters = toroidalParameters parameters
    let diffuseParameters parameters = toroidalParameters parameters
    let migrationSupport original = modeSupport (Some toroidalModeKind.Standard) original
    let scanSupport original = modeSupport (Some toroidalModeKind.Scan) original
    let diffuseSupport original = modeSupport (Some toroidalModeKind.Diffuse) original

    // The editor specializes the contract as soon as the source is known. The
    // catalog also needs a declaration for incomplete projects and portable files.
    let private indelWeights = [ParamKeys.mutationRateKey; ParamKeys.insertionRateKey; ParamKeys.deletionRateKey]
    let private pairWeights = [ParamKeys.orthoRateKey; ParamKeys.paraRateKey]
    let private describeWeights keys = List.map ParamKey.describe keys
    let private rankerRate = ParamKey.describe ParamKeys.rankerMutationRateKey
    let private activationRate = ParamKey.describe ParamKeys.activatorMutationRateKey
    let private minimum = ParamKey.describe ParamKeys.minPathCountKey

    let private common =
        let weights = describeWeights actionWeights
        toroidalParameters msrsParameters |> List.filter (fun key -> weights |> List.exists (fun w -> key.Name = w.Name) |> not)

    let allToroidalParameters =
        toroidalParameters msufKParameters @ describeWeights indelWeights @
            [ParamKey.describe ParamKeys.excludeSelfCeKey; activationRate; minimum; rankerRate]

    let sourceSpecificKeys =
        let fixedKeys = common |> List.map _.Name |> Set.ofList
        allToroidalParameters |> List.map _.Name |> Set.ofList |> fun all -> Set.difference all fixedKeys

    let parametersFor (kind: sorterModelKind) =
        let encoding =
            match kind.Encoding with
            | sorterEncoding.Msce -> common @ describeWeights indelWeights @ [ParamKey.describe ParamKeys.excludeSelfCeKey]
            | sorterEncoding.Mssi -> common @ describeWeights pairWeights
            | sorterEncoding.Msrs -> toroidalParameters msrsParameters
            | sorterEncoding.Msuf4 | sorterEncoding.Msuf6 -> toroidalParameters requiredParameters
            | sorterEncoding.MsufK -> toroidalParameters msufKParameters
        let encoding = if kind.IsRanked then encoding @ [rankerRate] else encoding
        match kind.Activation with
        | activationKind.AllActive -> encoding
        | activationKind.BoundedInteger | activationKind.IndependentBoolean -> encoding @ [activationRate]
        | activationKind.PathThreshold -> encoding @ [minimum]

    // The version 1 contract and the encoding-specific aliases keep SorterEvalMeasure.
    let sourceParameters split kind =
        let keys = kind |> Option.map parametersFor |> Option.defaultValue allToroidalParameters
        if not split then keys else
        keys |> List.collect (fun key ->
            if key.Name = ParamKeys.sorterEvalMeasureKey.Name then
                [ParamKey.describe ParamKeys.sorterEvalLKey; ParamKey.describe ParamKeys.sorterEvalRKey]
            else [key])

    let private splitSupport (support: functionParameterSupport) =
        let rules = Map.ofList [
            for key, side in [ParamKeys.sorterEvalLKey, "left"; ParamKeys.sorterEvalRKey, "right"] do
                ParameterRules.create key [] $"Score parents, children and migrants in the {side} half of the grid. The right half includes any center column."
                    (fun value -> SorterEvalFunctions.fromCompactString value |> ignore; true) ]
        { support with EditorRules = ParameterRules.combine [Map.remove ParamKeys.sorterEvalMeasureKey.Name support.EditorRules; rules] }

    let private mutationDefaults _ =
        [ParameterBinding.create ParamKeys.mutationRateKey 1.
         ParameterBinding.create ParamKeys.insertionRateKey 0.
         ParameterBinding.create ParamKeys.deletionRateKey 0.
         ParameterBinding.create ParamKeys.excludeSelfCeKey true
         ParameterBinding.create ParamKeys.activatorMutationRateKey 0.01
         ParameterBinding.create ParamKeys.rankerMutationRateKey 0.01]

    let private mutationRules = Map.ofList [
        for key in indelWeights do
            ParameterRules.create key [] "Relative weight for replacing, inserting or deleting a CE. At least one weight must be positive."
                (fun n -> Double.IsFinite n && n >= 0.)
        ParameterRules.create ParamKeys.rankerMutationRateKey []
            "Probability per suffix unit of flipping exactly one uniformly chosen bit in its 64-bit rank. Lower ranks run first. Zero preserves existing ranks."
            (fun n -> Double.IsFinite n && n >= 0. && n <= 1.)
        ParameterRules.create ParamKeys.activatorMutationRateKey []
            "Probability per suffix entry of flipping a Boolean or stepping a bounded integer by one."
            (fun n -> Double.IsFinite n && n >= 0. && n <= 1.)
        ParameterRules.create ParamKeys.mutatorVariantKey ["V1"; "V2"] "Choose the encoding's mutation algorithm."
            (fun value -> value = "V1" || value = "V2") ]

    let private checkWeights defaults spans keys =
        let values = keys |> List.map (fun key -> inputValues key defaults spans)
        if values |> List.exists List.isEmpty then ""
        elif values |> List.forall (List.contains 0.) || not (Double.IsFinite (values |> List.sumBy List.max)) then
            let names = System.String.Join(", ", keys |> List.map (fun key -> string key.Name))
            $"Supply a finite positive sum of weights for every combination of {names}."
        else ""

    let sourceSupport split (kind: sorterModelKind option) =
        let encoding = kind |> Option.map _.Encoding
        let original =
            match encoding with
            | Some sorterEncoding.Msrs -> msrsSupport
            | Some sorterEncoding.MsufK | None -> msufKSupport
            | _ -> support
            |> toroidalSupport
        let rules =
            match encoding with
            | Some sorterEncoding.Msce | Some sorterEncoding.Msuf6 ->
                Map.ofList [ParameterRules.create ParamKeys.mutatorVariantKey ["V1"] "This encoding supports V1." ((=) "V1")]
            | Some sorterEncoding.Mssi ->
                Map.ofList [for key in pairWeights do
                                ParameterRules.create key [] "Relative weight for this permutation action. At least one of OrthoRate and ParaRate must be positive."
                                    (fun n -> Double.IsFinite n && n >= 0.)]
            | _ -> Map.empty
        let validate defaults spans =
            match original.CombinationError defaults spans with
            | "" ->
                let groups =
                    match encoding with
                    | Some sorterEncoding.Msce -> [indelWeights]
                    | Some sorterEncoding.Mssi -> [pairWeights]
                    | Some sorterEncoding.MsufK -> [actionWeights; seedWeights]
                    | None -> [indelWeights; actionWeights; seedWeights]
                    | _ -> [actionWeights]
                groups |> List.map (checkWeights defaults spans) |> List.tryFind ((<>) "") |> Option.defaultValue ""
            | error -> error
        let configured =
            { original with Defaults = ParameterDefaults.combine [original.Defaults; mutationDefaults]
                            CombinationError = validate
                            EditorRules = ParameterRules.combine [original.EditorRules; mutationRules; rules] }
        let support =
            match kind with
            | Some k when k.Activation <> activationKind.PathThreshold -> configured
            | _ -> withMutantPaths configured
        if split then splitSupport support else support
