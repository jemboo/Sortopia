namespace Sortopia.Runs

open Sortopia.Evaluation.Sgd

module ToroidalModeParameters =
    let read (parameters: parameterSet) =
        parameters.TryFind ParamKeys.toroidalModeKey
        |> Option.defaultWith (fun () -> invalidArg "parameters" "Supply ToroidalMode with its case settings.")

    let write mode (parameters: parameterSet) =
        ToroidalMode.validate mode
        parameters.WithBinding(ParameterBinding.create ParamKeys.toroidalModeKey mode)
