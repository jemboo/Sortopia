namespace Sortopia.Runs

open FSharp.UMX
open Sortopia.Evaluation.Sgd

/// Compatibility boundary: the persisted selector and flat parameters keep their
/// original types, wire text and identities. Only execution uses the richer DU.
module ToroidalModeParameters =
    let private required (key: paramKey<'value>) (parameters: parameterSet) =
        parameters.TryFind key |> Option.defaultWith (fun () -> invalidArg "parameters" $"Missing or invalid parameter '{key.Name}'.")

    let caseKeys = function
        | toroidalModeKind.Standard -> [ParamKeys.migrationIntervalKey.Name; ParamKeys.migrationCountKey.Name]
        | toroidalModeKind.Scan -> [ParamKeys.dwellTimeKey.Name]
        | toroidalModeKind.Diffuse -> [ParamKeys.gridDiffusionSeedKey.Name]

    let caseForKey key = ToroidalModeKind.all |> List.tryFind (fun mode -> caseKeys mode |> List.contains key)

    /// Also used by the legacy named functions, which have an implicit selector.
    let fromKind kind parameters =
        let mode =
            match kind with
            | toroidalModeKind.Standard -> toroidalMode.Standard {
                Interval = required ParamKeys.migrationIntervalKey parameters |> UMX.tag
                Count = required ParamKeys.migrationCountKey parameters |> UMX.tag }
            | toroidalModeKind.Scan -> toroidalMode.Scan { DwellTime = required ParamKeys.dwellTimeKey parameters |> UMX.tag }
            | toroidalModeKind.Diffuse -> toroidalMode.Diffuse (required ParamKeys.gridDiffusionSeedKey parameters |> UMX.tag)
        ToroidalMode.validate mode
        mode

    let read parameters = fromKind (required ParamKeys.toroidalModeKey parameters) parameters

    /// Update only the selected case. Preserve inactive values for editing and
    /// exact saved-format round trips; never introduce new keys into old runs.
    let write mode (parameters: parameterSet) =
        ToroidalMode.validate mode
        let values =
            match mode with
            | toroidalMode.Standard settings ->
                [ParameterBinding.create ParamKeys.migrationIntervalKey (int settings.Interval)
                 ParameterBinding.create ParamKeys.migrationCountKey (int settings.Count)]
            | toroidalMode.Scan settings -> [ParameterBinding.create ParamKeys.dwellTimeKey (int settings.DwellTime)]
            | toroidalMode.Diffuse seed -> [ParameterBinding.create ParamKeys.gridDiffusionSeedKey (int seed)]
        let updated = values |> List.fold (fun (current: parameterSet) binding -> current.WithBinding binding) parameters
        if parameters.TryFind(ParamKeys.toroidalModeKey).IsSome then
            updated.WithBinding(ParameterBinding.create ParamKeys.toroidalModeKey (ToroidalMode.kind mode))
        else updated
