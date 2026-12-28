namespace Sortopia.Workspaces.Persistence

open System
open System.Collections.Generic
open System.IO
open System.Threading
open Sortopia.Runs

[<RequireQualifiedAccess>]
type internal ImportFileKind =
    | Ordinary
    | Published
    | Checkpoint
    | Metadata
    | Transient

type internal CopyEntry = {
    RelativePath: string
    Kind: ImportFileKind
    Length: int64
    LastWriteTimeUtc: DateTime
    Hash: string
}

type internal CopySnapshot = {
    Directories: string array
    ExecutionDirectories: Set<string>
    Files: CopyEntry array
}

/// Only Sortopia's own publication paths may change during a deferred import.
/// Parameter files, definitions, and user files (including arbitrary .tmp files) stay protected.
module internal WorkspaceImportFiles =
    let private dataFolders =
        [ for phase in ["setup"; "results"] do
              for kind in SortopiaDataType.kinds do yield Path.Combine("data", phase, kind) ]
        |> Set.ofList
    let private timing = Path.Combine("runParameters", ".timing")
    let private checkpoints = Path.Combine("data", "results", "temporarySnapshots")
    let private pools = Path.Combine("data", "results", "SorterPoolSet")
    let private history = Path.Combine("data", "results", "SorterPoolSummarySet", "GridHistory")
    let private index = Path.Combine(history, "v2")
    let private executionDirectories =
        Set.union dataFolders (set ["data"; Path.Combine("data", "setup"); Path.Combine("data", "results"); timing; checkpoints; history; index])

    let private publishedKind directory (name: string) =
        if directory = timing && WorkspaceDefinitionFiles.HasGuid name then ImportFileKind.Metadata
        elif directory = checkpoints && WorkspaceDefinitionFiles.HasGuid name then ImportFileKind.Checkpoint
        elif dataFolders.Contains directory && WorkspaceDefinitionFiles.HasGuid name then ImportFileKind.Published
        elif directory = pools && name.EndsWith(".kind", StringComparison.Ordinal) && WorkspaceDefinitionFiles.HasGuid (Path.GetFileNameWithoutExtension name) then ImportFileKind.Metadata
        elif directory = index && (Path.GetExtension name = ".idx" || Path.GetExtension name = ".layout")
             && (let key = Path.GetFileNameWithoutExtension name in key.Length = 64 && Seq.forall Uri.IsHexDigit key) then ImportFileKind.Metadata
        else ImportFileKind.Ordinary

    let private classify directory (name: string) =
        if (directory = "data" && name = ".write.lock")
           || (directory = checkpoints && name.EndsWith(".lock", StringComparison.Ordinal) && WorkspaceDefinitionFiles.HasGuid (Path.GetFileNameWithoutExtension name)) then
            ImportFileKind.Transient
        elif name.EndsWith(".tmp", StringComparison.Ordinal) then
            let prefix = Path.GetFileNameWithoutExtension name
            let finalName = Path.GetFileNameWithoutExtension prefix
            let suffix = Path.GetExtension prefix
            if suffix.Length = 33 && fst (Guid.TryParseExact(suffix.Substring(1), "N"))
               && publishedKind directory finalName <> ImportFileKind.Ordinary then ImportFileKind.Transient
            else ImportFileKind.Ordinary
        else publishedKind directory name

    let private entry relative kind (file: FileInfo) =
        { RelativePath = relative; Kind = kind; Length = file.Length; LastWriteTimeUtc = file.LastWriteTimeUtc; Hash = "" }

    // Directory enumeration supplies the attributes, even if an unpublished .tmp
    // disappears between enumeration and inspection. Never open a writer's staging file.
    let inventory (source: string) (token: CancellationToken) =
        token.ThrowIfCancellationRequested()
        if File.Exists source then
            { Directories = [||]; ExecutionDirectories = Set.empty
              Files = [|entry "" ImportFileKind.Ordinary (FileInfo source)|] }
        else
            if not (Directory.Exists source) then raise (DirectoryNotFoundException($"Import source is unavailable: {source}"))
            let directories = ResizeArray<string>([|""|])
            let execution = ResizeArray<string>()
            let files = ResizeArray<CopyEntry>()
            let pending = Stack<string * string option>()
            pending.Push(source, None)
            while pending.Count > 0 do
                token.ThrowIfCancellationRequested()
                let directory, parent = pending.Pop()
                WorkspaceFileSystem.checkDirectory directory
                let entries = DirectoryInfo(directory).GetFileSystemInfos()
                let project =
                    if parent.IsNone && entries |> Array.exists (fun item -> item.Name = "runParameters")
                       && WorkspaceDefinitionFiles.TryKind directory = "project" then Some directory
                    else parent
                let inner = project |> Option.map (fun root -> Path.GetRelativePath(root, directory))
                for item in entries do
                    token.ThrowIfCancellationRequested()
                    let path = item.FullName
                    if item.Attributes.HasFlag(FileAttributes.ReparsePoint) then
                        raise (IOException($"Linked files or folders cannot be copied into a workspace: {path}"))
                    let relative = Path.GetRelativePath(source, path)
                    match item with
                    | :? DirectoryInfo ->
                        directories.Add relative
                        if project |> Option.exists (fun root -> executionDirectories.Contains(Path.GetRelativePath(root, path))) then
                            execution.Add relative
                        pending.Push(path, project)
                    | :? FileInfo as file ->
                        let kind = match inner with Some folder -> classify folder file.Name | None -> ImportFileKind.Ordinary
                        if kind <> ImportFileKind.Transient then files.Add(entry relative kind file)
                    | _ -> raise (IOException($"Unexpected import entry: {path}"))
            { Directories = directories |> Seq.sortBy (fun path -> path.Length, path) |> Seq.toArray
              ExecutionDirectories = Set.ofSeq execution
              Files = files |> Seq.sortBy _.RelativePath |> Seq.toArray }

    let private fixedFile entry = entry.Kind = ImportFileKind.Ordinary || entry.Kind = ImportFileKind.Published

    let validate source (before: CopySnapshot) (current: CopySnapshot) =
        let changed () = raise (IOException($"The import source changed. Remove it from the draft and add it again: {source}"))
        let ordinaryDirs snapshot = snapshot.Directories |> Array.filter (snapshot.ExecutionDirectories.Contains >> not)
        if ordinaryDirs before <> ordinaryDirs current || not (Set.isSubset before.ExecutionDirectories current.ExecutionDirectories) then changed ()
        let remaining = Dictionary<string, CopyEntry>()
        for file in before.Files do
            if fixedFile file then remaining.Add(file.RelativePath, file)
        for file in current.Files do
            if fixedFile file then
                match remaining.TryGetValue(file.RelativePath) with
                | true, previous when previous = file -> remaining.Remove(file.RelativePath) |> ignore
                | false, _ when file.Kind = ImportFileKind.Published -> ()
                | _ -> changed ()
        if remaining.Count > 0 then changed ()

    let published snapshot = snapshot.Files |> Array.filter (fun f -> f.Kind = ImportFileKind.Published)

    // TemporarySnapshots takes an exclusive handle on this marker before
    // replacing or retiring a checkpoint. Share the marker only for the read.
    // Never create a file in a read-only or previously transferred source.
    let checkpointReader (path: string) (token: CancellationToken) =
        let marker = path + ".lock"
        let timer = Diagnostics.Stopwatch.StartNew()
        let rec acquire () =
            token.ThrowIfCancellationRequested()
            try
                if File.GetAttributes(marker).HasFlag(FileAttributes.ReparsePoint) then
                    invalidOp $"Linked checkpoint lock: {marker}"
                new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.Read)
            with
            | :? FileNotFoundException -> null
            | :? IOException when timer.Elapsed < TimeSpan.FromSeconds(30.) ->
                token.WaitHandle.WaitOne(25) |> ignore
                acquire ()
        acquire ()
