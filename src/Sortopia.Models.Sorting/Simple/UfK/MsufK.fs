namespace Sortopia.Models.Sorting.Simple.UfK

open System
open System.Numerics
open FSharp.UMX
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple

module MsufK =
    /// Strip as many doublings as possible without going below the smallest MSRS stage.
    let seedWidth width =
        GenerationValidation.width sorterEncoding.MsufK width
        let mutable seed = width
        while seed >= 8 && seed % 4 = 0 do seed <- seed / 2
        seed

    let unfoldingWidths width =
        GenerationValidation.unfoldingWidths sorterEncoding.MsufK (seedWidth width) width

/// The seed and decisions are the heritable data. A seed can contain an odd
/// number of two-orbits, including a final orbit without a partner.
[<NoComparison>]
type msufKStage =
    private { seed: permRs; steps: twoOrbitUfStep array; order: int }
    static member create (seed: permRs) (steps: twoOrbitUfStep array) =
        if isNull steps then nullArg "steps"
        let mutable order = int seed.Order
        for i in 0 .. order - 1 do
            if seed.Permutation.permute i = i then invalidArg "seed" "The seed must pair every channel."
        for step in steps do
            if step.Order <> order || order > Int32.MaxValue / 2 then
                invalidArg "steps" "Each unfolding step must take the preceding stage width and double it."
            order <- 2 * order
        { seed = seed; steps = Array.copy steps; order = order }

    member x.Seed = x.seed
    member x.Steps = Array.copy x.steps
    member x.Order = x.order
    member x.MakePerm_Si =
        if x.steps.Length = 0 then x.seed.PermSi
        else
            let mutable pairs =
                x.seed.PermSi |> PermSi.getTwoOrbits
                |> TwoOrbitPairOps.fromTwoOrbits (int x.seed.Order) |> Seq.toArray
            for step in x.steps do pairs <- TwoOrbitUfStep.unfoldTwoOrbitPairs step pairs
            PermSi.fromTwoOrbitPair pairs

    member internal x.Mutate(seed, mapStep: int -> twoOrbitUfStep -> twoOrbitUfStep) =
        let mutable changed = null
        for i in 0 .. x.steps.Length - 1 do
            let step = mapStep i x.steps[i]
            if not (obj.ReferenceEquals(step, x.steps[i])) then
                if isNull changed then changed <- Array.copy x.steps
                changed[i] <- step
        if isNull changed && obj.ReferenceEquals(seed, x.seed) then x
        else { x with seed = seed; steps = if isNull changed then x.steps else changed }

/// On disk and in memory, each stage is a seed byte followed by one base-3
/// unfolding byte. Keep the ordering of both tables stable across releases.
module private Packed20 =
    [<Literal>]
    let SeedCount = 81
    [<Literal>]
    let StepCount = 243 // 3^5

    // Enumerate complete reflection-symmetric matchings in lexicographic
    // order. Choosing the lowest available endpoint forces its mirror too.
    let private seeds = lazy (
        let result = ResizeArray<permRs>()
        let rec visit (partners: int[]) =
            match Array.tryFindIndex ((=) -1) partners with
            | None -> result.Add(permRs.create partners)
            | Some i ->
                for j = i + 1 to 9 do
                    if partners[j] = -1 then
                        let next = Array.copy partners
                        next[i] <- j
                        next[j] <- i
                        next[9 - i] <- 9 - j
                        next[9 - j] <- 9 - i
                        visit next
        visit (Array.create 10 -1)
        if result.Count <> SeedCount then invalidOp "Incorrect 10-channel MSRS seed table."
        result.ToArray())

    // The first half determines the reflected half. No permutation array copy.
    let private key (seed: permRs) =
        let mutable value = 0
        for i = 0 to 4 do
            value <- value * 10 + seed.Permutation.permute i
        value

    let private indexes = lazy (seeds.Value |> Array.mapi (fun i seed -> key seed, byte i) |> dict)
    let private seedIndex seed = indexes.Value[key seed]

    let private digit = function
        | opsGenMode.Ortho -> 0
        | opsGenMode.Para -> 1
        | opsGenMode.SelfRefl -> 2

    let private mode = function
        | 0 -> opsGenMode.Ortho
        | 1 -> opsGenMode.Para
        | _ -> opsGenMode.SelfRefl

    // The first unfolding decision occupies the least significant trit.
    let private steps = lazy (
        Array.init StepCount (fun code ->
            let mutable n = code
            let decisions = Array.init 5 (fun _ ->
                let kind = mode (n % 3) |> OpsGenMode.toTwoOrbitPairType
                n <- n / 3
                kind)
            twoOrbitUfStep.create decisions 10))

    let validateCopy (bytes: byte[]) =
        if isNull bytes || bytes.Length = 0 || bytes.Length % 2 <> 0 then
            invalidArg "bytes" "Expected two bytes per 20-channel MSUF_K stage."
        GenerationValidation.dimensions sorterEncoding.MsufK 20<channelCount> (UMX.tag (bytes.Length / 2))
        let copy = Array.copy bytes
        for i in 0 .. 2 .. copy.Length - 1 do
            if int copy[i] >= SeedCount || int copy[i+1] >= StepCount then
                invalidArg "bytes" "Invalid 20-channel MSUF_K stage code."
        copy

    let pack (stages: msufKStage[]) =
        let result = Array.zeroCreate<byte> (2 * stages.Length)
        for i = 0 to stages.Length - 1 do
            let stage = stages[i]
            result[2*i] <- seedIndex stage.Seed
            let decisions = stage.steps[0].TwoOrbitPairTypes
            let mutable code = 0
            for j = 4 downto 0 do
                code <- 3 * code + digit (OpsGenMode.fromTwoOrbitType decisions[j])
            result[2*i+1] <- byte code
        result

    let generate count nextIndex nextFloat seedRates (stepRates: opsGenRates) =
        let result = Array.zeroCreate<byte> (2 * count)
        for i in 0 .. 2 .. result.Length - 1 do
            result[i] <- PermRsOps.makeRandomPerm_Rs nextIndex nextFloat seedRates 10 |> seedIndex
            let mutable code = 0
            let mutable place = 1
            for _ = 1 to 5 do
                code <- code + place * digit (stepRates.PickMode nextFloat)
                place <- place * 3
            result[i+1] <- byte code
        result

    let mutate (parent: byte[]) nextIndex nextFloat (actions: opsActionRates) (rates: opsTransitionRates) =
        let result = Array.zeroCreate<byte> parent.Length
        let table = seeds.Value
        for i in 0 .. 2 .. parent.Length - 1 do
            result[i] <-
                match actions.PickMode nextFloat with
                | opsActionMode.NoAction -> parent[i]
                | action -> PermRsOps.mutatePerm_Rs nextIndex action table[int parent[i]] |> seedIndex
            // Mutate even inactive stages, preserving the original draw order.
            let mutable original = int parent[i+1]
            let mutable code = 0
            let mutable place = 1
            for _ = 1 to 5 do
                let decision = rates.TransitionMode nextFloat (mode (original % 3))
                code <- code + place * digit decision
                place <- place * 3
                original <- original / 3
            result[i+1] <- byte code
        result

    let private stage seed step = msufKStage.create seeds.Value[seed] [| steps.Value[step] |]

    let unpack (bytes: byte[]) =
        Array.init (bytes.Length / 2) (fun i -> stage (int bytes[2*i]) (int bytes[2*i+1]))

    // One immutable flat table, safely published on first use. Several
    // genotypes can expand identically, but must mutate independently.
    let private expansions = lazy (
        let result = Array.zeroCreate<ce> (SeedCount * StepCount * 10)
        for seed = 0 to SeedCount - 1 do
            for step = 0 to StepCount - 1 do
                let ces = Ce.fromPermSi (stage seed step).MakePerm_Si
                Array.Copy(ces, 0, result, (seed * StepCount + step) * 10, 10)
        result)

    let inline private code (bytes: byte[]) i =
        int bytes[2*i] * StepCount + int bytes[2*i+1]

    let inline private offset bytes i = code bytes i * 10

    // The 190 distinct non-self CEs fit in three words. Omit the diagonal
    // of Ce.toIndex so the last possible pair (18,19) has index 189.
    let private pairMask (ces: ReadOnlySpan<ce>) =
        let mutable a, b, c = 0UL, 0UL, 0UL
        for i = 0 to ces.Length - 1 do
            let ce = ces[i]
            if ce.LowChannel <> ce.HighChannel then
                let index = Ce.toIndex ce - int ce.HighChannel
                let bit = 1UL <<< (index % 64)
                if index < 64 then a <- a ||| bit
                elif index < 128 then b <- b ||| bit
                else c <- c ||| bit
        struct (a, b, c)

    let private masks = lazy (
        let table = expansions.Value
        Array.init (SeedCount * StepCount) (fun i -> pairMask (ReadOnlySpan(table, i * 10, 10))))

    let inline private shared (struct (a, b, c)) (struct (x, y, z)) =
        BitOperations.PopCount(a &&& x : uint64) + BitOperations.PopCount(b &&& y : uint64)
        + BitOperations.PopCount(c &&& z : uint64)

    let pathActivators (bytes: byte[]) (prefix: stage option) (minimum: int<stagePathCount>) =
        let table = masks.Value
        let active = Array.zeroCreate<bool> (bytes.Length / 2)
        // A complete candidate doubles the 20 + 2m paths of a preceding
        // stage with m non-self CEs, except that each shared CE costs four
        // paths. An empty mask and a bound of 80 accept the first unprefixed stage.
        let mutable previous = struct (0UL, 0UL, 0UL)
        let mutable bound = 80
        match prefix with
        | Some last ->
            previous <- pairMask (ReadOnlySpan(last.Ces))
            bound <- 40 + 4 * shared previous previous
        | None -> ()
        for i = 0 to active.Length - 1 do
            let candidate = table[code bytes i]
            if bound - 4 * shared previous candidate >= int minimum then
                active[i] <- true
                previous <- candidate
                bound <- 80
        active

    let fill (bytes: byte[]) (suffix: ce[]) =
        if suffix.Length > 0 then
            let table = expansions.Value
            for start in 0 .. 10 .. suffix.Length - 1 do
                Array.Copy(table, offset bytes (start / 10), suffix, start, min 10 (suffix.Length - start))

    let copyStage bytes i (suffix: ce[]) start count =
        Array.Copy(expansions.Value, offset bytes i, suffix, start, count)

    let selectedStages (bytes: byte[]) keep =
        let table = expansions.Value
        [| for i = 0 to bytes.Length / 2 - 1 do
               if keep i then yield Array.sub table (offset bytes i) 10 |]

[<NoComparison>]
type private StageStorage =
    | Expanded of msufKStage[]
    | Packed of byte[]

[<NoComparison>]
type msuf_k =
    private
        { id: Guid<sorterModelId>
          channelCount: int<channelCount>
          prefix: ce array
          stages: StageStorage }

    static member create id channelCount prefix (stages: msufKStage array) =
        let prefix = ModelPrefix.snapshot channelCount prefix
        if isNull stages || stages.Length = 0 then invalidArg "stages" "Supply at least one MSUF_K stage."
        GenerationValidation.dimensions sorterEncoding.MsufK channelCount (UMX.tag stages.Length)
        let seedWidth = MsufK.seedWidth (int channelCount)
        if stages |> Array.exists (fun stage -> stage.Order <> int channelCount || int stage.Seed.Order <> seedWidth) then
            invalidArg "stages" "All MSUF_K stages must have matching seed and final widths."
        let storage = if int channelCount = 20 then Packed (Packed20.pack stages) else Expanded (Array.copy stages)
        { id = id; channelCount = channelCount; prefix = prefix; stages = storage }

    static member fromPacked20 id prefix bytes =
        { id = id; channelCount = 20<channelCount>; prefix = ModelPrefix.snapshot 20<channelCount> prefix
          stages = Packed (Packed20.validateCopy bytes) }

    static member internal Generate20 id prefix count nextIndex nextFloat seedRates stepRates =
        { id = id; channelCount = 20<channelCount>; prefix = ModelPrefix.snapshot 20<channelCount> prefix
          stages = Packed (Packed20.generate count nextIndex nextFloat seedRates stepRates) }

    member x.Id = x.id
    member x.ChannelCount = x.channelCount
    member x.K = match x.stages with Packed _ -> 5 | Expanded stages -> int stages[0].Seed.Order / 2
    member x.P = match x.stages with Packed _ -> 1 | Expanded stages -> stages[0].steps.Length
    member x.Prefix = Array.copy x.prefix
    member x.Stages =
        match x.stages with
        | Packed bytes -> Packed20.unpack bytes
        | Expanded stages -> Array.copy stages

    member x.TryGetPacked20() =
        match x.stages with
        | Packed bytes -> ValueSome (Array.copy bytes)
        | Expanded _ -> ValueNone

    member x.StageLength =
        match x.stages with
        | Packed bytes -> UMX.tag<stageLength> (bytes.Length / 2)
        | Expanded stages -> UMX.tag<stageLength> stages.Length
    member x.CeLength = UMX.tag<ceLength> (int x.StageLength * int x.channelCount / 2)

    member internal x.WithPrefix(id, prefix) =
        { x with id = id; prefix = ModelPrefix.snapshot x.channelCount prefix }

    member internal x.Mutate(id, nextIndex, nextFloat, actions: opsActionRates, levels: opsTransitionRates[]) =
        let stages =
            match x.stages with
            | Packed bytes -> Packed (Packed20.mutate bytes nextIndex nextFloat actions levels[0])
            | Expanded stages ->
                stages |> Array.map (fun stage ->
                    let mode = actions.PickMode nextFloat
                    let seed = PermRsOps.mutatePerm_Rs nextIndex mode stage.Seed
                    stage.Mutate(seed, fun i step ->
                        TwoOrbitTypeOps.mutateTwoOrbitUnfolderStep nextFloat levels[i] step))
                |> Expanded
        { x with id = id; stages = stages }

    member internal x.CopyStage(index, target: ce[], offset, count) =
        match x.stages with
        | Packed bytes -> Packed20.copyStage bytes index target offset count
        | Expanded stages -> Array.Copy(Ce.fromPermSi stages[index].MakePerm_Si, 0, target, offset, count)

    member internal x.SelectedStages keep =
        match x.stages with
        | Packed bytes -> Packed20.selectedStages bytes keep
        | Expanded stages ->
            [| for i = 0 to stages.Length - 1 do
                   if keep i then yield Ce.fromPermSi stages[i].MakePerm_Si |]

    member internal x.TryPathActivators(prefix, minimum) =
        match x.stages with
        | Packed bytes -> ValueSome (Packed20.pathActivators bytes prefix minimum)
        | Expanded _ -> ValueNone

    /// Size the result from the flags alone, then copy only the requested
    /// active CEs in expansion order, including a possible partial last stage.
    member internal x.SelectedSuffix(active: bool[], maxCeLength: int<ceLength> option) =
        let limit = int (defaultArg maxCeLength x.CeLength)
        if limit < 0 then invalidArg "maxCeLength" "Suffix CE limit must be nonnegative."
        let perStage = int x.channelCount / 2
        let mutable length = 0
        let mutable stop = 0
        while stop < active.Length && length < limit do
            if active[stop] then length <- length + perStage
            stop <- stop + 1
        let suffix = Array.zeroCreate<ce> (min length limit)
        let mutable start = 0
        for i = 0 to stop - 1 do
            if active[i] then
                let count = min perStage (suffix.Length - start)
                x.CopyStage(i, suffix, start, count)
                start <- start + count
        suffix

    member internal x.MakeSuffix (limit: int<ceLength> option) =
        let length = min (int x.CeLength) (int (defaultArg limit x.CeLength))
        if length < 0 then invalidArg "limit" "Suffix CE limit must be nonnegative."
        let suffix = Array.zeroCreate length
        match x.stages with
        | Packed bytes -> Packed20.fill bytes suffix
        | Expanded stages ->
            let perStage = int x.channelCount / 2
            for i in 0 .. (length + perStage - 1) / perStage - 1 do
                let ces = Ce.fromPermSi stages[i].MakePerm_Si
                Array.Copy(ces, 0, suffix, i * perStage, min perStage (length - i * perStage))
        suffix

    member x.MakeSorter (limit: int<ceLength> option) =
        ModelPrefix.materialize x.id x.channelCount x.prefix (x.MakeSuffix limit)
