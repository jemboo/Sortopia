namespace Sortopia.Evaluation.Sgd

open System
open System.Globalization
open System.Text.Json
open System.Text.RegularExpressions
open FSharp.UMX

/// Case names used by the editor and fixed-mode function aliases.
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

/// A single parameter carrying its case's settings. Shared mutation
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

    let validate mode =
        if isNull (box mode) then nullArg "mode"
        match mode with
        | toroidalMode.Standard settings -> ToroidalMigration.validate settings
        | toroidalMode.Scan settings -> ToroidalScan.validate settings
        | toroidalMode.Diffuse seed when seed < 0<gridDiffusionSeed> ->
            invalidArg "mode" "GridDiffusionSeed must be nonnegative."
        | toroidalMode.Diffuse _ -> ()

    let defaultForKind = function
        | toroidalModeKind.Standard -> toroidalMode.Standard { Interval = UMX.tag 10; Count = UMX.tag 1 }
        | toroidalModeKind.Scan -> toroidalMode.Scan { DwellTime = UMX.tag 10 }
        | toroidalModeKind.Diffuse -> toroidalMode.Diffuse 0<gridDiffusionSeed>

    let defaultValue = defaultForKind toroidalModeKind.Standard

    let toString mode =
        validate mode
        let number (value: int<_>) = (int value).ToString(CultureInfo.InvariantCulture)
        match mode with
        | toroidalMode.Standard settings -> $"Standard(migrationInterval={number settings.Interval}, migrationCount={number settings.Count})"
        | toroidalMode.Scan settings -> $"Scan(dwellTime={number settings.DwellTime})"
        | toroidalMode.Diffuse seed -> $"Diffuse(gridDiffusionSeed={number seed})"

    let fromString (text: string) =
        if isNull text then nullArg "text"
        let number (value: string) =
            match Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture) with
            | true, value -> value
            | _ -> invalidArg "mode" "Case settings must be 32-bit whole numbers."
        let parsed =
            if text.TrimStart().StartsWith("{") then
                // Other cases may be retained in Drafts; only Settings form the value.
                try
                    use document = JsonDocument.Parse text
                    let root = document.RootElement
                    let settings = root.GetProperty "Settings"
                    let field (key: string) = settings.GetProperty(key).ToString() |> number
                    match root.GetProperty("Mode").GetString() |> ToroidalModeKind.fromString with
                    | toroidalModeKind.Standard -> toroidalMode.Standard { Interval = field "MigrationInterval" |> UMX.tag; Count = field "MigrationCount" |> UMX.tag }
                    | toroidalModeKind.Scan -> toroidalMode.Scan { DwellTime = field "DwellTime" |> UMX.tag }
                    | toroidalModeKind.Diffuse -> toroidalMode.Diffuse (field "GridDiffusionSeed" |> UMX.tag)
                with
                | :? JsonException | :? Collections.Generic.KeyNotFoundException | :? InvalidOperationException ->
                    invalidArg "mode" "Choose a toroidal mode and fill in its case settings."
            else
                let options = RegexOptions.CultureInvariant ||| RegexOptions.IgnoreCase
                let standard = Regex.Match(text.Trim(), @"^Standard\(\s*migrationInterval\s*=\s*(-?[0-9]+)\s*,\s*migrationCount\s*=\s*(-?[0-9]+)\s*\)$", options)
                let scan = Regex.Match(text.Trim(), @"^Scan\(\s*dwellTime\s*=\s*(-?[0-9]+)\s*\)$", options)
                let diffuse = Regex.Match(text.Trim(), @"^Diffuse\(\s*gridDiffusionSeed\s*=\s*(-?[0-9]+)\s*\)$", options)
                if standard.Success then toroidalMode.Standard { Interval = number standard.Groups[1].Value |> UMX.tag; Count = number standard.Groups[2].Value |> UMX.tag }
                elif scan.Success then toroidalMode.Scan { DwellTime = number scan.Groups[1].Value |> UMX.tag }
                elif diffuse.Success then toroidalMode.Diffuse (number diffuse.Groups[1].Value |> UMX.tag)
                else invalidArg "mode" "Use Standard(migrationInterval=10, migrationCount=1), Scan(dwellTime=10), or Diffuse(gridDiffusionSeed=0)."
        validate parsed
        parsed

    let tryParse text =
        try Some (fromString text) with :? ArgumentException -> None
