namespace Sortopia.FileDb

open System.Threading
open FSharp.UMX
open Sortopia.Runs
open Sortopia.Functions
open Sortopia.Sorting.Inputs
open Sortopia.Workspaces

/// File-backed execution of sorter-pool.source preserves the complete saved
/// payload while validating and copying it with bounded population memory.
module internal FilePoolSetup =
    let validateExactTests (entry: setupDataTypeConfig) path testsReference token =
        if entry.SourceData.IsSome then
            let header = DataEnvelope.readHeader path token
            let testsReferences = DataEnvelope.dependencies header.Envelope |> List.filter (fun reference -> reference.DataType = sortopiaDataType.SortableTests "")
            if testsReferences <> [testsReference] then invalidArg "sourceData" "Exact snapshot selection must use its saved SortableTests dependency."

    let prepare (scope: RunExecutionScope) workspaceRoot parameters (token: CancellationToken) =
        let run = scope.Run
        let setup = run.Setup.Value
        if setup.FunctionName <> SetupFunctionNames.poolSource then invalidArg "setup" "Expected sorter-pool.source."
        let definition = SetupFunctionCatalog.require setup.FunctionName
        if definition.Version <> setup.FunctionVersion then invalidArg "setup" "Unsupported pool source function version."
        FunctionValidation.validate definition parameters
        let poolType, testsType = sortopiaDataType.SorterPoolSet "", sortopiaDataType.SortableTests ""
        let entry kind = setup.Outputs |> List.find (fun output -> output.DataType = kind)
        let poolEntry = entry poolType
        let poolReference = WorkspaceData.findScopedSource scope workspaceRoot poolEntry parameters token
        let testsData = WorkspaceData.loadScopedSource scope workspaceRoot (entry testsType) parameters token
        let tests = match testsData.Value with sortopiaStorageData.SortableTests value -> value | _ -> invalidOp "Expected source SortableTests."
        let plan = OutputPlan.create run.ParentProjectId (string setup.DatabaseName) true (string setup.FunctionName) setup.FunctionVersion
                       definition.Outputs setup.DataTypes parameters [poolReference; testsData.Reference]
        let output kind = plan |> Map.toSeq |> Seq.find (fun (descriptor, _) -> descriptor.DataType = kind) |> snd
        let poolKey, testsKey = (output poolType).Key, (output testsType).Key
        let store = SortopiaFileDb(WorkspaceData.scopedProjectFolder scope workspaceRoot run.ParentProjectId, run.ParentProjectId)
        let sourceStore = SortopiaFileDb(WorkspaceData.scopedProjectFolder scope workspaceRoot poolEntry.SourceProjectId, poolEntry.SourceProjectId)
        validateExactTests poolEntry (sourceStore.GetPath poolReference) testsData.Reference token
        let sourceFunction = (scope.FindProject poolEntry.SourceProjectId).Value.Snapshot.Results.FunctionName
        let generation =
            if poolEntry.SourceData.IsSome then parameters.TryFind ParamKeys.sourceGenerationKey
            elif (ResultsFunctionCatalog.require sourceFunction).SupportsEvolutionReporting then
                match parameters.TryFind ParamKeys.generationCurrentKey with
                | Some generation -> Some generation
                | None -> Some (FunctionParameters.required ParamKeys.sourceGenerationKey parameters)
            else None
        // The full source is validated before either input is published.
        let validateKind (metadata: poolFileValidation) =
            if run.ResultsFunctionName = ResultsFunctionNames.toroidalSgd then
                let info = metadata.Model |> Option.defaultWith (fun () ->
                    invalidArg "source" "Toroidal evolution needs a nonempty SorterPoolSet with one encoding and activation kind.")
                if metadata.Lattice.IsNone then invalidArg "source" "Toroidal evolution requires a lattice mapping."
                let definition = SgdFunctions.toroidalForSavedKind run.ProjectConfiguration.Results.FunctionVersion info.Kind
                let keys = FunctionConfiguration.resultsSpanKeys run.ProjectConfiguration.Results
                FunctionValidation.validateInputs definition keys run.ResultsParameterDefaults run.ResultsParameterSpans
                for minimum in FunctionParameters.inputValues ParamKeys.minPathCountKey run.ResultsParameterDefaults run.ResultsParameterSpans do
                    Sortopia.Models.Sorting.sorterModel.validateMinPathCount (UMX.tag info.Channels) (UMX.tag minimum)
        let pools = store.CopyPoolSourceChecked(poolKey, sourceStore.GetPath poolReference, poolReference,
                        UMX.untag (SortableTests.getId tests), int (SortableTests.getChannelCount tests),
                        generation, token, validateKind)
        let savedTests, reused =
            match (store :> ISortopiaDb).GetOrCreate(testsKey, (fun () -> Ok testsData.Value), token) with
            | Ok value -> value
            | Error message -> invalidOp message
        match savedTests.Value with
        | sortopiaStorageData.SortableTests value when SortableTests.getId value = SortableTests.getId tests && SortableTests.getChannelCount value = SortableTests.getChannelCount tests -> ()
        | _ -> invalidOp "Copied tests do not match the source pool tests."
        [pools; { Reference = savedTests.Reference; Reused = reused }]
