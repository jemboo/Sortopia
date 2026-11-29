namespace Sortopia.Evaluation.Sgd

#nowarn "9" // Fixed-size, method-local stack buffers for deterministic member IDs.

open System
open System.Buffers.Binary
open System.Collections.Generic
open System.Security.Cryptography
open Microsoft.FSharp.NativeInterop
open FSharp.UMX
open Sortopia.Core
open Sortopia.Sorting
open Sortopia.Models.Sorting
open Sortopia.Evaluation

/// A shared list node holds only these two integers; its tail is the parent history.
[<Struct>]
type sorterPoolMutationStep = { BirthMutationIndex: int; Birthday: int }

/// Newest birth first. RootId identifies a member of the preceding snapshot.
/// No models, evaluations, or past member objects are retained.
[<Struct>]
type sorterPoolHistory = { RootId: Guid<sorterPoolMemberId>; Steps: sorterPoolMutationStep list }

/// A completed, evaluated member. MutationIndex advances even when its children lose.
type sorterPoolMember = {
    Id: Guid<sorterPoolMemberId>
    Model: sorterModel
    MutationIndex: int
    MutationMod: int
    Birthday: int
    ParentId: Guid<sorterPoolMemberId> option
    Evaluation: sorterEval
    History: sorterPoolHistory
}

/// One deterministic birth, without retaining the ancestor's model or evaluation.
[<Struct>]
type sorterPoolBirth = {
    Id: Guid<sorterPoolMemberId>
    ParentId: Guid<sorterPoolMemberId>
    BirthMutationIndex: int
    Birthday: int
}

/// Shared interval metadata. The surviving members own the reachable histories.
type sorterPoolGenealogy = {
    Version: int
    BaseGeneration: int
    BaseFingerprint: Guid
    MutatorId: Guid<sorterModelMutatorId>
    MutationMod: int
}

type sorterPool = {
    Id: Guid<sorterPoolId>
    RawCeLength: int
    Members: sorterPoolMember array
    Genealogy: sorterPoolGenealogy option
}

/// Population at one generation; model prefixes and mutation cursors are preserved.
/// Sampled history is stored separately as SorterPoolSummarySet results.
type sorterPoolSet = {
    Generation: int
    TestsId: Guid<sortableTestsId>
    Pools: sorterPool array
}

module SorterPoolHistory =
    let empty = { RootId = UMX.tag Guid.Empty; Steps = [] }
    let root memberId = { RootId = memberId; Steps = [] }
    let extend index birthday history =
        { history with Steps = { BirthMutationIndex = index; Birthday = birthday } :: history.Steps }
    let makeMemberId (parentId: Guid<sorterPoolMemberId>) (cursor: int) (mutatorId: Guid<sorterModelMutatorId>) : Guid<sorterPoolMemberId> =
        // Exactly GuidUtils.guidFromObjs [parentId; cursor; mutatorId]: type markers,
        // .NET GUID byte order, little-endian int, and the first 16 SHA-256 bytes.
        // Checkpoints regenerate this ID for every reachable birth; avoid boxing,
        // streams, lists, and byte arrays for each one. No per-node cache is retained.
        let input = Span<byte>(NativePtr.toVoidPtr (NativePtr.stackalloc<byte> 39), 39)
        input[0] <- 0x04uy
        (UMX.untag parentId: Guid).TryWriteBytes(input.Slice(1, 16)) |> ignore
        input[17] <- 0x03uy
        BinaryPrimitives.WriteInt32LittleEndian(input.Slice(18, 4), cursor)
        input[22] <- 0x04uy
        (UMX.untag mutatorId: Guid).TryWriteBytes(input.Slice(23, 16)) |> ignore
        let digest = Span<byte>(NativePtr.toVoidPtr (NativePtr.stackalloc<byte> 32), 32)
        SHA256.HashData(Span<byte>.op_Implicit input, digest) |> ignore
        Guid(Span<byte>.op_Implicit (digest.Slice(0, 16))) |> UMX.tag

    /// Iterative traversal, memoized by list identity. Used only at validation and
    /// persistence boundaries, never in the generation loop. Also accepts equivalent
    /// unshared tails from library callers, emitting each deterministic birth once.
    let internal visit generation (pool: sorterPool) =
        let invalid () = invalidArg "value" "Invalid or incomplete survivor genealogy."
        let genealogy = pool.Genealogy |> Option.defaultWith invalid
        // Both indexes point into one compact birth buffer. Do not duplicate the
        // full birth record in dictionaries or collect a second emitted buffer.
        let nodes = Dictionary<sorterPoolMutationStep list, struct (Guid<sorterPoolMemberId> * int)>(HashIdentity.Reference)
        let byId = Dictionary<Guid<sorterPoolMemberId>, int>()
        let births = ResizeArray<sorterPoolBirth>()
        let roots = HashSet<Guid<sorterPoolMemberId>>()
        let path = ResizeArray<sorterPoolMutationStep list>()
        for memberValue in pool.Members do
            let history = memberValue.History
            if %history.RootId = Guid.Empty || isNull (box history.Steps) || memberValue.MutationMod <> genealogy.MutationMod then invalid ()
            roots.Add history.RootId |> ignore
            path.Clear()
            let mutable cursor = history.Steps
            while not (List.isEmpty cursor) && not (nodes.ContainsKey cursor) do
                path.Add cursor
                cursor <- cursor.Tail
            let mutable parentId = history.RootId
            let mutable birthday = genealogy.BaseGeneration - 1
            if not (List.isEmpty cursor) then
                let struct (rootId, index) = nodes[cursor]
                if rootId <> history.RootId then invalid ()
                parentId <- births[index].Id
                birthday <- cursor.Head.Birthday
            for index = path.Count - 1 downto 0 do
                let node = path[index]
                let step = node.Head
                if step.BirthMutationIndex < 0 || step.Birthday <= birthday || step.Birthday >= generation then invalid ()
                let id = makeMemberId parentId step.BirthMutationIndex genealogy.MutatorId
                let birth = { Id = id; ParentId = parentId; BirthMutationIndex = step.BirthMutationIndex; Birthday = step.Birthday }
                let birthIndex =
                    match byId.TryGetValue id with
                    | true, previous ->
                        if births[previous] <> birth then invalid ()
                        previous
                    | _ ->
                        let index = births.Count
                        byId.Add(id, index)
                        births.Add birth
                        index
                nodes.Add(node, struct (history.RootId, birthIndex))
                parentId <- id
                birthday <- step.Birthday
            if parentId <> memberValue.Id then invalid ()
            if not (List.isEmpty history.Steps) then
                let birth = births[byId[memberValue.Id]]
                if memberValue.ParentId <> Some birth.ParentId || memberValue.Birthday <> birth.Birthday then invalid ()
        if roots |> Seq.exists byId.ContainsKey then invalid ()
        let roots = roots |> Seq.toArray
        Array.sortInPlace roots
        roots, births

    /// Same parent-before-child order as the original array tracker and v3 files.
    let internal flattenAt generation (pool: sorterPool) =
        let roots, collected = visit generation pool
        let births = collected.ToArray()
        // Preserve the v3 order without allocating tuple keys during comparison.
        Array.sortInPlaceWith (fun a b ->
            let birthday = compare a.Birthday b.Birthday
            if birthday <> 0 then birthday else
            let parent = (UMX.untag a.ParentId: Guid).CompareTo(UMX.untag b.ParentId: Guid)
            if parent <> 0 then parent else compare a.BirthMutationIndex b.BirthMutationIndex) births
        roots, births

    let flatten pool = flattenAt Int32.MaxValue pool

module SorterPoolSet =
    let private validateGenealogyHeader generation (genealogy: sorterPoolGenealogy) =
        let invalid () = invalidArg "value" "Invalid or incomplete survivor genealogy."
        if isNull (box genealogy) || genealogy.Version <> 1
           || genealogy.BaseGeneration < 0 || genealogy.BaseGeneration > generation
           || genealogy.BaseFingerprint = Guid.Empty || %genealogy.MutatorId = Guid.Empty then invalid ()

    /// Compact legacy evaluations without changing models, identities or cursors.
    let toV1 (value: sorterPoolSet) =
        let pools = value.Pools |> Array.map (fun pool ->
            if pool.Members |> Array.forall (fun m -> match m.Evaluation with sorterEval.V1 _ -> true | _ -> false) then pool
            else
                let members = pool.Members |> Array.map (fun m -> { m with Evaluation = SorterEval.toV1 m.Evaluation })
                { pool with Members = members })
        { value with Pools = pools }

    let private validateWith inspectGenealogy (value: sorterPoolSet) =
        if value.Generation < 0 || %value.TestsId = Guid.Empty then invalidArg "value" "Invalid SGD generation or tests identity."
        if isNull value.Pools || value.Pools.Length = 0 then invalidArg "value" "An SGD result needs pools."
        let unique name ids =
            if ids |> Array.contains Guid.Empty || (Array.distinct ids).Length <> ids.Length then
                invalidArg "value" $"Invalid or duplicate {name} identities."
        unique "pool" (value.Pools |> Array.map (fun pool -> %pool.Id))
        for pool in value.Pools do
            if pool.RawCeLength < 0 || isNull pool.Members || pool.Members.Length = 0 then invalidArg "value" "Invalid SGD pool."
            unique "member" (pool.Members |> Array.map (fun memberValue -> %memberValue.Id))
            for memberValue in pool.Members do
                if memberValue.MutationIndex < 0 || memberValue.Birthday < 0 || memberValue.Birthday > value.Generation then
                    invalidArg "value" "Invalid SGD mutation cursor or birthday."
                if SorterModel.getChannelCount memberValue.Model <> SorterEval.getChannelCount memberValue.Evaluation then
                    invalidArg "value" "SGD model and evaluation widths differ."
            match pool.Genealogy with
            | Some genealogy ->
                validateGenealogyHeader value.Generation genealogy
                inspectGenealogy value.Generation pool
            | None ->
                if pool.Members |> Array.exists (fun m -> m.History <> SorterPoolHistory.empty) then
                    invalidArg "value" "A member history requires genealogy metadata."
        value

    let validate value =
        validateWith (fun generation pool -> SorterPoolHistory.visit generation pool |> ignore) value

    /// Validate and flatten once when writing a snapshot; no second history walk.
    let flatten value =
        let flattened = Dictionary<Guid<sorterPoolId>, Guid<sorterPoolMemberId> array * sorterPoolBirth array>()
        validateWith (fun generation pool -> flattened.Add(pool.Id, SorterPoolHistory.flattenAt generation pool)) value |> ignore
        value.Pools |> Array.map (fun pool ->
            match flattened.TryGetValue pool.Id with
            | true, history -> Some history
            | _ -> None)
