module Sortopia.Sorting.Tests.StagePacking

open Xunit
open Sortopia.Sorting
open Sortopia.Sorting.Networks

[<Fact>]
let path_count_includes_indirect_paths_and_counts_each_destination_once_per_input () =
    let make ces = stage.create ces 3<channelCount>
    let empty = make [||]
    let first = make [|ce.create 0 1|]
    let second = make [|ce.create 0 2|]
    Assert.Equal(3<stagePathCount>, Stage.getPathCount empty empty)
    Assert.Equal(5<stagePathCount>, Stage.getPathCount first empty)
    Assert.Equal(5<stagePathCount>, Stage.getPathCount empty first)
    Assert.Equal(5<stagePathCount>, Stage.getPathCount first first)
    // 1 -> 0 -> 2 is reachable. Only 2 -> 1 is missing.
    Assert.Equal(8<stagePathCount>, Stage.getPathCount first second)

[<Fact>]
let path_count_combines_fully_connected_channels_with_a_repeated_pair () =
    let pfx = stage.create [|ce.create 0 1; ce.create 2 3; ce.create 4 5|] 6<channelCount>
    let sfx = stage.create [|ce.create 0 2; ce.create 1 3; ce.create 4 5|] 6<channelCount>
    Assert.Equal(20<stagePathCount>, Stage.getPathCount pfx sfx)

[<Fact>]
let path_count_ignores_self_comparators_and_requires_matching_widths () =
    let self = stage.create [|ce.create 1 1|] 2<channelCount>
    let pair = stage.create [|ce.create 0 1|] 2<channelCount>
    Assert.Equal(2<stagePathCount>, Stage.getPathCount self self)
    Assert.Equal(4<stagePathCount>, Stage.getPathCount self pair)
    Assert.Equal(4<stagePathCount>, Stage.getPathCount pair self)
    Assert.Throws<System.ArgumentException>(fun () ->
        Stage.getPathCount pair (stage.create [||] 3<channelCount>) |> ignore) |> ignore

let private allStages width =
    let rec matchings = function
        | [] -> [[]]
        | x :: rest ->
            [ yield! matchings rest
              for y in rest do
                  for other in matchings (List.except [y] rest) do
                      yield ce.create x y :: other ]
    matchings [0 .. width - 1] |> List.map (fun ces -> stage.create (List.toArray ces) (width * 1<channelCount>))

let private explicitCount width (stages: stage list) =
    let reach (ces: ce[]) ch =
        [ yield ch
          for c in ces do
              if int c.LowChannel = ch then yield int c.HighChannel
              if int c.HighChannel = ch then yield int c.LowChannel ]
    let steps = stages |> List.map (fun stg -> reach stg.Ces)
    let count input =
        ([input], steps)
        ||> List.fold (fun positions step -> positions |> List.collect step |> List.distinct)
        |> List.length
    List.sumBy count [0 .. width - 1]

[<Fact>]
let path_count_matches_explicit_reachability_for_all_stage_pairs_up_to_six_channels () =
    for width in 1 .. 6 do
        let stages = allStages width
        let mutable maximum = 0
        for pfx in stages do
            for sfx in stages do
                let reachable = explicitCount width [pfx; sfx]
                Assert.Equal(reachable, int (Stage.getPathCount pfx sfx))
                maximum <- max maximum reachable
        Assert.Equal(maximum, int (Stage.getMaxPairPathCount (width * 1<channelCount>)))

[<Fact>]
let maximum_pair_path_count_handles_even_and_odd_widths () =
    Assert.Equal(80<stagePathCount>, Stage.getMaxPairPathCount 20<channelCount>)
    Assert.Equal(81<stagePathCount>, Stage.getMaxPairPathCount 21<channelCount>)

[<Fact>]
let maximum_pair_path_count_rejects_nonpositive_widths_and_checks_overflow () =
    for width in [0; -1] do
        Assert.Throws<System.ArgumentException>(fun () ->
            Stage.getMaxPairPathCount (width * 1<channelCount>) |> ignore) |> ignore
    Assert.Throws<System.OverflowException>(fun () ->
        Stage.getMaxPairPathCount (System.Int32.MaxValue * 1<channelCount>) |> ignore) |> ignore

[<Fact>]
let sequence_paths_match_explicit_reachability_for_all_stage_triples_up_to_five_channels () =
    for width in 1 .. 5 do
        let stages = allStages width
        for a in stages do
            for b in stages do
                for c in stages do
                    let sequence = stageSequence.createFromStages [|a; b; c|] (width * 1<channelCount>)
                    Assert.Equal(explicitCount width [a; b; c], int (StageSequence.getPathCount sequence))

[<Fact>]
let sequence_paths_include_identity_and_count_converging_routes_once () =
    let width = 3<channelCount>
    let a = stage.create [|ce.create 0 1|] width
    let b = stage.create [|ce.create 0 2|] width
    let empty = stage.create [||] width
    let self = stage.create [|ce.create 1 1|] width
    let count stages = (stageSequence.createFromStages stages width).GetPathCount()
    Assert.Equal(3<stagePathCount>, count [||])
    Assert.Equal(5<stagePathCount>, count [|a|])
    Assert.Equal(8<stagePathCount>, count [|a; b|])
    Assert.Equal(8<stagePathCount>, count [|a; empty; self; b; b|])
    Assert.Equal(9<stagePathCount>, count [|a; b; a; b|])

[<Fact>]
let sequence_paths_follow_execution_order () =
    let width = 4<channelCount>
    let count ces = Stage.getPathCountForSequence (stageSequence.createFromCes ces width) width
    let a, b, c = ce.create 0 1, ce.create 1 2, ce.create 2 3
    Assert.Equal(13<stagePathCount>, count [a; b; c])
    Assert.Equal(12<stagePathCount>, count [a; c; b])

[<Fact>]
let sequence_paths_cross_multiple_64_channel_blocks_and_enumerate_the_source_once () =
    let width = 129<channelCount>
    let mutable reads = 0
    let stages = seq {
        reads <- reads + 1
        for c in [ce.create 0 64; ce.create 64 128; ce.create 128 1] do
            yield stage.create [|c|] width
    }
    // Four connected channels give 13 pairs, and 125 channels are untouched.
    Assert.Equal(138<stagePathCount>, Stage.getPathCountForSequence stages width)
    Assert.Equal(1, reads)

[<Fact>]
let sequence_paths_can_connect_every_input_to_every_output_across_64_channel_blocks () =
    let width = 128<channelCount>
    let stages =
        [| for distance in [1; 2; 4; 8; 16; 32; 64] do
               let ces = [| for ch in 0 .. 127 do
                                if ch &&& distance = 0 then yield ce.create ch (ch + distance) |]
               yield stage.create ces width |]
    let sequence = stageSequence.createFromStages stages width
    Assert.Equal(16384<stagePathCount>, StageSequence.getPathCount sequence)

[<Fact>]
let sequence_paths_reject_invalid_widths () =
    Assert.Throws<System.ArgumentException>(fun () ->
        Stage.getPathCountForSequence Seq.empty 0<channelCount> |> ignore) |> ignore
    Assert.Throws<System.ArgumentException>(fun () ->
        Stage.getPathCountForSequence [stage.create [||] 3<channelCount>] 4<channelCount> |> ignore) |> ignore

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
