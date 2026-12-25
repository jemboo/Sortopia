module Sortopia.Sorting.Tests.StagePacking

open Xunit
open Sortopia.Sorting
open Sortopia.Sorting.Networks

[<Fact>]
let consecutive_stages_close_on_overlap_without_backfilling () =
    let ces = [ce.create 0 1; ce.create 2 3; ce.create 1 4; ce.create 5 6; ce.create 0 6; ce.create 1 2]
    let stages = stageSequence.createFromCes ces 7<channelCount> |> Seq.toArray
    Assert.Equal(3, stages.Length)
    Assert.All(stages, fun s -> Assert.Equal(7<channelCount>, s.ChannelCount))
    Assert.True((stages.[0].Ces = [|ce.create 0 1; ce.create 2 3|]))
    Assert.True((stages.[1].Ces = [|ce.create 1 4; ce.create 5 6|]))
    Assert.True((stages.[2].Ces = [|ce.create 0 6; ce.create 1 2|]))

[<Fact>]
let consecutive_stages_keep_repeated_and_self_comparators_and_flush_the_last_stage () =
    let pair = ce.create 2 3
    let self = ce.create 2 2
    let stages = stageSequence.createFromCes [pair; pair; self; ce.create 0 1] 4<channelCount> |> Seq.toArray
    Assert.Equal(3, stages.Length)
    Assert.True((stages.[0].Ces = [|pair|]))
    Assert.True((stages.[1].Ces = [|pair|]))
    Assert.True((stages.[2].Ces = [|ce.create 0 1; self|]))
    Assert.Empty(stageSequence.createFromCes Seq.empty 4<channelCount>)

[<Fact>]
let consecutive_stages_stream_once_and_stop_at_the_first_conflict () =
    let mutable reads = 0
    let ces = Seq.initInfinite (fun _ -> reads <- reads + 1; ce.create 0 1)
    let stages = stageSequence.createFromCes ces 2<channelCount>
    Assert.Equal(0, reads)
    let first = Seq.head stages
    Assert.Equal(ce.create 0 1, Assert.Single first.Ces)
    Assert.Equal(2, reads)

[<Fact>]
let consecutive_stages_validate_the_width_and_endpoints () =
    Assert.Throws<System.ArgumentNullException>(fun () -> stageSequence.createFromCes null 4<channelCount> |> ignore) |> ignore
    Assert.Throws<System.ArgumentException>(fun () -> stageSequence.createFromCes Seq.empty 0<channelCount> |> ignore) |> ignore
    Assert.Throws<System.ArgumentException>(fun () ->
        stageSequence.createFromCes [ce.create 0 4] 4<channelCount> |> Seq.iter ignore) |> ignore

[<Fact>]
let independent_comparators_pack_into_one_stage () =
    let seq = StageBuilderSequence.toStageSequence 4<channelCount> [|ce.create 0 1; ce.create 2 3|]
    Assert.Equal(1, int seq.StageLength)
    Assert.Equal(2, seq.Stages.[0].Ces.Length)

[<Fact>]
let dependencies_keep_comparators_in_order () =
    let seq = StageBuilderSequence.toStageSequence 4<channelCount> [|ce.create 0 1; ce.create 0 2|]
    Assert.Equal(2, int seq.StageLength)
    Assert.Equal(ce.create 0 1, seq.Stages.[0].Ces.[0])
    Assert.Equal(ce.create 0 2, seq.Stages.[1].Ces.[0])

[<Fact>]
let empty_network_has_no_stages () =
    Assert.Equal(0, int (StageBuilderSequence.toStageSequence 4<channelCount> [||]).StageLength)

[<Fact>]
let later_independent_comparators_move_to_the_first_stage () =
    let seq, moves = StageBuilderSequence.toStageSequenceWithMoveInfo 6<channelCount> [|ce.create 0 1; ce.create 2 3; ce.create 0 2; ce.create 4 5|]
    Assert.Equal(2, int seq.StageLength)
    Assert.Equal(3, seq.Stages.[0].Ces.Length)
    Assert.Equal(1, moves.[0].[2])
