namespace Sortopia.Evaluation.Sgd

#nowarn "9" // Fixed-size, method-local stack buffers for deterministic member IDs.

open System
open System.Buffers.Binary
open System.Collections.Generic
open System.Security.Cryptography
open Microsoft.FSharp.NativeInterop
open FSharp.UMX
open Sortopia.Core
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Models.Sorting
open Sortopia.Evaluation

/// A shared list node holds only these two integers; its tail is the parent history.
[<Struct>]
type sorterPoolMutationStep = { BirthMutationIndex: int<mutationIndex>; Birthday: int<generation> }

/// Newest birth first. RootId identifies a member of the preceding snapshot.
/// No models, evaluations, or past member objects are retained.
[<Struct>]
type sorterPoolHistory = { RootId: Guid<sorterPoolMemberId>; Steps: sorterPoolMutationStep list }

/// A completed, evaluated member. MutationIndex advances even when its children lose.
type sorterPoolMember = {
    Id: Guid<sorterPoolMemberId>
    Model: sorterModel
    MutationIndex: int<mutationIndex>
    MutationMod: int<mutationMod>
    Birthday: int<generation>
    /// Number of generations in the population, or zero for unlimited retention.
    Lifespan: int<generation>
    ParentId: Guid<sorterPoolMemberId> option
    Evaluation: sorterEval
    History: sorterPoolHistory
}
with
    // A child's Birthday records the transition that produced it. Seeds are
    // already present at generation zero. Subtract before comparing to avoid overflow.
    member m.HasExpired(generation: int<generation>) =
        m.Lifespan > 0<generation> &&
        generation - m.Birthday - (if m.ParentId.IsSome then 1<generation> else 0<generation>) >= m.Lifespan

/// One deterministic birth, without retaining the ancestor's model or evaluation.
[<Struct>]
type sorterPoolBirth = {
    Id: Guid<sorterPoolMemberId>
    ParentId: Guid<sorterPoolMemberId>
    BirthMutationIndex: int<mutationIndex>
    Birthday: int<generation>
}

/// Shared interval metadata. The surviving members own the reachable histories.
type sorterPoolGenealogy = {
    Version: int<genealogyVersion>
    BaseGeneration: int<generation>
    BaseFingerprint: Guid<sorterPoolFingerprint>
    MutatorId: Guid<sorterModelMutatorId>
    MutationMod: int<mutationMod>
}

type sorterPool = {
    Id: Guid<sorterPoolId>
    /// Legacy name: this is an inclusive last-CE cutoff, not a CE count.
    RawCeLength: int<ceIndex>
    Members: sorterPoolMember array
    Genealogy: sorterPoolGenealogy option
}

/// An injective placement of all pools on a rectangular integer torus.
/// Axis i has Lengths[i] sites; stored coordinates are in 0..Lengths[i]-1.
type sorterPoolLattice = {
    Lengths: int<latticeDistance> array
    Positions: Map<Guid<sorterPoolId>, latticePoint>
}
with
    member this.Dimension : int<latticeDimension> = UMX.tag this.Lengths.Length
    /// Total lattice sites, including unoccupied ones; bigint avoids overflow.
    member this.Count : bigint =
        this.Lengths |> Array.fold (fun count length -> count * bigint (int length)) 1I

module SorterPoolLattice =
    let private validateLengths (lengths: int<latticeDistance> array) =
        if isNull lengths || lengths.Length = 0 || lengths |> Array.exists (fun length -> length <= 0<latticeDistance>) then
            invalidArg "lengths" "A toroidal pool lattice needs a positive length for each dimension."

    let private validatePoint (lengths: int<latticeDistance> array) (point: latticePoint) =
        if isNull point.Coords || point.Dimension <> UMX.tag lengths.Length then
            invalidArg "point" "Every pool position must match the lattice dimension."

    let private wrap (lengths: int<latticeDistance> array) (point: latticePoint) =
        validatePoint lengths point
        point.Coords |> Array.mapi (fun axis coordinate ->
            let remainder = coordinate % lengths[axis]
            if remainder < 0<latticeDistance> then remainder + lengths[axis] else remainder)
        |> latticePoint.create

    /// Wrap signed coordinates independently on each axis, including negative multiples.
    let wrapPoint lengths point =
        validateLengths lengths
        wrap lengths point

    let validate poolIds (value: sorterPoolLattice) =
        if isNull (box value) || isNull (box value.Positions) then
            invalidArg "lattice" "A pool lattice needs lengths and positions."
        validateLengths value.Lengths
        let ids = Set.ofSeq poolIds
        if Set.isEmpty ids || Set.contains (UMX.tag Guid.Empty) ids || (value.Positions |> Map.keys |> Set.ofSeq) <> ids then
            invalidArg "lattice" "A pool lattice must map exactly the member pool identities."
        let points = HashSet<int<latticeDistance> array>(HashIdentity.Structural)
        for KeyValue(_, point) in value.Positions do
            validatePoint value.Lengths point
            point.Coords |> Array.iteri (fun axis coordinate ->
                if coordinate < 0<latticeDistance> || coordinate >= value.Lengths[axis] then
                    invalidArg "lattice" "Stored pool positions must lie within the toroidal lattice lengths.")
            if not (points.Add point.Coords) then
                invalidArg "lattice" "Each pool must occupy a distinct lattice point."
        value

    /// Normalize coordinates and reject collisions after wrapping.
    let create lengths positions =
        validateLengths lengths
        if isNull (box positions) then nullArg "positions"
        let lengths = Array.copy lengths
        { Lengths = lengths; Positions = positions |> Map.map (fun _ point -> wrap lengths point) }
        |> validate (positions |> Map.keys)

    /// Preserve coordinates when selecting or reordering a subset of pools.
    let restrict poolIds (value: sorterPoolLattice) =
        let ids = Set.ofSeq poolIds
        { value with Positions = value.Positions |> Map.filter (fun id _ -> ids.Contains id) }

/// Population at one generation; model prefixes and mutation cursors are preserved.
/// Sampled history is stored separately as SorterPoolSummarySet results.
type sorterPoolSet = {
    Generation: int<generation>
    TestsId: Guid<sortableTestsId>
    Pools: sorterPool array
    Lattice: sorterPoolLattice option
}

/// The first coordinate is the horizontal axis in the Grid viewer.
type poolSelectionMeasures = { Left: sorterEvalMeasure; Right: sorterEvalMeasure }

module PoolSelectionMeasures =
    let uniform measure = { Left = measure; Right = measure }

    let byPosition measures project width =
        let left = project measures.Left
        if measures.Left = measures.Right then fun (_: latticePoint option) -> left
        else
            let right = project measures.Right
            let split = width / 2
            function
            | Some (point: latticePoint) when width > 0 ->
                if int point.Coords[0] < split then left else right
            | _ -> invalidArg "source" "Different left and right measures require lattice coordinates."

    /// Pool order is stable during evolution but need not follow coordinate order.
    /// Build the lookup once, outside the generation and candidate loops.
    let byPool measures project (snapshot: sorterPoolSet) =
        if measures.Left = measures.Right then
            let value = project measures.Left
            fun (_: int) -> value
        else
            let lattice = snapshot.Lattice |> Option.defaultWith (fun () -> invalidArg "source" "Split scoring requires a lattice.")
            let select = byPosition measures project (int lattice.Lengths[0])
            let values = snapshot.Pools |> Array.map (fun pool -> select (Some lattice.Positions[pool.Id]))
            fun index -> values[index]

module SorterPoolHistory =
    let empty = { RootId = UMX.tag Guid.Empty; Steps = [] }
    let root memberId = { RootId = memberId; Steps = [] }
    let extend index birthday history =
        { history with Steps = { BirthMutationIndex = index; Birthday = birthday } :: history.Steps }
    let makeMemberId (parentId: Guid<sorterPoolMemberId>) (cursor: int<mutationIndex>) (mutatorId: Guid<sorterModelMutatorId>) : Guid<sorterPoolMemberId> =
        // Exactly GuidUtils.guidFromObjs [parentId; cursor; mutatorId]: type markers,
        // .NET GUID byte order, little-endian int, and the first 16 SHA-256 bytes.
        // Checkpoints regenerate this ID for every reachable birth; avoid boxing,
        // streams, lists, and byte arrays for each one. No per-node cache is retained.
        let input = Span<byte>(NativePtr.toVoidPtr (NativePtr.stackalloc<byte> 39), 39)
        input[0] <- 0x04uy
        (UMX.untag parentId: Guid).TryWriteBytes(input.Slice(1, 16)) |> ignore
        input[17] <- 0x03uy
        BinaryPrimitives.WriteInt32LittleEndian(input.Slice(18, 4), %cursor)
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
            let mutable birthday = genealogy.BaseGeneration - 1<generation>
            if not (List.isEmpty cursor) then
                let struct (rootId, index) = nodes[cursor]
                if rootId <> history.RootId then invalid ()
                parentId <- births[index].Id
                birthday <- cursor.Head.Birthday
            for index = path.Count - 1 downto 0 do
                let node = path[index]
                let step = node.Head
                if step.BirthMutationIndex < 0<mutationIndex> || step.Birthday <= birthday || step.Birthday >= generation then invalid ()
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

    let flatten pool = flattenAt (UMX.tag Int32.MaxValue) pool

module SorterPoolSet =
    /// A pool may be empty. A source as a whole must have one unambiguous model kind.
    let getModelKind (value: sorterPoolSet) =
        let mutable detected = ValueNone
        for pool in value.Pools do
            for memberValue in pool.Members do
                let kind = memberValue.Model.Kind
                match detected with
                | ValueNone -> detected <- ValueSome kind
                | ValueSome expected when expected <> kind ->
                    invalidArg "source" $"A toroidal source must have one model kind. Found {SorterModelKind.toString expected} and {SorterModelKind.toString kind}."
                | _ -> ()
        match detected with
        | ValueSome kind -> kind
        | ValueNone -> invalidArg "source" "Cannot determine the model kind from an entirely empty SorterPoolSet."

    let private validateGenealogyHeader generation (genealogy: sorterPoolGenealogy) =
        let invalid () = invalidArg "value" "Invalid or incomplete survivor genealogy."
        if isNull (box genealogy) || (genealogy.Version <> 1<genealogyVersion> && genealogy.Version <> 2<genealogyVersion>)
           || genealogy.BaseGeneration < 0<generation> || genealogy.BaseGeneration > generation
           || %genealogy.BaseFingerprint = Guid.Empty || %genealogy.MutatorId = Guid.Empty then invalid ()

    /// Compact legacy evaluations without changing models, identities or cursors.
    let toV1 (value: sorterPoolSet) =
        let pools = value.Pools |> Array.map (fun pool ->
            if pool.Members |> Array.forall (fun m -> match m.Evaluation with sorterEval.V1 _ -> true | _ -> false) then pool
            else
                let members = pool.Members |> Array.map (fun m -> { m with Evaluation = SorterEval.toV1 m.Evaluation })
                { pool with Members = members })
        { value with Pools = pools }

    let private validateWith inspectGenealogy (value: sorterPoolSet) =
        if value.Generation < 0<generation> || %value.TestsId = Guid.Empty then invalidArg "value" "Invalid SGD generation or tests identity."
        if isNull value.Pools || value.Pools.Length = 0 then invalidArg "value" "An SGD result needs pools."
        let unique name ids =
            if ids |> Array.contains Guid.Empty || (Array.distinct ids).Length <> ids.Length then
                invalidArg "value" $"Invalid or duplicate {name} identities."
        unique "pool" (value.Pools |> Array.map (fun pool -> %pool.Id))
        value.Lattice |> Option.iter (fun lattice ->
            SorterPoolLattice.validate (value.Pools |> Seq.map _.Id) lattice |> ignore)
        for pool in value.Pools do
            if pool.RawCeLength < 0<ceIndex> || isNull pool.Members then
                invalidArg "value" "Invalid SGD pool."
            unique "member" (pool.Members |> Array.map (fun memberValue -> %memberValue.Id))
            for memberValue in pool.Members do
                if memberValue.MutationIndex < 0<mutationIndex> || memberValue.Birthday < 0<generation> || memberValue.Birthday > value.Generation then
                    invalidArg "value" "Invalid SGD mutation cursor or birthday."
                if memberValue.Lifespan < 0<generation> || memberValue.HasExpired value.Generation then
                    invalidArg "value" "Invalid lifespan or expired SGD pool member."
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

    /// Attach a complete toroidal placement; wrapped positions must be distinct.
    let withLattice lengths positions value =
        { value with Lattice = Some (SorterPoolLattice.create lengths positions) } |> validate

    let withoutLattice value = { value with Lattice = None }

    let tryGetPosition poolId value =
        value.Lattice |> Option.bind (fun lattice -> Map.tryFind poolId lattice.Positions)

    /// Wrap the point on each axis and return its pool, or None for an empty site
    /// or an unmapped set. A mapped set requires the point's dimension to match.
    let tryGetPoolAt point (value: sorterPoolSet) : sorterPool option =
        value.Lattice |> Option.bind (fun lattice ->
            let wrapped = SorterPoolLattice.wrapPoint lattice.Lengths point
            lattice.Positions
            |> Map.tryFindKey (fun _ position -> position.Coords = wrapped.Coords)
            |> Option.bind (fun poolId -> value.Pools |> Array.tryFind (fun pool -> pool.Id = poolId)))

    /// Pools one step away along a single axis, wrapping at each boundary.
    /// Empty sites and the queried pool are excluded; results follow Pools order.
    /// Returns no neighbors when the set is unmapped or poolId has no position.
    let getNeighbors poolId (value: sorterPoolSet) : sorterPool array =
        match value.Lattice with
        | None -> [||]
        | Some lattice ->
            match Map.tryFind poolId lattice.Positions with
            | None -> [||]
            | Some point ->
                let neighbors = HashSet<int<latticeDistance> array>(HashIdentity.Structural)
                lattice.Lengths |> Array.iteri (fun axis length ->
                    if length > 1<latticeDistance> then
                        let previous = Array.copy point.Coords
                        previous[axis] <- if point[axis] = 0<latticeDistance> then length - 1<latticeDistance> else point[axis] - 1<latticeDistance>
                        neighbors.Add previous |> ignore
                        if length > 2<latticeDistance> then
                            let next = Array.copy point.Coords
                            next[axis] <- if point[axis] = length - 1<latticeDistance> then 0<latticeDistance> else point[axis] + 1<latticeDistance>
                            neighbors.Add next |> ignore)
                value.Pools |> Array.filter (fun pool ->
                    pool.Id <> poolId && neighbors.Contains lattice.Positions[pool.Id].Coords)

    /// Validate and flatten once when writing a snapshot; no second history walk.
    let flatten value =
        let flattened = Dictionary<Guid<sorterPoolId>, Guid<sorterPoolMemberId> array * sorterPoolBirth array>()
        validateWith (fun generation pool -> flattened.Add(pool.Id, SorterPoolHistory.flattenAt generation pool)) value |> ignore
        value.Pools |> Array.map (fun pool ->
            match flattened.TryGetValue pool.Id with
            | true, history -> Some history
            | _ -> None)

type sorterPoolSet with
    member this.ModelKind = SorterPoolSet.getModelKind this
