namespace Sortopia.Functions

open FSharp.UMX

open System
open Sortopia.Runs
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd
open FunctionParameters

module ToroidalPoolFunctions =
    let private widthKey = ParamKeys.sorterPoolLatticeWidthKey
    let private heightKey = ParamKeys.sorterPoolLatticeHeightKey
    let private parameters = [ParamKey.describe widthKey; ParamKey.describe heightKey]
    let private poolsType = sortopiaDataType.SorterPoolSet ""
    let private modelsType = sortopiaDataType.SorterModelSet ""
    let private testsType = sortopiaDataType.SortableTests ""

    let private support =
        { FunctionParameterSupport.empty with
            Defaults = fun context ->
                ParameterDefaults.select context [ParameterBinding.create widthKey 2; ParameterBinding.create heightKey 2]
            EditorRules = Map.ofList [ParameterRules.minimum widthKey 1; ParameterRules.minimum heightKey 1]
            CombinationError = fun defaults spans ->
                match inputValues widthKey defaults spans, inputValues heightKey defaults spans with
                | [], _ | _, [] -> ""
                | widths, heights when int64 (List.max widths) * int64 (List.max heights) > int64 Array.MaxLength ->
                    "SorterPoolLatticeWidth * SorterPoolLatticeHeight exceeds the supported pool count."
                | _ -> ""
            Guidance = fun _ _ ->
                "Create one pool per lattice site. Assign every source model once in round-robin order; the source must have at least width * height models. Uneven pool sizes are allowed."
            Preview = fun values ->
                match values.TryFind widthKey, values.TryFind heightKey with
                | Some width, Some height when width > 0 && height > 0 && int64 width * int64 height <= int64 Array.MaxLength ->
                    [{ Key = "SorterPoolCount"; Label = "Pools"; Value = parameterValue.IntegerValue (width * height)
                       Hint = "One pool per lattice site." }]
                | _ -> [] }

    let private definition parameters support initialize =
        FunctionDefinition.results "1" parameters
            [{ DataType = poolsType; ParameterKeys = parameters |> List.map _.Name; Dependencies = [modelsType; testsType] }] support
            (fun host ->
                let inputs = [host.Database.Find modelsType; host.Database.Find testsType]
                host.Database.Save(host.Outputs.Output(poolsType, inputs), fun () ->
                    let models = match host.Database.Load inputs[0] with
                                 | sortopiaStorageData.SorterModelSet value -> value
                                 | _ -> invalidOp "Expected a saved SorterModelSet."
                    let tests = match host.Database.Load inputs[1] with
                                | sortopiaStorageData.SortableTests value -> value
                                | _ -> invalidOp "Expected saved SortableTests."
                    let options = EvaluationScheduling.options host.EvaluationParallelism host.EvaluationBudget host.CancellationToken
                    initialize options host.Parameters models tests
                    |> sortopiaStorageData.SorterPoolSet))

    let toroidal =
        let countKey = ParamKeys.sorterCountPerPoolKey
        let initialCountKey = ParamKeys.initialSorterCountKey
        let selectionKey = ParamKeys.initialSorterSelectionKey
        let allParameters = parameters @ [ParamKey.describe countKey; ParamKey.describe initialCountKey; ParamKey.describe selectionKey]
        let unifiedSupport =
            { support with
                Defaults = fun context ->
                    ParameterDefaults.select context [ParameterBinding.create widthKey 2; ParameterBinding.create heightKey 2
                                                      ParameterBinding.create countKey 8; ParameterBinding.create initialCountKey 32
                                                      ParameterBinding.create selectionKey InitialSorterSelection.defaultValue]
                EditorRules = support.EditorRules
                              |> Map.add countKey.Name (snd (ParameterRules.minimum countKey 1))
                              |> Map.add initialCountKey.Name (snd (ParameterRules.minimum initialCountKey 1))
                CombinationError = fun defaults spans ->
                    match support.CombinationError defaults spans with
                    | error when error <> "" -> error
                    | _ ->
                        match inputValues widthKey defaults spans, inputValues heightKey defaults spans, inputValues countKey defaults spans with
                        | [], _, _ | _, [], _ | _, _, [] -> ""
                        | widths, heights, counts ->
                            let pools = int64 (List.max widths) * int64 (List.max heights)
                            if pools * int64 (List.max counts) > int64 Array.MaxLength then "The lattice capacity is too large." else ""
                Guidance = fun _ _ ->
                    "Select up to InitialSorterCount eligible models, capped at width * height * SorterCountPerPool. Assign each once, round-robin in selection order; unused slots and empty pools remain. InOrder uses model-ID order; Best uses rank order." }
        definition allParameters unifiedSupport (fun options values models tests ->
            ToroidalPoolSet.createToroidal options (required widthKey values |> UMX.tag) (required heightKey values |> UMX.tag)
                (required countKey values |> UMX.tag) (required initialCountKey values |> UMX.tag) (required selectionKey values) models tests)
        |> FunctionDefinition.describe (
            "Create a generation-zero SorterPoolSet on a rectangular 2D torus. InitialSorterSelection chooses InOrder, seeded Random, or Best. " +
            "Select up to InitialSorterCount eligible source models, stopping at the lattice capacity (width * height * SorterCountPerPool). " +
            "Assign each selected model once, round-robin with x advancing first. Unused slots stay empty. Best reuses candidate evaluations. No evolution is performed.")

    let toroidal2d =
        definition parameters support (fun options values models tests ->
            ToroidalPoolSet.create options (required widthKey values |> UMX.tag) (required heightKey values |> UMX.tag) models tests)
        |> FunctionDefinition.describe (
            "Create a generation-zero SorterPoolSet on a rectangular 2D torus from copied SorterModelSet and SortableTests inputs. " +
            "SorterPoolLatticeWidth and SorterPoolLatticeHeight set the axis lengths. Each site has one pool; x advances first. " +
            "In the source's model-ID order, assign model i to pool i modulo the number of sites, using each model exactly once. " +
            "Evaluate members using the source CE limit and compact V1 evaluations, with zero mutation cursors and no genealogy. " +
            "This initializer saves one result and does not run evolution or require snapshot controls.")

    let selectedToroidal2d =
        let countKey = ParamKeys.sorterCountPerPoolKey
        let selectionKey = ParamKeys.initialSorterSelectionKey
        let selectedParameters = parameters @ [ParamKey.describe countKey; ParamKey.describe selectionKey]
        let selectedSupport =
            { support with
                Defaults = fun context ->
                    ParameterDefaults.select context [ParameterBinding.create widthKey 2; ParameterBinding.create heightKey 2
                                                      ParameterBinding.create countKey 8
                                                      ParameterBinding.create selectionKey InitialSorterSelection.defaultValue]
                EditorRules = support.EditorRules |> Map.add countKey.Name (snd (ParameterRules.minimum countKey 1))
                CombinationError = fun defaults spans ->
                    match support.CombinationError defaults spans with
                    | error when error <> "" -> error
                    | _ ->
                        match inputValues widthKey defaults spans, inputValues heightKey defaults spans, inputValues countKey defaults spans with
                        | [], _, _ | _, [], _ | _, _, [] -> ""
                        | widths, heights, counts ->
                            let pools = int64 (List.max widths) * int64 (List.max heights)
                            if pools * int64 (List.max counts) > int64 Array.MaxLength then "The selected lattice population is too large." else ""
                Guidance = fun _ _ ->
                    "Select width * height * SorterCountPerPool source models using InitialSorterSelection. Assign each selected model once, round-robin in selection order; Best uses rank order." }
        definition selectedParameters selectedSupport (fun options values models tests ->
            ToroidalPoolSet.createSelected options (required widthKey values |> UMX.tag) (required heightKey values |> UMX.tag)
                (required countKey values |> UMX.tag) (required selectionKey values) models tests)
        |> FunctionDefinition.describe (
            "Create a generation-zero 2D toroidal pool set with exactly SorterCountPerPool members at each site. " +
            "Select the required number of source models using InitialSorterSelection (Best or seeded Random), " +
            "then distribute them round-robin in selection order. Best ranks all candidates using the supplied tests " +
            "and reuses their evaluations. Too few eligible models is an error. No evolution is performed.")
