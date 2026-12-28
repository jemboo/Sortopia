namespace Sortopia.Workspaces.Persistence

open System
open System.Collections.Generic
open System.IO
open Sortopia.Workspaces.Serialization

/// Allocate the imported subtree before remapping references, without parsing draft values.
type internal WorkspaceImportIdentity(source: string, keepProjectIds: string -> bool) =
    let replacements = Dictionary<Guid, Guid>()
    let replace id = match replacements.TryGetValue(id) with true, value -> value | _ -> id
    let allocate keep id =
        let replacement = if keep then id else Guid.NewGuid()
        if not (replacements.TryAdd(id, replacement)) then invalidArg "id" $"Duplicate entity ID in import: {id}"
    let allocateProject folder (value: ProjectDocument) =
        let keep = keepProjectIds folder
        allocate keep value.Definition.id
        value.Runs |> Array.iter (fun run -> allocate keep run.id)
    let rec allocateModule folder (value: ModuleDocument) =
        allocate false value.Definition.id
        for child in value.Modules do allocateModule (Path.Combine(folder, child.Definition.moduleName)) child
        for project in value.Projects do allocateProject (Path.Combine(folder, project.Definition.projectName)) project
    let mapNullable map value = if isNull (box value) then value else map value
    let origin (value: inheritedFromDto) = mapNullable (fun value -> { value with moduleId = replace value.moduleId }) value
    let sources entries =
        if isNull entries then null
        else entries |> Array.map (fun (entry: setupSourceConfigDto) -> { entry with sourceProjectId = if isNull (box entry.sourceData) then replace entry.sourceProjectId else entry.sourceProjectId })
    let settings (value: projectSettingsDto) = mapNullable (fun value ->
        { value with setupDataTypes = value.setupDataTypes |> mapNullable (Array.map (fun entry -> { entry with sourceProjectId = if isNull (box entry.sourceData) then replace entry.sourceProjectId else entry.sourceProjectId })) }) value
    let rewriteProject (value: ProjectDocument) =
        let dto = value.Definition
        let id = replacements[dto.id]
        { Definition = { dto with id = id
                                  state = ProjectLifecycle.map settings (fun local -> { local with setupSources = sources local.setupSources }) origin dto.state }
          Runs = value.Runs |> Array.map (fun run -> { run with id = replacements[run.id]; parentProjectId = id }) }
    let rec rewriteModule (value: ModuleDocument) =
        let dto = value.Definition
        { Definition = { dto with id = replacements[dto.id]; inheritedFrom = origin dto.inheritedFrom
                                  inheritedDefaults = { dto.inheritedDefaults with setupSources = sources dto.inheritedDefaults.setupSources }
                                  localOverrides = { dto.localOverrides with setupSources = sources dto.localOverrides.setupSources } }
          Modules = value.Modules |> Array.map rewriteModule
          Projects = value.Projects |> Array.map rewriteProject }
    member _.OriginalIds : IReadOnlyDictionary<Guid, Guid> =
        let ids = Dictionary<Guid, Guid>()
        for KeyValue(original, replacement) in replacements do ids.Add(replacement, original)
        ids
    member _.Reidentify(value: ProjectDocument) =
        WorkspaceDocument.validateProject value |> ignore
        allocateProject source value
        rewriteProject value |> WorkspaceDocument.validateProject
    member _.Reidentify(value: ModuleDocument) =
        WorkspaceDocument.validateModule value |> ignore
        allocateModule source value
        rewriteModule value |> WorkspaceDocument.validateModule
