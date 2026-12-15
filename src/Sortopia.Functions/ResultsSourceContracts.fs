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
                @ Seq.toList queryKeys |> List.distinct
            | _ -> Seq.toList queryKeys
        SourceContracts.resolve keys

    /// A saved pool snapshot fixes the producer's parameters and dependencies; only generation varies.
    /// Absence of SourceGeneration preserves existing exact and parameter-query configurations.
    let forSetup setupName usesGeneration pinned functionName (dataType: sortopiaDataType) queryKeys =
        if pinned then
            if setupName = SetupFunctionNames.poolSource && usesGeneration && dataType.IsSorterPoolSet then
                SourceContracts.resolve [ParamKeys.sourceGenerationKey.Name]
            else SourceContracts.resolve []
        else
            let contract = resolve functionName dataType queryKeys
            // If the producer itself published SourceGeneration, its starting
            // generation and the snapshot's GenerationCurrent are distinct keys.
            if setupName = SetupFunctionNames.poolSource && usesGeneration && dataType.IsSorterPoolSet
               && not (List.contains ParamKeys.sourceGenerationKey.Name contract.QueryKeys) then
                contract.QueryKeys |> List.map (fun key -> if key = ParamKeys.generationCurrentKey.Name then ParamKeys.sourceGenerationKey.Name else key)
                |> SourceContracts.resolve
            else contract
