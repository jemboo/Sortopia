namespace Sortopia.Functions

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

    let toroidal2d =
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
                    ToroidalPoolSet.create options (required widthKey host.Parameters) (required heightKey host.Parameters) models tests
                    |> sortopiaStorageData.SorterPoolSet))
        |> FunctionDefinition.describe (
            "Create a generation-zero SorterPoolSet on a rectangular 2D torus from copied SorterModelSet and SortableTests inputs. " +
            "SorterPoolLatticeWidth and SorterPoolLatticeHeight set the axis lengths. Each site has one pool; x advances first. " +
            "In the source's model-ID order, assign model i to pool i modulo the number of sites, using each model exactly once. " +
            "Evaluate members using the source CE limit and compact V1 evaluations, with zero mutation cursors and no genealogy. " +
            "This initializer saves one result and does not run evolution or require snapshot controls.")
