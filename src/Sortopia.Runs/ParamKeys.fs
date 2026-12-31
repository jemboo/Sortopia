namespace Sortopia.Runs

open System
open System.Globalization
open FSharp.UMX
open Sortopia.Sorting.Catalog
open Sortopia.Sorting
open Sortopia.Evaluation.Sgd

[<Measure>] type paramKeyName

/// The persisted name and string conversions for one parameter.
type paramKey<'value> =
    { Name: string<paramKeyName>
      TryParse: string -> 'value option
      Format: 'value -> string }

type paramKeyDescriptor = { Name: string<paramKeyName>; ValueType: parameterValueType }

module ParamKey =

    let describe (key: paramKey<'value>) = { Name = key.Name; ValueType = ParameterValue.typeFor typeof<'value> }

    let create (name: string) tryParse format =
        { Name = UMX.tag<paramKeyName> name; TryParse = tryParse; Format = format }

    let text name = create name Some id

    let private parsed (success, value) =
        if success then Some value else None

    let private invariant = CultureInfo.InvariantCulture

    let integer name =
        create name
            (fun s -> Int32.TryParse(s, NumberStyles.Integer, invariant) |> parsed)
            (fun value -> value.ToString(invariant))

    let unsigned64 name =
        create name
            (fun s -> UInt64.TryParse(s, NumberStyles.Integer, invariant) |> parsed)
            (fun value -> value.ToString(invariant))

    let floating name =
        create name
            (fun s -> Double.TryParse(s, NumberStyles.Float, invariant) |> parsed)
            (fun value -> value.ToString("R", invariant))

    let boolean name =
        create name (fun s -> Boolean.TryParse(s) |> parsed) string

    let guid name =
        create name (fun s -> Guid.TryParse(s) |> parsed) (fun value -> value.ToString("D"))

    let sorterLibraryId name = create name (ParameterValue.tryParse parameterValueType.SorterLibId >> Option.bind ParameterValue.tryGet<sorterLibId>) SorterLibId.toString
    let prefixLibraryId name = create name (ParameterValue.tryParse parameterValueType.PrefixLibId >> Option.bind ParameterValue.tryGet<prefixLibId>) PrefixLibId.toString
    let mergeLibraryId name = create name (ParameterValue.tryParse parameterValueType.MergeLibId >> Option.bind ParameterValue.tryGet<mergeLibId>) MergeLibId.toString
    let opsWeights name = create name (ParameterValue.tryParse parameterValueType.OpsWeights >> Option.bind ParameterValue.tryGet<opsWeights>) GenerationWeights.formatOps
    let seed6Weights name = create name (ParameterValue.tryParse parameterValueType.Seed6Weights >> Option.bind ParameterValue.tryGet<seed6Weights>) GenerationWeights.formatSeed6
    let unfoldingWeights name = create name (ParameterValue.tryParse parameterValueType.UnfoldingWeights >> Option.bind ParameterValue.tryGet<unfoldingWeights>) GenerationWeights.formatUnfolding


module ParamKeys =
    let sorterSuccessFractionKey = ParamKey.create "SorterSuccessFraction"
                                    (ParameterValue.tryParse parameterValueType.SorterSuccessFraction >> Option.bind ParameterValue.tryGet<sorterSuccessFraction>)
                                    SorterSuccessFraction.toString
    let stageWeightsKey = ParamKey.opsWeights "StageWeights"
    let seed4WeightsKey = ParamKey.opsWeights "Seed4Weights"
    let seed6WeightsKey = ParamKey.seed6Weights "Seed6Weights"
    let unfoldingWeightsKey = ParamKey.unfoldingWeights "UnfoldingWeights"
    let setupCompletedKey = ParamKey.boolean "SetupCompleted"
    let sortableTestsModuleKey = ParamKey.text "SortableTestsModule"
    let sorterEvalModuleKey = ParamKey.text "SorterEvalModule"
    let adjustCeLengthFrequencyKey = ParamKey.integer "AdjustCeLengthFrequency"
    let activationProbabilityKey = ParamKey.floating "ActivationProbability"
    let minPathCountKey = ParamKey.integer "MinPathCount"
    let controlledSeedAMaxKey = ParamKey.integer "ControlledSeedAMax"
    let aMaxKey = ParamKey.integer "AMax"
    let aInitialKey = ParamKey.integer "AInitial"
    let rankerMutationRateKey = ParamKey.floating "RankerMutationRate"
    let activatorMutationRateKey = ParamKey.floating "ActivatorMutationRate"
    let ceLengthKey = ParamKey.integer "CeLength"
    let codeModKey = ParamKey.text "CodeModKey"
    let collectSortableTestsKey = ParamKey.boolean "CollectSortableTests"
    let deletionRateKey = ParamKey.floating "DeletionRate"
    let distinctSorterHashesKey = ParamKey.create "DistinctSorterHashes" DistinctSorterHashes.tryParse DistinctSorterHashes.toString
    let toroidalModeKey = ParamKey.create "ToroidalMode" ToroidalMode.tryParse ToroidalMode.toString
    let elapsedTimeKey = ParamKey.text "ElapsedTime"
    let excludeSelfCeKey = ParamKey.boolean "ExcludeSelfCe"
    let generationCurrentKey = ParamKey.integer "GenerationCurrent"
    let sourceGenerationKey = ParamKey.integer "SourceGeneration"
    let generationCountKey = ParamKey.integer "GenerationCount"
    let generationFirstKey = ParamKey.integer "GenerationFirst"
    let generationIntervalCountKey = ParamKey.integer "GenerationIntervalCount"
    let generationIntervalLastKey = ParamKey.integer "GenerationIntervalLast"
    let generationsPerMergedSetKey = ParamKey.integer "GenerationsPerMergedSet"
    let generationsPerSubsetKey = ParamKey.integer "GenerationsPerSubset"
    let idKey = ParamKey.guid "Id"
    let initialPoolSeedKey = ParamKey.integer "InitialPoolSeed"
    let initialSorterSelectionKey = ParamKey.create "InitialSorterSelection" InitialSorterSelection.tryParse InitialSorterSelection.toString
    let initialPoolSelectionKey = ParamKey.create "InitialPoolSelection" InitialPoolSelection.tryParse InitialPoolSelection.toString
    let initialSorterEvalMeasureKey = ParamKey.text "InitialSorterEvalMeasure"
    let initialSorterModelCountKey = ParamKey.integer "InitialSorterModelCount"
    let initialSorterCountKey = ParamKey.integer "InitialSorterCount"
    let insertionRateKey = ParamKey.floating "InsertionRate"
    let latticeDistanceKey = ParamKey.integer "LatticeDistance"
    let maxOrbitKey = ParamKey.integer "MaxOrbit"
    let mergeDimensionKey = ParamKey.integer "MergeDimension"
    let mergeLibIdKey = ParamKey.mergeLibraryId "MergeLibId"
    let mergeSuffixTypeKey = ParamKey.text "MergeSuffixType"
    let messageKey = ParamKey.text "Message"
    let modificationRateKey = ParamKey.floating "ModificationRate"
    let mutationModKey = ParamKey.integer "MutationMod"
    let mutationRateKey = ParamKey.floating "MutationRate"
    let mutatorParamsKey = ParamKey.text "MutatorParams"
    let mutatorVariantKey = ParamKey.text "MutatorVariantKey"
    let orthoGenRateKey = ParamKey.floating "OrthoGenRate"
    let orthoRateKey = ParamKey.floating "OrthoRate"
    let paraGenRateKey = ParamKey.floating "ParaGenRate"
    let paraRateKey = ParamKey.floating "ParaRate"
    let parentSorterFractionKey = ParamKey.floating "ParentSorterFraction"
    let partitionCountKey = ParamKey.integer "PartitionCount"
    let prefixLibIdKey = ParamKey.prefixLibraryId "PrefixLibId"
    let prioritizeNewMutantsKey = ParamKey.boolean "PrioritizeNewMutants"
    let queryNameKey = ParamKey.text "QueryName"
    let replKey = ParamKey.integer "Repl"
    let replSpanKey = ParamKey.integer "ReplSpan"
    let rngTypeKey = ParamKey.text "RngType"
    let runFinishedKey = ParamKey.boolean "RunFinished"
    let seedModificationRateKey = ParamKey.floating "SeedModificationRate"
    let seedOrthoGenRateKey = ParamKey.floating "SeedOrthoGenRate"
    let seedParaGenRateKey = ParamKey.floating "SeedParaGenRate"
    let seedSelfSymGenRateKey = ParamKey.floating "SeedSelfSymGenRate"
    let seedOrthoRateKey = ParamKey.floating "SeedOrthoRate"
    let seedParaRateKey = ParamKey.floating "SeedParaRate"
    let seedSelfSymRateKey = ParamKey.floating "SeedSelfSymRate"
    let seedSorterPoolSelectionTypeKey = ParamKey.text "SeedPoolSorterSelectionType"
    let seedSossKey = ParamKey.unsigned64 "SeedSoss"
    let selectedSorterPoolCountKey = ParamKey.integer "SelectedSorterPoolCount"
    let selfSymGenRateKey = ParamKey.floating "SelfSymGenRate"
    let selfSymRateKey = ParamKey.floating "SelfSymRate"
    let setupParametersIdKey = ParamKey.guid "SetupParametersId"
    let setupSorterModelSetIdKey = ParamKey.guid "SetupSorterModelSetId"
    let setupSorterPoolBinsSetSeriesIdKey = ParamKey.guid "SetupSorterPoolBinsSetSeriesId"
    let setupSorterPoolSetHistoryIdKey = ParamKey.guid "SetupSorterPoolSetHistoryId"
    let setupSorterPoolSetIdKey = ParamKey.guid "SetupSorterPoolSetId"
    let setupSorterPoolSetSummarySetIdKey = ParamKey.guid "SetupSorterPoolSetSummarySetId"
    let setupSorterSetEvalIdKey = ParamKey.guid "SetupSorterSetEvalId"
    let setupSorterSetIdKey = ParamKey.guid "SetupSorterSetId"
    let sortableCountKey = ParamKey.integer "SortableCount"
    let sortableDataFormatKey = ParamKey.text "SortableDataFormat"
    let sortedFractionForSizeCutoffKey = ParamKey.floating "SortedFractionForSizeCutoff"
    let sorterChildCountKey = ParamKey.integer "SorterChildCount"
    let sorterCountCycleKey = ParamKey.integer "SorterCountCycle"
    let sorterCountCycleMultiplierKey = ParamKey.floating "SorterCountCycleMultiplier"
    let sorterCountKey = ParamKey.integer "SorterCount"
    let sorterCountPerPoolKey = ParamKey.integer "SorterCountPerPool"
    let sorterEvalMeasureInitialKey = ParamKey.text "SorterEvalMeasureInitial"
    let sorterEvalMeasureKey = ParamKey.text "SorterEvalMeasure"
    let sorterEvalLKey = ParamKey.text "SorterEval_L"
    let sorterEvalRKey = ParamKey.text "SorterEval_R"
    let sorterEvalTypeKey = ParamKey.text "SorterEvalType"
    let sorterLibIdKey = ParamKey.sorterLibraryId "SorterLibId"
    let sorterLibVariantKey = ParamKey.text "SorterLibVariant"
    let sorterParentCountKey = ParamKey.integer "SorterParentCount"
    let sorterPoolCountKey = ParamKey.integer "SorterPoolCount"
    let sorterPoolLatticeWidthKey = ParamKey.integer "SorterPoolLatticeWidth"
    let sorterPoolLatticeHeightKey = ParamKey.integer "SorterPoolLatticeHeight"
    let sorterPoolExpansionRateKey = ParamKey.integer "SorterPoolExpansionRate"
    let sorterPoolMeasureKey = ParamKey.text "SorterPoolMeasure"
    let sorterPoolSelectionIntervalsKey = ParamKey.text "SorterPoolSelectionIntervals"
    let channelCountKey = ParamKey.integer "ChannelCount"
    let stageLengthKey = ParamKey.integer "StageLength"
    let startingReplKey = ParamKey.integer "StartingRepl"
    let textReportNameKey = ParamKey.text "TextReportName"
    let trackGenealogyKey = ParamKey.boolean "TrackGenealogy"
    let lifespanKey = ParamKey.integer "Lifespan"
    let snapshotIntervalKey = ParamKey.integer "SnapshotInterval"

    /// Older runs omit Lifespan. Read them as unlimited without inserting a
    /// binding, which would change the identity of their saved parameters.
    let hasImplicitDefault name = name = lifespanKey.Name

    /// Metadata comes from the same typed keys used by execution code.
    let all = [
        ParamKey.describe trackGenealogyKey
        ParamKey.describe lifespanKey
        ParamKey.describe snapshotIntervalKey
        ParamKey.describe sorterSuccessFractionKey
        ParamKey.describe stageWeightsKey
        ParamKey.describe seed4WeightsKey
        ParamKey.describe seed6WeightsKey
        ParamKey.describe unfoldingWeightsKey
        ParamKey.describe setupCompletedKey
        ParamKey.describe sortableTestsModuleKey
        ParamKey.describe sorterEvalModuleKey
        ParamKey.describe adjustCeLengthFrequencyKey
        ParamKey.describe activationProbabilityKey
        ParamKey.describe minPathCountKey
        ParamKey.describe controlledSeedAMaxKey
        ParamKey.describe aMaxKey
        ParamKey.describe aInitialKey
        ParamKey.describe rankerMutationRateKey
        ParamKey.describe activatorMutationRateKey
        ParamKey.describe ceLengthKey
        ParamKey.describe codeModKey
        ParamKey.describe collectSortableTestsKey
        ParamKey.describe deletionRateKey
        ParamKey.describe distinctSorterHashesKey
        ParamKey.describe toroidalModeKey
        ParamKey.describe elapsedTimeKey
        ParamKey.describe excludeSelfCeKey
        ParamKey.describe generationCurrentKey
        ParamKey.describe sourceGenerationKey
        ParamKey.describe generationCountKey
        ParamKey.describe generationFirstKey
        ParamKey.describe generationIntervalCountKey
        ParamKey.describe generationIntervalLastKey
        ParamKey.describe generationsPerMergedSetKey
        ParamKey.describe generationsPerSubsetKey
        ParamKey.describe idKey
        ParamKey.describe initialPoolSeedKey
        ParamKey.describe initialSorterSelectionKey
        ParamKey.describe initialPoolSelectionKey
        ParamKey.describe initialSorterEvalMeasureKey
        ParamKey.describe initialSorterModelCountKey
        ParamKey.describe initialSorterCountKey
        ParamKey.describe insertionRateKey
        ParamKey.describe latticeDistanceKey
        ParamKey.describe maxOrbitKey
        ParamKey.describe mergeDimensionKey
        ParamKey.describe mergeLibIdKey
        ParamKey.describe mergeSuffixTypeKey
        ParamKey.describe messageKey
        ParamKey.describe modificationRateKey
        ParamKey.describe mutationModKey
        ParamKey.describe mutationRateKey
        ParamKey.describe mutatorParamsKey
        ParamKey.describe mutatorVariantKey
        ParamKey.describe orthoGenRateKey
        ParamKey.describe orthoRateKey
        ParamKey.describe paraGenRateKey
        ParamKey.describe paraRateKey
        ParamKey.describe parentSorterFractionKey
        ParamKey.describe partitionCountKey
        ParamKey.describe prefixLibIdKey
        ParamKey.describe prioritizeNewMutantsKey
        ParamKey.describe queryNameKey
        ParamKey.describe replKey
        ParamKey.describe replSpanKey
        ParamKey.describe rngTypeKey
        ParamKey.describe runFinishedKey
        ParamKey.describe seedModificationRateKey
        ParamKey.describe seedOrthoGenRateKey
        ParamKey.describe seedParaGenRateKey
        ParamKey.describe seedSelfSymGenRateKey
        ParamKey.describe seedOrthoRateKey
        ParamKey.describe seedParaRateKey
        ParamKey.describe seedSelfSymRateKey
        ParamKey.describe seedSorterPoolSelectionTypeKey
        ParamKey.describe seedSossKey
        ParamKey.describe selectedSorterPoolCountKey
        ParamKey.describe selfSymGenRateKey
        ParamKey.describe selfSymRateKey
        ParamKey.describe setupParametersIdKey
        ParamKey.describe setupSorterModelSetIdKey
        ParamKey.describe setupSorterPoolBinsSetSeriesIdKey
        ParamKey.describe setupSorterPoolSetHistoryIdKey
        ParamKey.describe setupSorterPoolSetIdKey
        ParamKey.describe setupSorterPoolSetSummarySetIdKey
        ParamKey.describe setupSorterSetEvalIdKey
        ParamKey.describe setupSorterSetIdKey
        ParamKey.describe sortableCountKey
        ParamKey.describe sortableDataFormatKey
        ParamKey.describe sortedFractionForSizeCutoffKey
        ParamKey.describe sorterChildCountKey
        ParamKey.describe sorterCountCycleKey
        ParamKey.describe sorterCountCycleMultiplierKey
        ParamKey.describe sorterCountKey
        ParamKey.describe sorterCountPerPoolKey
        ParamKey.describe sorterEvalMeasureInitialKey
        ParamKey.describe sorterEvalMeasureKey
        ParamKey.describe sorterEvalLKey
        ParamKey.describe sorterEvalRKey
        ParamKey.describe sorterEvalTypeKey
        ParamKey.describe sorterLibIdKey
        ParamKey.describe sorterLibVariantKey
        ParamKey.describe sorterParentCountKey
        ParamKey.describe sorterPoolCountKey
        ParamKey.describe sorterPoolLatticeWidthKey
        ParamKey.describe sorterPoolLatticeHeightKey
        ParamKey.describe sorterPoolExpansionRateKey
        ParamKey.describe sorterPoolMeasureKey
        ParamKey.describe sorterPoolSelectionIntervalsKey
        ParamKey.describe channelCountKey
        ParamKey.describe stageLengthKey
        ParamKey.describe startingReplKey
        ParamKey.describe textReportNameKey ]
    let tryFind name = all |> List.tryFind (fun key -> key.Name = name)
    let valueType name = tryFind name |> Option.map (fun key -> key.ValueType) |> Option.defaultValue parameterValueType.Text
