namespace Sortopia.Evaluation.Tests

open System
open System.IO
open System.Text.Json.Nodes
open System.Threading
open FSharp.UMX
open MessagePack
open Xunit
open Sortopia.Core
open Sortopia.Core.Serialization
open Sortopia.Sorting
open Sortopia.Sorting.Inputs
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Models.Sorting.Simple.Ce
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd
open Sortopia.Evaluation.Serialization
open Sortopia.Permutations
open Sortopia.Reporting

module EvolutionReportsTests =
    let private evaluation (unsorted: int) (ces: int) (stages: int) =
        sorterEvalV1.create (UMX.tag (Guid.NewGuid())) (UMX.tag "all") 4<channelCount>
            (UMX.tag unsorted) 0<sequenceHash> (UMX.tag (ces - 1)) (UMX.tag stages) (UMX.tag ces)
            (UMX.tag true) 0<stageCrossings> 0<reflectiveCount> |> sorterEval.V1

    let private snapshot groups : sorterPoolSet =
        { Generation = 0<generation>; TestsId = UMX.tag (Guid.NewGuid()); Lattice = None
          Pools = groups |> Array.map (fun evaluations ->
              { Id = UMX.tag (Guid.NewGuid()); RawCeLength = 100<ceIndex>; Genealogy = None
                Members = evaluations |> Array.map (fun evaluation ->
                    { Id = UMX.tag (Guid.NewGuid()); MutationIndex = 0<mutationIndex>; MutationMod = 0<mutationMod>; Birthday = 0<generation>; Lifespan = 0<generation>; ParentId = None; History = SorterPoolHistory.empty
                      Model = msce.create (UMX.tag (Guid.NewGuid())) 4<channelCount> [||] [|Ce.toIndex (ce.create 0 1)|]
                              |> sorterEncodingModel.Msce |> sorterModel.allActive
                      Evaluation = evaluation }) }) }

    let private summarize groups =
        let pools = snapshot groups
        { TestsId = pools.TestsId; Rows = EvolutionReports.summarize SorterEvalMeasure.stageBiasedFilterUnsorted pools; Lattice = pools.Lattice }

    let private bin ces stages count : sorterLengthHistogramBin = { CeLength = ces; StageLength = stages; Count = count }
    let private coordinates (bins: sorterLengthHistogramBin array option) = bins |> Option.get |> Array.map (fun b -> int b.CeLength, int b.StageLength, int b.Count)

    [<Fact>]
    let ``histograms count exact length pairs by success separately for each pool and every member`` () =
        let repeated = evaluation 0 8 3
        let summary = summarize [|
            [|evaluation 1 8 3; repeated; evaluation 0 4 2; evaluation 0 8 4; repeated; evaluation 2 8 3; evaluation 1 4 3|]
            [|evaluation 3 5 2|] |] |> SorterPoolSummarySet.validate
        let first, second = summary.Rows[0], summary.Rows[1]
        Assert.Equal<(int * int * int)>([|4, 2, 1; 8, 3, 2; 8, 4, 1|], coordinates first.SuccessfulLengthHistogram)
        Assert.Equal<(int * int * int)>([|4, 3, 1; 8, 3, 2|], coordinates first.UnsuccessfulLengthHistogram)
        Assert.Equal(7<sorterCount>, first.MemberCount)
        Assert.Equal(4<sorterCount>, first.SuccessfulCount)
        Assert.Empty(second.SuccessfulLengthHistogram.Value)
        Assert.Equal<(int * int * int)>([|5, 2, 1|], coordinates second.UnsuccessfulLengthHistogram)

    [<Theory>]
    [<InlineData(0)>]
    [<InlineData(7)>]
    let ``empty groups are recorded and wide coordinates do not allocate empty bins`` unsorted =
        let summary = summarize [|[|evaluation unsorted 1000000 100000; evaluation unsorted 0 0|]|]
                      |> SorterPoolSummarySet.validate
        let row = summary.Rows[0]
        let occupied, empty =
            if unsorted = 0 then row.SuccessfulLengthHistogram, row.UnsuccessfulLengthHistogram
            else row.UnsuccessfulLengthHistogram, row.SuccessfulLengthHistogram
        Assert.Equal<(int * int * int)>([|0, 0, 1; 1000000, 100000, 1|], coordinates occupied)
        Assert.Empty(empty.Value)
        let csvRow = EvolutionReports.row row
        let emptyName = if unsorted = 0 then "UnsuccessfulLengthHistogram" else "SuccessfulLengthHistogram"
        Assert.Equal(reportValue.Text "[]", csvRow[emptyName])

    [<Fact>]
    let ``all evaluation variants use evaluated lengths including fixed prefix CEs`` () =
        let usage = [|ceUse.create 0<ceIndex> -1 (ce.create 0 1)
                      ceUse.create 2<ceIndex> 1 (ce.create 1 2)
                      ceUse.create 8<ceIndex> 1 (ce.create 2 3)|]
        let v2 = sorterEvalV2.create (UMX.tag (Guid.NewGuid())) (UMX.tag "all") 4<channelCount> 0<sortableCount>
                     0<sequenceHash> 2<stageLength> usage (UMX.tag true) 0<stageCrossings> 0<reflectiveCount>
        let tests = sortableBinaryTests.create (UMX.tag (Guid.NewGuid())) 4<channelCount>
                        [|sortableBoolArray.create([|false; false; false; false|], 4<channelCount>)|] |> sortableTests.Bools
        let v3 = sorterEvalV3.create v2.SorterId v2.SortableTestsSubsetId v2.ChannelCount v2.UnsortedCount
                     v2.SequenceHash v2.StageLength usage tests v2.IsReflectionSymmetric v2.StageCrossingsCount v2.ReflectiveCount
        let summary = summarize [|[|sorterEval.V1 (v2.ToV1()); sorterEval.V2 v2; sorterEval.V3 v3|]|]
        Assert.Equal<(int * int * int)>([|3, 2, 3|], coordinates summary.Rows[0].SuccessfulLengthHistogram)

    [<Fact>]
    let ``summary validation rejects malformed histogram bins and inconsistent totals`` () =
        let valid = summarize [|[|evaluation 0 8 3; evaluation 0 8 3; evaluation 1 4 2|]|]
        let invalidBins = [|
            [|bin -1<ceLength> 3<stageLength> 2<sorterCount>|]; [|bin 8<ceLength> -1<stageLength> 2<sorterCount>|]; [|bin 8<ceLength> 3<stageLength> 0<sorterCount>|]; [|bin 8<ceLength> 3<stageLength> -2<sorterCount>|]
            [|bin 8<ceLength> 3<stageLength> 1<sorterCount>; bin 8<ceLength> 3<stageLength> 1<sorterCount>|]; [|bin 8<ceLength> 4<stageLength> 1<sorterCount>; bin 8<ceLength> 3<stageLength> 1<sorterCount>|]
            [|bin 8<ceLength> 3<stageLength> 1<sorterCount>|]; [||]; [|Unchecked.defaultof<sorterLengthHistogramBin>|]; null
            [|bin 8<ceLength> 3<stageLength> (UMX.tag Int32.MaxValue); bin 9<ceLength> 3<stageLength> (UMX.tag Int32.MaxValue)|] |]
        for bins in invalidBins do
            let row = { valid.Rows[0] with SuccessfulLengthHistogram = Some bins }
            Assert.Throws<ArgumentException>(fun () -> SorterPoolSummarySet.validate { valid with Rows = [|row|] } |> ignore) |> ignore
        let missing = { valid.Rows[0] with UnsuccessfulLengthHistogram = None }
        Assert.Throws<ArgumentException>(fun () -> SorterPoolSummarySet.validate { valid with Rows = [|missing|] } |> ignore) |> ignore
        let wrongFailures = { valid.Rows[0] with UnsuccessfulLengthHistogram = Some [||] }
        Assert.Throws<ArgumentException>(fun () -> SorterPoolSummarySet.validate { valid with Rows = [|wrongFailures|] } |> ignore) |> ignore

    [<Fact>]
    let ``mixed pools retain successful scores separately from whole pool scores`` () =
        let mixed = [|evaluation 1 1 1; evaluation 0 8 3; evaluation 0 4 2; evaluation 0 8 3|]
        let summary = summarize [|mixed; mixed[1..]; mixed[..0]; [||]|]
        let restored = summary |> SorterPoolSummarySetCodec.encode |> SorterPoolSummarySetCodec.decode
        let row, successes = restored.Rows[0], restored.Rows[1]
        Assert.Equal(successes.MinimumScore, row.SuccessfulScores.Value.Minimum)
        Assert.Equal(successes.MeanScore, row.SuccessfulScores.Value.Mean)
        Assert.True(row.MinimumScore < successes.MinimumScore && row.MeanScore < successes.MeanScore)
        for homogeneous in restored.Rows[1..] do Assert.True(homogeneous.SuccessfulScores.IsNone)
        let invalid = { row with SuccessfulScores = Some { row.SuccessfulScores.Value with Mean = UMX.tag Double.NaN } }
        Assert.Throws<ArgumentException>(fun () -> SorterPoolSummarySet.validate { summary with Rows = [|invalid|] } |> ignore) |> ignore

    [<Fact>]
    let ``histograms use numeric MessagePack triples and preserve missing histograms`` () =
        let summary = summarize [|[|evaluation 0 8 3; evaluation 1 4 2|]|]
        let bytes = SorterPoolSummarySetCodec.encode summary
        let restored = SorterPoolSummarySetCodec.decode bytes
        Assert.Equal(summary, restored)
        let json = JsonNode.Parse(MessagePackSerializer.ConvertToJson(bytes, MessagePackSetup.options))
        Assert.Equal("[[8,3,1]]", json.["Rows"].[0].["SuccessfulLengthHistogram"].ToJsonString())
        Assert.Equal("[[4,2,1]]", json.["Rows"].[0].["UnsuccessfulLengthHistogram"].ToJsonString())
        for row in json["Rows"].AsArray() do
            Assert.True(row.AsObject().Remove("SuccessfulScores"))
            Assert.True(row.AsObject().Remove("SuccessfulLengthHistogram"))
            Assert.True(row.AsObject().Remove("UnsuccessfulLengthHistogram"))
        let legacy = MessagePackSerializer.ConvertFromJson(json.ToJsonString(), MessagePackSetup.options)
                     |> SorterPoolSummarySetCodec.decode
        Assert.Equal(summary.Rows[0].MeanCeLength, legacy.Rows[0].MeanCeLength)
        Assert.True(legacy.Rows[0].SuccessfulScores.IsNone)
        Assert.True(legacy.Rows[0].SuccessfulLengthHistogram.IsNone)
        Assert.True(legacy.Rows[0].UnsuccessfulLengthHistogram.IsNone)
        let oldReport = EvolutionReports.row legacy.Rows[0]
        Assert.Equal(reportValue.Missing, oldReport["SuccessfulLengthHistogram"])
        Assert.Equal(reportValue.Missing, oldReport["UnsuccessfulLengthHistogram"])

    [<Fact>]
    let ``summary layouts round trip and legacy summaries need no layout`` () =
        let summary = summarize [|[|evaluation 0 8 3|]; [|evaluation 0 9 4|]|]
        let lattice = SorterPoolLattice.create [|4<latticeDistance>; 2<latticeDistance>|] (summary.Rows |> Array.mapi (fun i row -> row.PoolId, latticePoint.create [|UMX.tag (i * 3); 1<latticeDistance>|]) |> Map.ofArray)
        let mapped = { summary with Lattice = Some lattice }
        let bytes = SorterPoolSummarySetCodec.encode mapped
        Assert.Equal(mapped, SorterPoolSummarySetCodec.decode bytes)
        let json = JsonNode.Parse(MessagePackSerializer.ConvertToJson(bytes, MessagePackSetup.options))
        Assert.True(json.AsObject().Remove("Lattice"))
        let legacy = MessagePackSerializer.ConvertFromJson(json.ToJsonString(), MessagePackSetup.options) |> SorterPoolSummarySetCodec.decode
        Assert.Equal<sgdPoolStatistics>(summary.Rows, legacy.Rows)
        Assert.True(legacy.Lattice.IsNone)
        let unknown = { mapped.Rows[0] with PoolId = UMX.tag (Guid.NewGuid()) }
        Assert.Throws<ArgumentException>(fun () -> SorterPoolSummarySet.validate { mapped with Rows = [|unknown|] } |> ignore) |> ignore

    [<Theory>]
    [<InlineData("[8,3]")>]
    [<InlineData("[8,3,1,9]")>]
    [<InlineData("[8,3,0]")>]
    let ``saved histogram triples require three integers and valid counts`` (binJson: string) =
        let summary = summarize [|[|evaluation 0 8 3|]|]
        let bytes = SorterPoolSummarySetCodec.encode summary
        let json = JsonNode.Parse(MessagePackSerializer.ConvertToJson(bytes, MessagePackSetup.options))
        json.["Rows"].[0].["SuccessfulLengthHistogram"].AsArray().[0] <- JsonNode.Parse binJson
        let malformed = MessagePackSerializer.ConvertFromJson(json.ToJsonString(), MessagePackSetup.options)
        Assert.ThrowsAny<Exception>(fun () -> SorterPoolSummarySetCodec.decode malformed |> ignore) |> ignore

    [<Fact>]
    let ``report histogram cells contain deterministic JSON triples in CE stage count order`` () =
        let summary = summarize [|[|evaluation 0 8 4; evaluation 0 4 2; evaluation 0 8 4; evaluation 1 8 4|]|]
        let row = EvolutionReports.row summary.Rows[0]
        Assert.Equal(reportValue.Text "[[4,2,1],[8,4,2]]", row["SuccessfulLengthHistogram"])
        Assert.Equal(reportValue.Text "[[8,4,1]]", row["UnsuccessfulLengthHistogram"])
        use output = new MemoryStream()
        CsvReport.write output { Columns = EvolutionReports.columns; Rows = [row] } CancellationToken.None
        Assert.True(output.Length > 0L)
