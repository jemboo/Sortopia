namespace Sortopia.Functions

open Sortopia.Runs
open Sortopia.Sorting.Inputs
open Sortopia.Models.Sorting
open Sortopia.Evaluation.Sgd

module PoolSourceFunctions =
    let private poolsType = sortopiaDataType.SorterPoolSet ""
    let private testsType = sortopiaDataType.SortableTests ""

    let source =
        let support =
            { FunctionParameterSupport.empty with
                Defaults = ParameterDefaults.combine [ParameterDefaults.common; SgdParameterContract.support.Defaults]
                EditorRules = ParameterRules.combine [SgdParameterContract.support.EditorRules; Map.ofList [
                    ParameterRules.minimum ParamKeys.generationCurrentKey 0
                    ParameterRules.minimum ParamKeys.sourceGenerationKey 0
                    ParameterRules.minimum ParamKeys.snapshotIntervalKey 1 ]]
                Guidance = fun _ _ -> "Select a saved evolution snapshot to fix the source run, then set SourceGeneration as a setup default or run span. Each generation must have a saved permanent snapshot. Matching SortableTests are retained. Ordinary pool sources and existing exact selections need no generation parameter. New evolution parameters belong to the results phase; branches start at generation zero." }
        FunctionDefinition.setup "1" setupParameterRequirements.FromSources
            [{ DataType = poolsType; ParameterKeys = []; Dependencies = [poolsType] }
             { DataType = testsType; ParameterKeys = []; Dependencies = [testsType] }] support
            (fun host projects ->
                let poolReference = host.Database.Find(projects[poolsType], poolsType, host.Parameters)
                let testsReference = host.Database.Find(projects[testsType], testsType, host.Parameters)
                let poolValue = host.Database.Load poolReference
                let testsValue = host.Database.Load testsReference
                let pools = match poolValue with sortopiaStorageData.SorterPoolSet value -> SorterPoolSet.validate value | _ -> invalidOp "Expected source SorterPoolSet."
                let tests = match testsValue with sortopiaStorageData.SortableTests value -> value | _ -> invalidOp "Expected source SortableTests."
                host.Parameters.TryFind ParamKeys.sourceGenerationKey |> Option.iter (fun source ->
                    let generation = host.Parameters.TryFind ParamKeys.generationCurrentKey |> Option.defaultValue source
                    if int pools.Generation <> generation then invalidArg "SourceGeneration" "The source population does not match SourceGeneration.")
                if pools.TestsId <> SortableTests.getId tests then invalidArg "tests" "Select the exact SortableTests used by the source pool snapshot."
                if pools.Pools |> Array.exists (fun pool -> pool.Members |> Array.exists (fun m -> SorterModel.getChannelCount m.Model <> SortableTests.getChannelCount tests)) then
                    invalidArg "source" "Source pool members and tests must have matching channel counts."
                host.Database.Save(host.Outputs.Output(poolsType, [poolReference]), fun () -> poolValue)
                host.Database.Save(host.Outputs.Output(testsType, [testsReference]), fun () -> testsValue))
        |> FunctionDefinition.describe "Copy a saved SorterPoolSet and its matching SortableTests. For evolution sources, select a snapshot to fix the source run and use SourceGeneration as a setup default or run span. Existing exact selections and GenerationCurrent queries remain supported. Preserve complete pools and evaluations; validate test identity and channel counts before saving either local input."
