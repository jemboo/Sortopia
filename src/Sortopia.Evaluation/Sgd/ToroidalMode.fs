namespace Sortopia.Evaluation.Sgd

open System

/// Stable selector stored in existing parameter files and sweeps.
[<RequireQualifiedAccess>]
type toroidalModeKind =
    | Standard
    | Scan
    | Diffuse

module ToroidalModeKind =
    let all = [toroidalModeKind.Standard; toroidalModeKind.Scan; toroidalModeKind.Diffuse]

    let toString = function
        | toroidalModeKind.Standard -> "Standard"
        | toroidalModeKind.Scan -> "Scan"
        | toroidalModeKind.Diffuse -> "Diffuse"

    let tryParse (text: string) =
        if isNull text then None
        else all |> List.tryFind (fun value -> String.Equals(toString value, text.Trim(), StringComparison.OrdinalIgnoreCase))

    let fromString text =
        tryParse text |> Option.defaultWith (fun () -> invalidArg "value" "Choose Standard, Scan, or Diffuse.")

/// A concrete evolution mode, after expanding parameter sweeps. Shared mutation
/// settings (including RngType) remain outside the case-specific configuration.
[<RequireQualifiedAccess>]
type toroidalMode =
    | Standard of toroidalMigrationSettings
    | Scan of toroidalScanSettings
    | Diffuse of gridDiffusionSeed: int<gridDiffusionSeed>

module ToroidalMode =
    let kind = function
        | toroidalMode.Standard _ -> toroidalModeKind.Standard
        | toroidalMode.Scan _ -> toroidalModeKind.Scan
        | toroidalMode.Diffuse _ -> toroidalModeKind.Diffuse

    let validate = function
        | toroidalMode.Standard settings -> ToroidalMigration.validate settings
        | toroidalMode.Scan settings -> ToroidalScan.validate settings
        | toroidalMode.Diffuse seed when seed < 0<gridDiffusionSeed> ->
            invalidArg "mode" "GridDiffusionSeed must be nonnegative."
        | toroidalMode.Diffuse _ -> ()
