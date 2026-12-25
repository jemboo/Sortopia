namespace Sortopia.Functions

open FSharp.UMX
open Sortopia.Runs

/// One generation contract and save routine, adapted to either execution phase.
module internal ModelGenerationDefinitions =
    let private modelsType = sortopiaDataType.SorterModelSet ""
    let private testsType = sortopiaDataType.SortableTests ""

    type private specification = {
        ParameterSupport: functionParameterSupport
        RequiredParameters: paramKeyDescriptor list
        Outputs: functionOutputDefinition list
        Description: runExecutionPhase -> string
        Save: runHost -> unit
    }

    let private create includeTests source (algorithm: simpleModelAlgorithm) constructor =
        let modelKeys = ModelGenerators.keys source algorithm constructor
                        @ (if includeTests then EvaluationInputSelection.parameters else [])
        let modelOutput = { DataType = modelsType; ParameterKeys = InputGenerators.queryKeys modelKeys; Dependencies = [] }
        let description = algorithm.Description source constructor
                          + (if includeTests then " " + EvaluationInputSelection.describe else "")
        let support = algorithm.ParameterSupport includeTests source constructor.Guidance
        let modelCombinationError defaults spans =
            let error = algorithm.CombinationError source defaults spans
            if error <> "" then error
            else
                try
                    constructor.ValidateCombinations defaults spans
                    ""
                with error -> error.Message
        let defaults context =
            // Constructors can depend on the channel count or prefix suggested in this same request.
            let suggested = support.Defaults context
            let activation = constructor.Defaults { context with Current = suggested @ context.Current }
            ParameterDefaults.select context (suggested @ activation)
        let parameterSupport =
              { support with
                  Defaults = defaults
                  EditorRules = ParameterRules.combine [support.EditorRules; constructor.EditorRules]
                  CombinationError =
                      if includeTests then InputGenerators.evaluationCombinationError InputGenerators.standardKeys modelCombinationError
                      else modelCombinationError }
        { ParameterSupport = if includeTests then EvaluationInputSelection.support parameterSupport else parameterSupport
          RequiredParameters =
              if includeTests then InputGenerators.standardKeys @ modelKeys |> List.distinctBy (fun key -> key.Name)
              else modelKeys
          Outputs =
              if includeTests then [{ DataType = testsType; ParameterKeys = InputGenerators.queryKeys InputGenerators.standardKeys; Dependencies = [] }; modelOutput]
              else [modelOutput]
          Description = fun phase ->
              match includeTests, phase with
              | true, runExecutionPhase.Setup -> $"Generate full binary sortable tests. {description} Save both inputs in the setup database."
              | true, _ -> $"Generate full binary sortable tests. {description} Save both outputs in the results database for use by other projects."
              | false, runExecutionPhase.Setup -> description + " Save the models in the setup database."
              | false, _ -> description + " Save the models in the results database."
          Save = fun host ->
              // Best selection needs the full tests before publishing models. Share
              // that lazy payload with the test output; Random does not evaluate.
              let tests = lazy (InputGenerators.standardTests host.Parameters)
              host.Database.Save(host.Outputs.Output(modelsType, []), fun () ->
                  let generated = ModelGenerators.models source algorithm constructor host.Parameters
                  if not includeTests then generated
                  else
                      match generated with
                      | sortopiaStorageData.SorterModelSet models ->
                          EvaluationInputSelection.select host models (fun () ->
                              match tests.Value with
                              | sortopiaStorageData.SortableTests value -> value
                              | _ -> invalidOp "Expected generated sortable tests.")
                          |> sortopiaStorageData.SorterModelSet
                      | _ -> invalidOp "Expected generated sorter models.")
              if includeTests then
                  host.Database.Save(host.Outputs.Output(testsType, []), fun () -> tests.Value) }

    let private describe phase spec definition =
        definition
        |> FunctionDefinition.describe (spec.Description phase)

    let private setup includeTests algorithm constructor =
        let spec = create includeTests modelPrefixMode.NoPrefix algorithm constructor
        let version = if includeTests then string (int algorithm.Version + 2) else algorithm.Version
        FunctionDefinition.setup version (setupParameterRequirements.Declared spec.RequiredParameters) spec.Outputs spec.ParameterSupport
            (fun host _ -> spec.Save host)
        |> describe runExecutionPhase.Setup spec

    let private results includeTests source algorithm constructor =
        let spec = create includeTests source algorithm constructor
        let version = if includeTests then string (int algorithm.Version + 2) else algorithm.Version
        FunctionDefinition.results version spec.RequiredParameters spec.Outputs spec.ParameterSupport
            spec.Save
        |> describe runExecutionPhase.Results spec

    let setupModels = setup false
    let resultsModels = results false
    let setupStandardInputs = setup true
    let resultsStandardInputs = results true modelPrefixMode.NoPrefix
