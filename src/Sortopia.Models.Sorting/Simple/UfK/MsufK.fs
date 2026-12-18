namespace Sortopia.Models.Sorting.Simple.UfK

open System
open FSharp.UMX
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple

module MsufK =
    /// Strip as many doublings as possible without going below the smallest MSRS stage.
    let seedWidth width =
        GenerationValidation.width simpleSorterModelType.MsufK width
        let mutable seed = width
        while seed >= 8 && seed % 4 = 0 do seed <- seed / 2
        seed

    let unfoldingWidths width =
        GenerationValidation.unfoldingWidths simpleSorterModelType.MsufK (seedWidth width) width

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

[<NoComparison>]
type msuf_k =
    private
        { id: Guid<sorterModelId>
          channelCount: int<channelCount>
          prefix: ce array
          stages: msufKStage array }
    static member create id channelCount prefix (stages: msufKStage array) =
        let prefix = ModelPrefix.snapshot channelCount prefix
        if isNull stages || stages.Length = 0 then invalidArg "stages" "Supply at least one MSUF_K stage."
        GenerationValidation.dimensions simpleSorterModelType.MsufK channelCount (UMX.tag stages.Length)
        let seedWidth = MsufK.seedWidth (int channelCount)
        if stages |> Array.exists (fun stage -> stage.Order <> int channelCount || int stage.Seed.Order <> seedWidth) then
            invalidArg "stages" "All MSUF_K stages must have matching seed and final widths."
        { id = id; channelCount = channelCount; prefix = prefix; stages = Array.copy stages }

    member x.Id = x.id
    member x.ChannelCount = x.channelCount
    member x.K = int x.stages[0].Seed.Order / 2
    member x.P = x.stages[0].steps.Length
    member x.Prefix = Array.copy x.prefix
    member x.Stages = Array.copy x.stages
    member x.StageLength = UMX.tag<stageLength> x.stages.Length
    member x.CeLength = UMX.tag<ceLength> (x.stages.Length * int x.channelCount / 2)
    member internal x.MapStages(id, mapping) = { x with id = id; stages = Array.map mapping x.stages }
    member x.MakeSorter (limit: int<ceLength> option) =
        let length = min (int x.CeLength) (int (defaultArg limit x.CeLength))
        if length < 0 then invalidArg "limit" "Suffix CE limit must be nonnegative."
        let suffix = Array.zeroCreate length
        let perStage = int x.channelCount / 2
        for i in 0 .. (length + perStage - 1) / perStage - 1 do
            let ces = Ce.fromPermSi x.stages[i].MakePerm_Si
            Array.Copy(ces, 0, suffix, i * perStage, min perStage (length - i * perStage))
        ModelPrefix.materialize x.id x.channelCount x.prefix suffix
