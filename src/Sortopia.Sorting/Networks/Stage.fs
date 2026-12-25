namespace Sortopia.Sorting.Networks

open FSharp.UMX
open Sortopia.Sorting

/// A disjoint comparator stage. Comparator order is canonical; width participates in equality.
[<StructuralEquality; NoComparison>]
type stage =
    private { ces: ce[]; channelCount: int<channelCount> }

    static member create (ces: ce[]) (channelCount: int<channelCount>) =
        if isNull ces then nullArg "ces"
        if int channelCount < 1 then invalidArg "channelCount" "Channel count must be positive."
        let occupied = Array.zeroCreate<bool> (int channelCount)
        for c in ces do
            let lo, hi = int c.LowChannel, int c.HighChannel
            if hi >= occupied.Length then invalidArg "ces" "Comparator endpoints must be within the stage width."
            if occupied.[lo] || occupied.[hi] then invalidArg "ces" "Stage comparators must use disjoint channels."
            occupied.[lo] <- true
            occupied.[hi] <- true
        { ces = Array.sort ces; channelCount = channelCount }

    member this.Ces = Array.copy this.ces
    member this.CeLength = this.ces.Length |> UMX.tag<ceLength>
    member this.ChannelCount = this.channelCount
    member this.AverageCeLength =
        if this.ces.Length = 0 then 0.0
        else this.ces |> Array.averageBy (fun c -> float c.ChannelSpan)
    member this.GetReflectiveCount() = Ce.countReflectiveOrReflected this.channelCount this.ces

module Stage =
    let reflect (stg: stage) = stage.create (stg.Ces |> Array.map (Ce.reflect stg.ChannelCount)) stg.ChannelCount
    let isReflectionSymmetric (stg: stage) = stg = reflect stg

    /// Maximum number of distinct input-output pairs reachable through two stages.
    /// For even n >= 4, two complete stages with no common CE reach 4n pairs.
    /// For odd n >= 5, leaving the same channel idle in both gives 4(n - 1) + 1.
    let getMaxPairPathCount (channels: int<channelCount>) : int<stagePathCount> =
        if channels < 1<channelCount> then invalidArg (nameof channels) "Channel count must be positive."
        let maximum =
            match int64 channels with
            | 1L -> 1L
            | 2L -> 4L
            | 3L -> 8L
            | n when n % 2L = 0L -> 4L * n
            | n -> 4L * n - 3L
        Checked.int maximum |> UMX.tag

    /// Count distinct input-output channel pairs reachable through pfx followed by sfx.
    /// At each stage a path may stay on its channel or cross its comparator.
    let getPathCount (pfx: stage) (sfx: stage) : int<stagePathCount> =
        if pfx.ChannelCount <> sfx.ChannelCount then
            invalidArg (nameof sfx) "Both stages must have the same channel count."

        let width = int pfx.ChannelCount
        let partner = Array.init width id
        let mutable paths = int64 width
        for c in pfx.ces do
            let lo, hi = int c.LowChannel, int c.HighChannel
            if lo <> hi then
                partner.[lo] <- hi
                partner.[hi] <- lo
                paths <- paths + 2L

        // The two incoming source sets are identical for a repeated CE and disjoint
        // otherwise. In the latter case each output gains all sources of the other.
        let sourceCount ch = if partner.[ch] = ch then 1L else 2L
        for c in sfx.ces do
            let lo, hi = int c.LowChannel, int c.HighChannel
            if lo <> hi && partner.[lo] <> hi then
                paths <- paths + sourceCount lo + sourceCount hi
        Checked.int paths |> UMX.tag

    /// Count reachable input-output pairs after all stages, in execution order.
    /// An empty sequence connects each input to its corresponding output.
    let getPathCountForSequence (stages: stage seq) (channelCount: int<channelCount>) : int<stagePathCount> =
        if isNull stages then nullArg (nameof stages)
        let width = int channelCount
        if width < 1 then invalidArg (nameof channelCount) "Channel count must be positive."
        let ordered =
            match stages with
            | :? (stage[]) as items -> items
            | _ -> Seq.toArray stages
        if ordered |> Array.exists (fun s -> s.ChannelCount <> channelCount) then
            invalidArg (nameof stages) "All stages must have the sequence channel count."
        match ordered.Length with
        | 0 -> UMX.tag width
        | 2 -> getPathCount ordered.[0] ordered.[1]
        | _ ->
            // Track 64 inputs at a time so even wide networks need only one mask per channel.
            let sources = Array.zeroCreate<uint64> width
            let mutable paths = 0L
            for first in 0 .. 64 .. width - 1 do
                if first > 0 then System.Array.Clear sources
                for offset in 0 .. min 64 (width - first) - 1 do
                    sources.[first + offset] <- 1UL <<< offset
                for stg in ordered do
                    for c in stg.ces do
                        let lo, hi = int c.LowChannel, int c.HighChannel
                        let reachable = sources.[lo] ||| sources.[hi]
                        sources.[lo] <- reachable
                        sources.[hi] <- reachable
                for mask in sources do
                    paths <- paths + int64 (System.Numerics.BitOperations.PopCount mask)
            Checked.int paths |> UMX.tag

/// An ordered, immutable sequence of stages of one width.
[<StructuralEquality; NoComparison>]
type stageSequence =
    private { channelCount: int<channelCount>; stages: stage[] }

    static member createFromStages (stages: stage[]) (channelCount: int<channelCount>) =
        if isNull stages then nullArg "stages"
        if int channelCount < 1 then invalidArg "channelCount" "Channel count must be positive."
        if stages |> Array.exists (fun s -> s.ChannelCount <> channelCount) then
            invalidArg "stages" "All stages must have the sequence channel count."
        { channelCount = channelCount; stages = Array.copy stages }

    static member create (stages: stage[]) (channelCount: int<channelCount>) =
        stageSequence.createFromStages stages channelCount

    /// Group consecutive comparators until either endpoint is already in use.
    /// The conflicting comparator starts the next stage. Each stage keeps its canonical CE order.
    static member createFromCes (ces: ce seq) (channelCount: int<channelCount>) : stage seq =
        if isNull ces then nullArg "ces"
        if int channelCount < 1 then invalidArg "channelCount" "Channel count must be positive."
        seq {
            let occupied = Array.zeroCreate<bool> (int channelCount)
            let current = ResizeArray<ce>()
            for c in ces do
                let lo, hi = int c.LowChannel, int c.HighChannel
                if hi >= occupied.Length then invalidArg "ces" "Comparator endpoints must be within the stage width."
                if occupied.[lo] || occupied.[hi] then
                    yield stage.create (current.ToArray()) channelCount
                    current.Clear()
                    System.Array.Clear occupied
                current.Add c
                occupied.[lo] <- true
                occupied.[hi] <- true
            if current.Count > 0 then
                yield stage.create (current.ToArray()) channelCount
        }

    member this.ChannelCount = this.channelCount
    member this.Stages = Array.copy this.stages
    member this.StageLength = this.stages.Length |> UMX.tag<stageLength>
    member this.GetReflectiveCount() : int<reflectiveCount> = this.stages |> Array.sumBy (fun s -> s.GetReflectiveCount())
    member this.GetPathCount() = Stage.getPathCountForSequence this.stages this.channelCount

module StageSequence =
    let getPathCount (sequence: stageSequence) = sequence.GetPathCount()
