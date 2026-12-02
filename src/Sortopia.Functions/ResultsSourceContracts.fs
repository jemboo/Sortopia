namespace Sortopia.Functions

open Sortopia.Runs

/// Evolution snapshots include all executor parameters and the sampled generation,
/// independently of the project's ordinary output query projection.
module ResultsSourceContracts =
    let resolve functionName (dataType: sortopiaDataType) queryKeys =
        let keys =
            match ResultsFunctionCatalog.functions |> Map.tryFind functionName with
            | Some definition when dataType.IsSorterPoolSet && definition.SupportsEvolutionReporting ->
                (definition.RequiredParameters |> List.map _.Name) @ [ParamKeys.snapshotIntervalKey.Name; ParamKeys.generationCurrentKey.Name]
            | _ -> Seq.toList queryKeys
        SourceContracts.resolve keys
