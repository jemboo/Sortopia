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

    let private selectedGeneration (entry: setupDataTypeConfig) (parameters: parameterSet) =
        if entry.DataType.IsSorterPoolSet then parameters.TryFind ParamKeys.sourceGenerationKey else None

    let private selectPinned folder entry parameters reference token =
        match selectedGeneration entry parameters with
        | None -> reference
        | Some generation ->
            if generation < 0 then invalidArg "SourceGeneration" "SourceGeneration must be nonnegative."
            let store = SortopiaFileDb(folder, reference.ProjectId)
            let header = (DataEnvelope.readHeader (store.GetPath reference) token).Envelope
            let query = DataKey.readQuery header.QueryBytes
            if header.Id <> UMX.untag reference.Id || header.QueryId <> UMX.untag reference.QueryId
               || header.ProjectId <> UMX.untag reference.ProjectId || header.IsSetup
               || query.DataType <> reference.DataType || DataKey.hashId header.IdentityBytes <> reference.Id
               || DataKey.hashQueryId header.QueryBytes <> reference.QueryId then invalidOp "Source snapshot identity mismatch."
            if not ((parameterSet.fromBindings query.Parameters).TryFind ParamKeys.generationCurrentKey).IsSome then
                invalidArg "SourceGeneration" "SourceGeneration requires an evolution snapshot; ordinary pool sources have no selectable generation."
            let selected = DataKey.withQueryBinding header.QueryBytes header.IdentityBytes (ParameterBinding.create ParamKeys.generationCurrentKey generation)
            let path = store.GetPath selected.Reference
            if not (File.Exists path) then invalidArg "SourceGeneration" $"SourceGeneration {generation} has no saved permanent snapshot for the selected source run and parameter combination."
            let target = (DataEnvelope.readHeader path token).Envelope
            if target.IdentityBytes <> selected.IdentityBytes || target.Id <> UMX.untag selected.Id || target.QueryId <> UMX.untag selected.QueryId then
                invalidOp "Selected source generation does not match its saved identity."
            selected.Reference
    /// Resolve upstream results using the producer's configuration, not the
    /// consumer's setup projection. Multiple dependency variants are ambiguous.
    let private sourceKey (source: sourceProjectSnapshot) (entry: setupDataTypeConfig) (parameters: parameterSet) =
        if not (Map.containsKey entry.DataType source.Results.DataTypes) then
            invalidOp $"Source project '{source.ProjectName}' does not provide '{entry.DataType}'."
        let settings = source.Results
        let version = settings.FunctionVersion
        let keys =
            (ResultsSourceContracts.resolve settings.FunctionName entry.DataType settings.DataTypes[entry.DataType]).QueryKeys
            |> List.filter (fun key -> not (ParamKeys.hasImplicitDefault key) || parameters.ParamMap.ContainsKey key)
        let parameters =
            match selectedGeneration entry parameters with
            | None -> parameters
            | Some _ when List.contains ParamKeys.sourceGenerationKey.Name keys -> parameters
            | Some generation ->
                if not (List.contains ParamKeys.generationCurrentKey.Name keys) then invalidArg "SourceGeneration" "This source has no evolution generations."
                if generation < 0 then invalidArg "SourceGeneration" "SourceGeneration must be nonnegative."
                parameters.WithBinding(ParameterBinding.create ParamKeys.generationCurrentKey generation)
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
            let reference = selectPinned folder entry parameters reference token
            match (SortopiaFileDb(folder, entry.SourceProjectId) :> ISortopiaDb).Load(reference, token) with
            | Ok value -> value
            | Error error -> invalidOp error
        | None -> loadSourceAt folder source.Snapshot entry parameters token

    let internal findScopedSource (scope: RunExecutionScope) workspaceRoot (entry: setupDataTypeConfig) parameters token =
        let source = scope.FindProject entry.SourceProjectId
                     |> Option.defaultWith (fun () -> invalidOp $"Required project '{entry.SourceProjectId}' was not found.")
        let store = SortopiaFileDb(scopedProjectFolder scope workspaceRoot entry.SourceProjectId, entry.SourceProjectId)
        match pinned entry with
        | Some reference -> selectPinned (scopedProjectFolder scope workspaceRoot entry.SourceProjectId) entry parameters reference token
        | None -> store.FindResultReferences(sourceKey source.Snapshot entry parameters, token) |> oneSource source.Snapshot entry
