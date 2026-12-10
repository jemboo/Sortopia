namespace Sortopia.FileDb

open System.IO
open System.Threading
open Sortopia.Runs
open Sortopia.Functions
open Sortopia.Workspaces
open FSharp.UMX

module WorkspaceData =
    let private pinned (entry: setupDataTypeConfig) =
        entry.SourceData |> Option.map (fun value ->
            { ProjectId = entry.SourceProjectId; Id = UMX.tag value.DataId; QueryId = UMX.tag value.QueryId
              Phase = RunExecutionPhase.fromIsSetup value.IsSetup; DataType = entry.DataType })
    /// Resolve upstream results using the producer's configuration, not the
    /// consumer's setup projection. Multiple dependency variants are ambiguous.
    let private sourceKey (source: sourceProjectSnapshot) (entry: setupDataTypeConfig) parameters =
        if not (Map.containsKey entry.DataType source.Results.DataTypes) then
            invalidOp $"Source project '{source.ProjectName}' does not provide '{entry.DataType}'."
        let settings = source.Results
        let version = settings.FunctionVersion
        let keys = (ResultsSourceContracts.resolve settings.FunctionName entry.DataType settings.DataTypes[entry.DataType]).QueryKeys
        DataKey.create source.ProjectId (string settings.DatabaseName) false (string settings.FunctionName) version entry.DataType keys parameters []

    let private oneSource (source: sourceProjectSnapshot) (entry: setupDataTypeConfig) result =
        match result with
        | Error message -> invalidOp message
        | Ok [value] -> value
        | Ok [] -> invalidOp $"Source data '{entry.DataType}' is missing from project '{source.ProjectName}' for the requested parameters. Execute the source run first."
        | Ok _ -> invalidOp $"Source data '{entry.DataType}' is ambiguous in project '{source.ProjectName}': different setup inputs produced matching results. Use more specific results query keys."

    let private loadSourceAt folder (source: sourceProjectSnapshot) entry parameters token =
        let store = SortopiaFileDb(folder, source.ProjectId) :> ISortopiaDb
        store.FindResults(sourceKey source entry parameters, token) |> oneSource source entry

    let scopedProjectFolder (scope: RunExecutionScope) workspaceRoot projectId =
        let location = scope.FindProject projectId
                       |> Option.defaultWith (fun () -> invalidOp $"Required project '{projectId}' was not found.")
        Path.Combine(Path.GetFullPath workspaceRoot, location.RelativeFolder)

    let loadScopedSource (scope: RunExecutionScope) workspaceRoot (entry: setupDataTypeConfig) parameters token =
        let source = scope.FindProject entry.SourceProjectId
                     |> Option.defaultWith (fun () -> invalidOp $"Source project '{entry.SourceProjectId}' was not found.")
        let folder = scopedProjectFolder scope workspaceRoot entry.SourceProjectId
        match pinned entry with
        | Some reference ->
            match (SortopiaFileDb(folder, entry.SourceProjectId) :> ISortopiaDb).Load(reference, token) with
            | Ok value -> value
            | Error error -> invalidOp error
        | None -> loadSourceAt folder source.Snapshot entry parameters token

    let internal findScopedSource (scope: RunExecutionScope) workspaceRoot (entry: setupDataTypeConfig) parameters token =
        let source = scope.FindProject entry.SourceProjectId
                     |> Option.defaultWith (fun () -> invalidOp $"Required project '{entry.SourceProjectId}' was not found.")
        let store = SortopiaFileDb(scopedProjectFolder scope workspaceRoot entry.SourceProjectId, entry.SourceProjectId)
        match pinned entry with
        | Some reference -> reference
        | None -> store.FindResultReferences(sourceKey source.Snapshot entry parameters, token) |> oneSource source.Snapshot entry
