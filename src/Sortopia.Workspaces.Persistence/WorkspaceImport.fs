namespace Sortopia.Workspaces.Persistence

open System.IO
open System.Threading
open Sortopia.Workspaces.Serialization

/// A loaded import and its deferred copy. A null copy means attaching in place.
type WorkspaceImport<'T> = { Definition: 'T; Copy: WorkspaceFolderCopy }

/// Prepares imports without writing files. Project and run identities travel with their data.
[<AbstractClass; Sealed>]
type WorkspaceImport private () =
    static member private Prepare(workspaceRoot: string, source: string, destination: string, token: CancellationToken, load, reidentify) =
        let copy = WorkspaceFolderCopy.Prepare(workspaceRoot, source, destination, token)
        let definition = load source token
        let result =
            if isNull copy then { Definition = definition; Copy = null }
            else
                // Modules may arrive in separate saves, in either order. Their source references
                // resolve by project ID in the receiving workspace. Generated files also embed run IDs.
                let root = Path.GetFullPath workspaceRoot
                let externalSource = not (WorkspaceFolderCopy.Inside(root, copy.SourceFolder))
                let keepProjectIds folder = externalSource || WorkspaceGeneratedFiles.hasFiles root folder token
                let identities = WorkspaceImportIdentity(copy.SourceFolder, keepProjectIds)
                let definition = reidentify definition identities
                let copy = copy.WithOriginalIds(identities.OriginalIds)
                copy.ValidateSource(token)
                { Definition = definition; Copy = copy }
        token.ThrowIfCancellationRequested()
        result

    static member PrepareModule(workspaceRoot: string, source: string, destination: string, token: CancellationToken) =
        WorkspaceImport.Prepare(workspaceRoot, source, destination, token, WorkspaceDisk.loadModuleDocument,
            fun value ids -> ids.Reidentify value)

    static member PrepareProject(workspaceRoot: string, source: string, destination: string, token: CancellationToken) =
        WorkspaceImport.Prepare(workspaceRoot, source, destination, token, WorkspaceDisk.loadProjectDocument,
            fun value ids -> ids.Reidentify value)
