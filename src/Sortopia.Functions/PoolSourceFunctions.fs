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
                    ParameterRules.minimum ParamKeys.snapshotIntervalKey 1 ]]
                Guidance = fun _ _ -> "Branch from a saved snapshot to pin it and its exact SortableTests, or select a snapshot using source query parameters, SnapshotInterval and GenerationCurrent. Both inputs are copied unchanged; new evolution parameters belong to the results phase. Branches start at generation zero." }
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
                if pools.TestsId <> SortableTests.getId tests then invalidArg "tests" "Select the exact SortableTests used by the source pool snapshot."
                if pools.Pools |> Array.exists (fun pool -> pool.Members |> Array.exists (fun m -> SorterModel.getChannelCount m.Model <> SortableTests.getChannelCount tests)) then
                    invalidArg "source" "Source pool members and tests must have matching channel counts."
                host.Database.Save(host.Outputs.Output(poolsType, [poolReference]), fun () -> poolValue)
                host.Database.Save(host.Outputs.Output(testsType, [testsReference]), fun () -> testsValue))
        |> FunctionDefinition.describe "Copy a saved SorterPoolSet snapshot and its matching SortableTests. Branch from this snapshot pins exact saved references; existing source queries use GenerationCurrent and SnapshotInterval. Preserve complete pools and evaluations; validate test identity and channel counts before saving either local input."
