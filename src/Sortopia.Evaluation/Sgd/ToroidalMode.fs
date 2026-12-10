namespace Sortopia.Evaluation.Sgd

open System

/// How members interact across a toroidal population.
[<RequireQualifiedAccess>]
type toroidalMode =
    | Standard
    | Scan
    | Diffuse

module ToroidalMode =
    let all = [toroidalMode.Standard; toroidalMode.Scan; toroidalMode.Diffuse]

    let toString = function
        | toroidalMode.Standard -> "Standard"
        | toroidalMode.Scan -> "Scan"
        | toroidalMode.Diffuse -> "Diffuse"

    let tryParse (text: string) =
        if isNull text then None
        else all |> List.tryFind (fun value -> String.Equals(toString value, text.Trim(), StringComparison.OrdinalIgnoreCase))

    let fromString text =
        tryParse text |> Option.defaultWith (fun () -> invalidArg "value" "Choose Standard, Scan, or Diffuse.")
