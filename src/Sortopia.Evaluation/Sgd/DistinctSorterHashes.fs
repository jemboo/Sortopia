namespace Sortopia.Evaluation.Sgd

open System

/// Scope for removing duplicate evaluated sorter sequences during evolution.
[<RequireQualifiedAccess>]
type distinctSorterHashes =
    | Local
    | Global
    | None

module DistinctSorterHashes =
    let all = [distinctSorterHashes.Local; distinctSorterHashes.Global; distinctSorterHashes.None]

    let toString = function
        | distinctSorterHashes.Local -> "Local"
        | distinctSorterHashes.Global -> "Global"
        | distinctSorterHashes.None -> "None"

    let tryParse (text: string) =
        if isNull text then None
        else all |> List.tryFind (fun value -> String.Equals(toString value, text.Trim(), StringComparison.OrdinalIgnoreCase))

    let fromString text =
        tryParse text |> Option.defaultWith (fun () -> invalidArg "value" "Choose Local, Global, or None.")
