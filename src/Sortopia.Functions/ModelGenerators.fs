namespace Sortopia.Functions

open System
open FSharp.UMX
open Sortopia.Core
open Sortopia.Runs
open Sortopia.Sorting
open Sortopia.Sorting.Catalog
open Sortopia.Sorting.Networks
open Sortopia.Models.Inputs
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Models.Sorting.Simple.Ce
open Sortopia.Models.Sorting.Simple.Si
open Sortopia.Models.Sorting.Simple.Rs
open Sortopia.Models.Sorting.Simple.Uf4
open Sortopia.Models.Sorting.Simple.Uf6
open Sortopia.Models.Sorting.Simple.UfK
open FunctionParameters

module internal ModelGenerators =
    // Stable catalog tokens live alongside their concrete constructors; no model-family dispatch is needed.
    let ordinaryConstructors = [
        "simple",
        { Ranked = false
          Name = "Simple"
          Parameters = []
          Description = "All generated suffix entries are enabled."
          Guidance = fun _ _ -> "The function fixes the algorithm and Simple model type. All suffix entries are enabled; no activator parameters are required. "
          ValidateCombinations = fun _ _ -> ()
          Defaults = fun _ -> []
          EditorRules = Map.empty
          Activation = fun _ _ -> activationGenerator.AllActive }
        "simple-r",
        { Ranked = false
          Name = "SimpleR"
          Parameters = [ParamKey.describe ParamKeys.aMaxKey; ParamKey.describe ParamKeys.aInitialKey]
          Description = "Every suffix activator starts at AInitial, within [-AMax, AMax]; only positive activators enable entries."
          Guidance = fun _ _ -> "The function fixes the algorithm and SimpleR model type. AInitial sets every suffix activator's starting value and must be within [-AMax, AMax]. Only positive activators enable entries. "
          ValidateCombinations = fun defaults spans ->
              let values key = inputValues key defaults spans
              for initial in values ParamKeys.aInitialKey do
                  for maximum in values ParamKeys.aMaxKey do
                      if int64 initial < -int64 maximum || int64 initial > int64 maximum then
                          invalidArg "AInitial" "AInitial must be within [-AMax, AMax] for every parameter combination."
          Defaults = fun _ -> [ParameterBinding.create ParamKeys.aMaxKey 1; ParameterBinding.create ParamKeys.aInitialKey 0]
          EditorRules = [
              ParameterRules.minimum ParamKeys.aMaxKey 0
              ParameterRules.create ParamKeys.aInitialKey []
                  "Starting value for every SimpleR suffix activator; must be within [-AMax, AMax]. Only positive activators enable entries." (fun _ -> true)
          ] |> Map.ofList
          Activation = fun parameters _ ->
              activationGenerator.BoundedInteger (required ParamKeys.aMaxKey parameters, required ParamKeys.aInitialKey parameters) }
        "simple-s",
        { Ranked = false
          Name = "SimpleS"
          Parameters = [ParamKey.describe ParamKeys.activationProbabilityKey]
          Description = "ActivationProbability controls Boolean suffix activators."
          Guidance = fun _ _ -> "The function fixes the algorithm and SimpleS model type. ActivationProbability controls Boolean suffix activators. "
          ValidateCombinations = fun _ _ -> ()
          Defaults = fun _ -> [ParameterBinding.create ParamKeys.activationProbabilityKey 0.5]
          EditorRules = [ParameterRules.create ParamKeys.activationProbabilityKey []
                            "Enter a probability between 0 and 1 (SimpleS only)."
                            (fun value -> Double.IsFinite value && value >= 0. && value <= 1.)] |> Map.ofList
          Activation = fun parameters _ ->
              activationGenerator.IndependentBoolean (required ParamKeys.activationProbabilityKey parameters) } ]

    let maxPathsName = "simple-s-max-paths"

    // Frozen runs generated before MinPathCount always used the exact maximum.
    let legacyMaxPaths =
        { Ranked = false
          Name = "SimpleS MaxPaths"
          Parameters = []
          Description = "Require the maximum path count with the last active stage, starting at the end of the prefix."
          Guidance = fun _ _ -> "SimpleS MaxPaths compares each suffix stage with the last active stage, starting with the final prefix stage. Without a prefix, the first suffix stage stays active. MSCE activates whole groups of disjoint CEs. "
          ValidateCombinations = fun _ _ -> ()
          Defaults = fun _ -> []
          EditorRules = Map.empty
          Activation = fun _ width -> activationGenerator.PathThreshold (Stage.getMaxPairPathCount width) }

    let private pathWidths defaults spans =
        [ for width in inputValues ParamKeys.channelCountKey defaults spans do yield width * 1<channelCount>
          for prefix in inputValues ParamKeys.prefixLibIdKey defaults spans do yield prefix.ChannelCount ]
        |> List.distinct

    let private pathGuidance defaults spans =
        let limit =
            match pathWidths defaults spans with
            | [] -> ""
            | widths ->
                let width = List.min widths
                let maximum = Stage.getMaxPairPathCount width
                if widths.Length = 1 then $"The maximum for {width} channels is {maximum}. "
                else $"The highest threshold valid for every selected width is {maximum}. "
        "SimpleS MaxPaths requires at least MinPathCount paths with the last active stage, starting with the final prefix stage. Without a prefix, the first suffix stage stays active. "
        + limit + "Mutation recalculates this selection. MSCE activates whole groups of disjoint CEs. "

    let maxPaths =
        { Ranked = false
          Name = "SimpleS MaxPaths"
          Parameters = [ParamKey.describe ParamKeys.minPathCountKey]
          Description = "Require MinPathCount paths with the last active stage, starting at the end of the prefix."
          Guidance = pathGuidance
          ValidateCombinations = fun defaults spans ->
              match inputValues ParamKeys.minPathCountKey defaults spans with
              | [] -> ()
              | counts ->
                  let highest = List.max counts * 1<stagePathCount>
                  for width in pathWidths defaults spans do sorterModel.validateMinPathCount width highest
          Defaults = fun context ->
              let width = ParameterDefaults.suppliedWidth context |> Option.filter (fun n -> n <= Int32.MaxValue / 4) |> Option.defaultValue 8
              let maximum = Stage.getMaxPairPathCount (width * 1<channelCount>)
              [ParameterBinding.create ParamKeys.minPathCountKey (int maximum)]
          EditorRules = [ParameterRules.create ParamKeys.minPathCountKey []
                            "Minimum paths between successive active stages, inclusive. Enter a whole number of 0 or greater. Zero enables every stage."
                            (fun value -> value >= 0)] |> Map.ofList
          Activation = fun parameters _ ->
              let minimum = required ParamKeys.minPathCountKey parameters * 1<stagePathCount>
              activationGenerator.PathThreshold minimum }

    let constructors = ordinaryConstructors @ [maxPathsName, maxPaths]

    let rankedConstructors =
        constructors |> List.map (fun (name, recipe) ->
            let label = recipe.Name.Replace("Simple", "Ranked")
            let description = "Every suffix unit starts with an evenly spaced unsigned 64-bit rank. Increasing rank determines the order, with ties broken by original index. "
            name.Replace("simple", "ranked"),
            { recipe with Ranked = true; Name = label
                          Description = description + recipe.Description
                          Guidance = fun defaults spans ->
                              description + (recipe.Guidance defaults spans).Replace("Simple", "Ranked") })

    let keys source (algorithm: encodingRecipe) (constructor: activationRecipe) = [
        (match source with modelPrefixMode.CatalogPrefix -> ParamKey.describe ParamKeys.prefixLibIdKey | modelPrefixMode.NoPrefix -> ParamKey.describe ParamKeys.channelCountKey)
        yield! constructor.Parameters
        ParamKey.describe ParamKeys.rngTypeKey; ParamKey.describe ParamKeys.sorterSuccessFractionKey
        ParamKey.describe ParamKeys.sorterCountKey; ParamKey.describe ParamKeys.replKey
        yield! algorithm.Parameters ]

    let private description algorithm details source (constructor: activationRecipe) =
        let prefix = match source with
                     | modelPrefixMode.CatalogPrefix -> "with a fixed library prefix and a generated suffix"
                     | modelPrefixMode.NoPrefix -> "with no fixed prefix"
        $"Generate {constructor.Name} {algorithm} sorter models {prefix}. SorterSuccessFraction selects a provisional 50%%, 90%%, or 99%% whole-network success target; channel count, prefix depth, and algorithm determine the suffix stage budget. Custom weights and inactive entries can change the actual success rate. {constructor.Description}{details} Repl selects a reproducible batch."

    let private configuration source parameters =
        let width, prefix =
            match source with
            | modelPrefixMode.CatalogPrefix ->
                let library = required ParamKeys.prefixLibIdKey parameters
                let prefix = SorterDataParse.getCeArrayFromPrefixLib library |> Option.defaultWith (fun () -> invalidArg "PrefixLibId" "The prefix is unavailable.")
                library.ChannelCount, prefix
            | modelPrefixMode.NoPrefix -> required ParamKeys.channelCountKey parameters |> UMX.tag<channelCount>, [||]
        let rng = required ParamKeys.rngTypeKey parameters |> RngType.fromString |> RngFactory.create
        rng, width, prefix
    let private ops (value: opsWeights) = OpsGenerationProbabilities.fromWeights value.Ortho value.Para value.SelfReflection
    let private unfolding parameters = (required ParamKeys.unfoldingWeightsKey parameters).Levels |> List.map ops
    let private unfoldingRates parameters =
        OpsGenerationProbabilities.fromWeights (required ParamKeys.orthoGenRateKey parameters)
            (required ParamKeys.paraGenRateKey parameters) (required ParamKeys.selfSymGenRateKey parameters)

    let private unfoldingKeys = [ParamKeys.orthoGenRateKey; ParamKeys.paraGenRateKey; ParamKeys.selfSymGenRateKey]
    let private seedKeys = [ParamKeys.seedOrthoGenRateKey; ParamKeys.seedParaGenRateKey; ParamKeys.seedSelfSymGenRateKey]

    let private validateGroup rateKeys defaults spans =
        // A Cartesian product contains an all-zero choice exactly when each input contains zero.
        if rateKeys |> List.forall (fun key -> inputValues key defaults spans |> List.contains 0.) then
            let names = rateKeys |> List.map (fun key -> string key.Name) |> String.concat ", "
            invalidArg "rates" $"At least one of {names} must be positive for every parameter combination."
    let private validateRates _ _ defaults spans = validateGroup unfoldingKeys defaults spans

    let private rateRules keys hint =
        keys |> List.map (fun key ->
            ParameterRules.create key [] hint (fun value -> Double.IsFinite value && value >= 0.))
        |> Map.ofList
    let models source (algorithm: encodingRecipe) (constructor: activationRecipe) parameters =
        let rng, width, prefix = configuration source parameters
        let stages = algorithm.SuffixStages source parameters
        let encoding = algorithm.Create rng width prefix stages parameters
        let make = if constructor.Ranked then sorterModelGen.createRanked else sorterModelGen.create
        let generator = make encoding (constructor.Activation parameters width)
        let count = required ParamKeys.sorterCountKey parameters
        let first = int64 (required ParamKeys.replKey parameters) * int64 count |> int
        SorterModelGen.makeSorterModelSetFromIndexSpan (Guid.NewGuid() |> UMX.tag) (UMX.tag first) (UMX.tag count) generator |> sortopiaStorageData.SorterModelSet

    let private equalOps : opsWeights = { Ortho = 1.; Para = 1.; SelfReflection = 1. }
    let private weightGuidance = "Mode weights are shared by every stage; UF6 has separate seed and unfolding-level weights. Every width and unfolding span combination must be compatible."

    // Names and versions are persisted identities. Each entry owns its validation and presentation policy.
    let algorithms : encodingRecipe list = [
        let modelType = sorterEncoding.Msce
        { Name = "msce"
          Parameters = [ParamKey.describe ParamKeys.excludeSelfCeKey]
          Version = "2"
          Description = description "compare-exchange (MSCE)" ""
          CombinationError = ModelGenerationSupport.combinationError modelType (fun _ _ _ _ -> ())
          ParameterSupport = ModelGenerationSupport.create modelType 8
              (fun _ -> [ParameterBinding.create ParamKeys.excludeSelfCeKey true]) weightGuidance
          SuffixStages = ModelGenerationSupport.suffixStages modelType
          Create = fun rng width prefix stages parameters ->
              MsceRandGen.create rng width prefix stages (required ParamKeys.excludeSelfCeKey parameters |> UMX.tag)
              |> SmmMsceRandGen }
        let modelType = sorterEncoding.Mssi
        { Name = "mssi"
          Parameters = []
          Version = "2"
          Description = description "self-inverse (MSSI)" ""
          CombinationError = ModelGenerationSupport.combinationError modelType (fun _ _ _ _ -> ())
          ParameterSupport = ModelGenerationSupport.create modelType 8 (fun _ -> []) weightGuidance
          SuffixStages = ModelGenerationSupport.suffixStages modelType
          Create = fun rng width prefix stages _ ->
              MssiRandGen.create rng width prefix stages |> SmmMssiRandGen }
        let modelType = sorterEncoding.Msrs
        { Name = "msrs"
          Parameters = [ParamKey.describe ParamKeys.stageWeightsKey]
          // Separate the longer suffixes from cached models generated with the original budget.
          Version = "3"
          Description = description "reflection-symmetric (MSRS)" ""
          CombinationError = ModelGenerationSupport.combinationError modelType (fun _ _ _ _ -> ())
          ParameterSupport = ModelGenerationSupport.create modelType 8
              (fun _ -> [ParameterBinding.create ParamKeys.stageWeightsKey equalOps]) weightGuidance
          SuffixStages = ModelGenerationSupport.suffixStages modelType
          Create = fun rng width prefix stages parameters ->
              MsrsRandGen.create rng width prefix stages (required ParamKeys.stageWeightsKey parameters |> ops)
              |> SmmMsrsRandGen }
        let modelType = sorterEncoding.Msuf4
        let unfoldingRules = rateRules unfoldingKeys
                                "OrthoGenRate, ParaGenRate, and SelfSymGenRate are normalized together for each unfolding step. Use finite nonnegative weights with a positive sum. MSUF4 also uses these weights for its seed."
        { Name = "msuf4"
          Parameters = [ParamKey.describe ParamKeys.orthoGenRateKey; ParamKey.describe ParamKeys.paraGenRateKey; ParamKey.describe ParamKeys.selfSymGenRateKey]
          // v7 separates generation weights from mutation weights; v6 suffix capacity is retained.
          Version = "7"
          Description = description "4-channel seed unfolding (MSUF4)"
              " OrthoGenRate, ParaGenRate, and SelfSymGenRate are normalized together and used for the seed and every unfolding level. The channel count determines the number of levels."
          CombinationError = ModelGenerationSupport.combinationError modelType validateRates
          ParameterSupport = fun includeTests source constructorGuidance ->
              ModelGenerationSupport.create modelType 8
                  (fun _ -> [ParameterBinding.create ParamKeys.orthoGenRateKey 1.; ParameterBinding.create ParamKeys.paraGenRateKey 1.; ParameterBinding.create ParamKeys.selfSymGenRateKey 1.])
                  "OrthoGenRate, ParaGenRate, and SelfSymGenRate are normalized together and reused for the seed and every unfolding level. At least one rate must be positive. The channel count determines the unfolding levels: 4 channels need zero, 8 need one, 16 need two, and so on."
                  includeTests source constructorGuidance
              |> ParameterRules.withRules unfoldingRules
          SuffixStages = ModelGenerationSupport.suffixStages modelType
          Create = fun rng width prefix stages parameters ->
              let rates = unfoldingRates parameters
              let levels = Msuf4RandGen.unfoldingWidths (int width) |> List.map (fun _ -> rates)
              Msuf4RandGen.create rng width prefix stages rates levels |> SmmMsuf4RandGen }
        let modelType = sorterEncoding.Msuf6
        { Name = "msuf6"
          Parameters = [ParamKey.describe ParamKeys.seed6WeightsKey; ParamKey.describe ParamKeys.unfoldingWeightsKey]
          Version = "2"
          Description = description "6-channel seed unfolding (MSUF6)" ""
          CombinationError = ModelGenerationSupport.combinationError modelType (fun widthKey widths defaults spans ->
              let values key = inputValues key defaults spans
              for weights in values ParamKeys.unfoldingWeightsKey do
                  for width in widths do
                      let levels = Msuf6RandGen.unfoldingWidths width
                      if weights.Levels.Length <> levels.Length then
                          invalidArg "UnfoldingWeights" $"{widthKey} has {width} channels: {SorterEncoding.toString modelType} needs {levels.Length} unfolding levels, but UnfoldingWeights has {weights.Levels.Length}. These levels repeat in every stage. All width and weight span combinations must match.")
          ParameterSupport = ModelGenerationSupport.create modelType 12
              (fun width ->
                  // Partial defaults can contain an incompatible width; leave validation to InputError.
                  let rec levels size = if size >= int64 width then 0 else 1 + levels (size * 2L)
                  [ ParameterBinding.create ParamKeys.seed6WeightsKey
                        { Ortho1 = 1.; Ortho2 = 1.; Para1 = 1.; Para2 = 1.; Para3 = 1.; Para4 = 1.; SelfReflection = 1. }
                    ParameterBinding.create ParamKeys.unfoldingWeightsKey { Levels = List.replicate (levels 6L) equalOps } ]) weightGuidance
          SuffixStages = ModelGenerationSupport.suffixStages modelType
          Create = fun rng width prefix stages parameters ->
              let seed = required ParamKeys.seed6WeightsKey parameters
              let probabilities = Seed6GenerationProbabilities.fromWeights seed.Ortho1 seed.Ortho2 seed.Para1 seed.Para2 seed.Para3 seed.Para4 seed.SelfReflection
              Msuf6RandGen.create rng width prefix stages probabilities (unfolding parameters) |> SmmMsuf6RandGen }
        let modelType = sorterEncoding.MsufK
        let guidance =
            "SeedOrthoGenRate, SeedParaGenRate and SeedSelfSymGenRate weight the MSRS seed. OrthoGenRate, ParaGenRate and SelfSymGenRate independently weight each unfolding step. Sortopia picks the smallest even seed of at least four channels. For 20 channels the seed has 10 channels and unfolds once. For 18 channels there is no unfolding."
        { Name = "msuf_k"
          Parameters = List.map ParamKey.describe (seedKeys @ unfoldingKeys)
          Version = "2"
          Description = description "MSRS seed unfolding (MSUF_K)" (" " + guidance)
          CombinationError = ModelGenerationSupport.combinationError modelType (fun _ _ defaults spans ->
              validateGroup seedKeys defaults spans
              validateGroup unfoldingKeys defaults spans)
          ParameterSupport = fun includeTests source constructorGuidance ->
              let support =
                  ModelGenerationSupport.create modelType 8
                      (fun _ -> (seedKeys @ unfoldingKeys) |> List.map (fun key -> ParameterBinding.create key 1.))
                      guidance includeTests source constructorGuidance
                  |> ParameterRules.withRules unfoldingRules
                  |> ParameterRules.withRules (rateRules seedKeys
                      "MSRS seed generation weight. The three Seed generation weights are normalized together. Use finite nonnegative weights with a positive sum.")
              { support with
                  Preview = fun parameters ->
                    let width =
                        match source with
                        | modelPrefixMode.NoPrefix -> required ParamKeys.channelCountKey parameters
                        | modelPrefixMode.CatalogPrefix -> int (required ParamKeys.prefixLibIdKey parameters).ChannelCount
                    support.Preview parameters @ [
                        { Key = "SeedWidth"; Label = "MSRS seed width"; Value = parameterValue.IntegerValue (MsufK.seedWidth width)
                          Hint = "The smallest even seed of at least four channels that doubles to the final width." }
                        { Key = "UnfoldingSteps"; Label = "Unfolding steps"; Value = parameterValue.IntegerValue (MsufK.unfoldingWidths width).Length
                          Hint = "Each unfolding step doubles the previous width." } ] }
          SuffixStages = ModelGenerationSupport.suffixStages modelType
          Create = fun rng width prefix stages parameters ->
              let seed = OpsGenerationProbabilities.fromWeights (required ParamKeys.seedOrthoGenRateKey parameters)
                             (required ParamKeys.seedParaGenRateKey parameters) (required ParamKeys.seedSelfSymGenRateKey parameters)
              MsufKRandGen.create rng width prefix stages seed (unfoldingRates parameters) |> SmmMsufKRandGen } ]

    // Existing sealed projects stored the seed as one StageWeights value.
    let legacyMsufK =
        let current = algorithms |> List.find (fun algorithm -> algorithm.Name = "msuf_k")
        { current with
            Version = "1"
            Parameters = ParamKey.describe ParamKeys.stageWeightsKey :: List.map ParamKey.describe unfoldingKeys
            Create = fun rng width prefix stages parameters ->
                MsufKRandGen.create rng width prefix stages (required ParamKeys.stageWeightsKey parameters |> ops)
                    (unfoldingRates parameters) |> SmmMsufKRandGen }

    /// A copy query has parameter descriptors, not a model selection. Ask each owner only for its keys.
    let sourceDefaults (context: parameterDefaultContext) =
        let fromOwner (keys: paramKeyDescriptor list) provider =
            let names = keys |> List.map _.Name |> Set.ofList
            let missing = context.Missing |> List.filter (fun key -> Set.contains key.Name names)
            if missing.IsEmpty then [] else provider { context with Missing = missing }
        [ for algorithm in algorithms do
              let support = algorithm.ParameterSupport false modelPrefixMode.NoPrefix (fun _ _ -> "")
              yield! fromOwner algorithm.Parameters support.Defaults
          for _, constructor in constructors do
              yield! fromOwner constructor.Parameters constructor.Defaults ]
        |> ParameterDefaults.select context

    let sourceRules =
        [ for algorithm in algorithms do
              let support = algorithm.ParameterSupport false modelPrefixMode.NoPrefix (fun _ _ -> "")
              yield ParameterRules.forKeys algorithm.Parameters support.EditorRules
          for _, constructor in constructors do
              yield ParameterRules.forKeys constructor.Parameters constructor.EditorRules ]
        |> ParameterRules.combine
