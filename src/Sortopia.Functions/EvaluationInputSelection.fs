namespace Sortopia.Functions

open FSharp.UMX

open Sortopia.Runs
open Sortopia.Models.Sorting
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd
open FunctionParameters

/// Initial selection from a generated candidate batch, shared by every algorithm
/// and constructor in sorter-eval-inputs.standard setup and sorter-sgd-gen_inputs.standard results.
module internal EvaluationInputSelection =
    let parameters = [ParamKey.describe ParamKeys.initialSorterSelectionKey; ParamKey.describe ParamKeys.initialSorterModelCountKey]

    let private description =
        "Select InitialSorterModelCount from the SorterCount generated candidates. InitialSorterSelection carries either Random with an RNG and seed, or Best with a scoring measure and duplicate policy. Save selected models in one SorterModelSet; SGD distributes them into pools. "

    let defaults (context: parameterDefaultContext) =
        let count = context.Current |> List.tryPick (fun binding ->
                        if binding.KeyName = ParamKeys.sorterCountKey.Name then ParameterValue.tryGet<int> binding.Value else None)
                    |> Option.filter (fun value -> value > 0) |> Option.defaultValue 100
        [ ParameterBinding.create ParamKeys.initialSorterSelectionKey InitialSorterSelection.defaultValue
          ParameterBinding.create ParamKeys.initialSorterModelCountKey count ] |> ParameterDefaults.select context

    let rules = Map.ofList [
        ParameterRules.create ParamKeys.initialSorterSelectionKey [] description
            (fun value -> InitialSorterSelection.validate value; true)
        ParameterRules.create ParamKeys.initialSorterModelCountKey []
            "Number of generated candidates to save. Must be at least 1 and at most SorterCount."
            (fun value -> value >= 1) ]

    let support (original: functionParameterSupport) =
        { original with
            Defaults = ParameterDefaults.combine [original.Defaults; defaults]
            EditorRules = ParameterRules.combine [original.EditorRules; rules]
            Guidance = fun bindings spans -> original.Guidance bindings spans + description
            CombinationError = fun bindings spans ->
                let error = original.CombinationError bindings spans
                if error <> "" then error
                else
                    let counts = inputValues ParamKeys.initialSorterModelCountKey bindings spans
                    let candidates = inputValues ParamKeys.sorterCountKey bindings spans
                    if not counts.IsEmpty && not candidates.IsEmpty && List.max counts > List.min candidates then
                        "InitialSorterModelCount cannot exceed SorterCount for any parameter combination."
                    else "" }

    let describe = description

    let select (host: runHost) (models: sorterModelSet) tests =
        host.CancellationToken.ThrowIfCancellationRequested()
        let p = host.Parameters
        let evaluate candidates =
            let tests = tests () |> StandardSgd.prepareTests host.CancellationToken
            StandardSgd.evaluateModels
                (EvaluationScheduling.options host.EvaluationParallelism host.EvaluationBudget host.CancellationToken)
                tests (int models.RawCeLength |> UMX.tag) candidates
        let selected, _ = InitialSorterSelection.select (required ParamKeys.initialSorterSelectionKey p)
                            (required ParamKeys.initialSorterModelCountKey p) models evaluate
        host.CancellationToken.ThrowIfCancellationRequested()
        sorterModelSet.create models.Id selected models.RawCeLength
