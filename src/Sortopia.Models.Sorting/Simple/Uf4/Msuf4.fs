namespace Sortopia.Models.Sorting.Simple.Uf4

open System
open System.Threading
open FSharp.UMX
open Sortopia.Core
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple

/// Bounded by stage values, never by model count or mutation history. Cached
/// arrays stay private; materialization copies their CEs into an owned suffix.
module private Stages16 =
    type Entry = { Stage: twoOrbitUf4; Ces: Lazy<ce array> }
    let private entries = Array.zeroCreate<Entry> 2187
    let private expandUncached (stage: twoOrbitUf4) = stage.MakePerm_Si |> PermSi.getTwoOrbits |> Array.map Ce.fromTwoOrbit

    let private entry index stage =
        let existing = Volatile.Read(&entries[index])
        if not (obj.ReferenceEquals(existing, null)) then existing
        else
            let candidate = { Stage = stage; Ces = lazy (expandUncached stage) }
            let previous = Interlocked.CompareExchange(&entries[index], candidate, Unchecked.defaultof<Entry>)
            if obj.ReferenceEquals(previous, null) then candidate else previous

    let share stage =
        match TwoOrbitUnfolder4.tryGet16ChannelIndex stage with
        | ValueSome index -> (entry index stage).Stage
        | ValueNone -> stage

    let expand stage =
        match TwoOrbitUnfolder4.tryGet16ChannelIndex stage with
        | ValueSome index -> (entry index stage).Ces.Value
        | ValueNone -> expandUncached stage

[<NoEquality; NoComparison>]
type private StageStorage =
    | Unfolders of twoOrbitUf4[]
    | Packed32 of byte[]

/// Represents a collection of TwoOrbitUnfolder4 instances with a consistent channel count.
[<Struct; CustomEquality; NoComparison>]
type msuf4 =
    private
        { id: Guid<sorterModelId>
          channelCount: int<channelCount>
          prefix: ce array
          stages: StageStorage }
    with
    /// Creates an Msuf4 instance with the specified ID, channel count, and array of TwoOrbitUnfolder4 instances.
    /// Throws an exception if the array is empty, width is less than 1, or any TwoOrbitUnfolder4 has a mismatched order.
    static member create
            (id: Guid<sorterModelId>)
            (channelCount: int<channelCount>)
            (prefix: ce array)
            (twoOrbitUf4s: twoOrbitUf4 array) : msuf4 =
        let prefix = ModelPrefix.snapshot channelCount prefix
        if isNull twoOrbitUf4s then nullArg "twoOrbitUf4s"
        if twoOrbitUf4s.Length < 1 then
            failwith $"Must have at least 1 TwoOrbitUnfolder4, got %d{twoOrbitUf4s.Length}"
        else if %channelCount < 1 then
            failwith $"ChannelCount must be at least 1, got {%channelCount}"
        else if twoOrbitUf4s |> Array.exists (fun tou -> tou.Order <> %channelCount) then
            failwith $"All TwoOrbitUnfolder4 must have order {%channelCount}"
        else
            let stages =
                match int channelCount with
                | 16 -> Unfolders (Array.map Stages16.share twoOrbitUf4s)
                | 32 ->
                    match PackedStages32.tryPack twoOrbitUf4s with
                    | ValueSome bytes -> Packed32 bytes
                    | ValueNone -> Unfolders (Array.copy twoOrbitUf4s)
                | _ -> Unfolders (Array.copy twoOrbitUf4s)
            { id = id; channelCount = channelCount; prefix = prefix; stages = stages }

    /// Import a saved genotype without constructing expanded stages.
    static member fromPacked32 id prefix bytes =
        { id = id; channelCount = 32<channelCount>; prefix = ModelPrefix.snapshot 32<channelCount> prefix
          stages = Packed32 (PackedStages32.validateCopy bytes) }

    static member internal Generate32 id prefix count next rates =
        { id = id; channelCount = 32<channelCount>; prefix = ModelPrefix.snapshot 32<channelCount> prefix
          stages = Packed32 (PackedStages32.generate count next rates) }

    member this.TryGetPacked32() =
        match this.stages with
        | Packed32 bytes -> ValueSome (Array.copy bytes)
        | Unfolders _ -> ValueNone

    member this.Prefix = Array.copy this.prefix

    member internal this.WithPrefix(id, prefix) =
        { id = id; channelCount = this.channelCount; prefix = ModelPrefix.snapshot this.channelCount prefix; stages = this.stages }

    member internal this.Mutate(id, next, rates) =
        let width = int this.channelCount
        let stages =
            match this.stages with
            | Packed32 bytes -> Packed32 (PackedStages32.mutate bytes next rates)
            | Unfolders originals ->
                let mapping = RandomUnfolderOps4.mutateTwoOrbitUf4 next rates
                originals |> Array.map (fun stage ->
                    let mapped = mapping stage
                    if mapped.Order <> width then invalidArg "rates" $"All TwoOrbitUnfolder4 must have order {width}"
                    if width = 16 && not (obj.ReferenceEquals(stage, mapped)) then Stages16.share mapped else mapped)
                |> Unfolders
        { id = id; channelCount = this.channelCount; prefix = this.prefix; stages = stages }

    member this.Id with get () = this.id
    /// Suffix size only; full-sorter properties come from MakeSorter.
    member this.CeLength = int this.StageLength * (int this.ChannelCount / 2) |> UMX.tag<ceLength>
    member this.ChannelCount with get () = this.channelCount
    member this.TwoOrbitUnfolder4s =
        match this.stages with
        | Unfolders values -> Array.copy values
        | Packed32 bytes -> PackedStages32.unpack bytes
    member this.StageLength : int<stageLength> =
        match this.stages with
        | Unfolders values -> values.Length * 1<stageLength>
        | Packed32 bytes -> (bytes.Length / 3) * 1<stageLength>
    member this.toString() =
        sprintf "msuf4(Id=%A, ChannelCount=%d, TwoOrbitUnfolder4Count=%d)"
                (%this.Id)
                (%this.ChannelCount)
                (int this.StageLength)

    override this.Equals(obj) =
        match obj with
        | :? msuf4 as other ->
            this.prefix = other.prefix &&
            this.id = other.id
        | _ -> false

    override this.GetHashCode() =
        hash (this.GetType(), this.prefix, this.id)

    interface IEquatable<msuf4> with
        member this.Equals(other) =
            this.prefix = other.prefix &&
            this.id = other.id

    member internal this.CopyStage(index, target: ce[], offset, count) =
        let ces =
            match this.stages with
            | Packed32 bytes -> PackedStages32.stageAt bytes index
            | Unfolders stages -> Stages16.expand stages[index]
        Array.Copy(ces, 0, target, offset, count)

    /// Preserve stage boundaries for activator models and network displays.
    member internal this.SelectedStages keep =
        match this.stages with
        | Packed32 bytes -> PackedStages32.selectedStages bytes keep
        | Unfolders stages ->
            [| for i = 0 to stages.Length - 1 do
                   if keep i then yield Ce.fromPermSi stages[i].MakePerm_Si |]

    member internal this.MakeSuffix (maxCeLength: int<ceLength> option) =
        match this.stages, maxCeLength with
        | _, Some length when int length < 0 -> invalidArg "maxCeLength" "Suffix CE limit must be nonnegative."
        | Packed32 bytes, limit ->
            let full = bytes.Length / 3 * 16
            PackedStages32.suffix bytes (min full (limit |> Option.map int |> Option.defaultValue full))
        | Unfolders stages, None -> stages |> Array.collect Stages16.expand
        | Unfolders stages, Some length ->
            // SGD cutoffs become much shorter than the stored model. Unfold only
            // the stages needed for this evaluation, retaining exact CE order.
            seq { for stage in stages do yield! Stages16.expand stage }
            |> Seq.truncate (int length)
            |> Seq.toArray

    /// Prepend the fixed prefix after limiting the suffix. The prefix is never truncated.
    member this.MakeSorter (maxCeLength: int<ceLength> option) =
        let suffix = this.MakeSuffix maxCeLength
        ModelPrefix.materialize this.Id this.ChannelCount this.prefix suffix


module Msuf4 =

    /// Returns a string representation of the Msuf4 instance.
    let toString (msuf4: msuf4) : string =
        sprintf "Msuf4(Id=%A, ChannelCount=%d, TwoOrbitUnfolder4Count=%d)"
                (%msuf4.Id)
                (%msuf4.ChannelCount)
                msuf4.StageLength
