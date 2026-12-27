namespace Sortopia.Evaluation.Tests

open System
open FSharp.UMX
open Xunit
open Sortopia.Core
open Sortopia.Sorting
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Models.Sorting.Simple.Ce
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd

module InitialPoolSelectionTests =
    let private guid text = GuidUtils.guidFromObjs [box text]
    let private pool name scores =
        let members = scores |> Array.mapi (fun index score ->
            let id = guid $"{name}/{index}"
            let model = msce.create (UMX.tag id) 4<channelCount> [||] [|1|] |> sorterEncodingModel.Msce |> sorterModel.allActive
            let evaluation = sorterEvalV1.create (UMX.tag id) (UMX.tag "all") 4<channelCount> 0<sortableCount> (UMX.tag 0)
                                (UMX.tag (score - 1)) 1<stageLength> (UMX.tag score) (UMX.tag false) 0<stageCrossings> (UMX.tag 0)
                             |> sorterEval.V1
            { Id = UMX.tag id; Model = model; Evaluation = evaluation; MutationIndex = 7<mutationIndex>; MutationMod = 0<mutationMod>
              Birthday = 4<generation>; Lifespan = 0<generation>; ParentId = None; History = SorterPoolHistory.empty })
        { Id = UMX.tag (guid name); RawCeLength = 50<ceIndex>; Members = members; Genealogy = None }
    let private source pools = { Generation = 5<generation>; TestsId = UMX.tag (guid "pool-tests"); Pools = pools; Lattice = None }

    [<Theory>]
    [<InlineData("LCG")>]
    [<InlineData("Net")>]
    [<InlineData("SplitMix64")>]
    let ``pool Random is reproducible independent of source order and samples without replacement`` rng =
        let pools = Array.init 40 (fun index -> pool (string index) [|index + 1|])
        let select seed pools = InitialPoolSelection.select (initialPoolSelection.Random (RngType.fromString rng, seed)) 10 (source pools) |> Array.map _.Id
        let first = select 17 pools
        Assert.Equal<Guid<sorterPoolId>>(first, select 17 (Array.rev pools))
        Assert.Equal(10, Array.distinct first |> Array.length)
        Assert.NotEqual<Guid<sorterPoolId>>(first, select 18 pools)
        Assert.Equal<Guid<sorterPoolId>>(pools |> Array.map _.Id, Array.init 40 (fun index -> (pool (string index) [|index + 1|]).Id))

    [<Fact>]
    let ``pool Best distinguishes mean from best member while retaining the entire pool`` () =
        let exceptional = pool "exceptional" [|1; 9|]
        let consistent = pool "consistent" [|4; 4|]
        let input = source [|exceptional; consistent; pool "poor" [|20|]|]
        let measure = SorterEvalMeasure.fromCompactString "CeLen(fUnsorted=false, fRefl=false)"
        let select aggregation = InitialPoolSelection.select (initialPoolSelection.Best (measure, aggregation)) 1 input |> Array.exactlyOne
        Assert.Same(consistent, select poolScoreAggregation.Mean)
        Assert.Same(exceptional, select poolScoreAggregation.BestMember)
        Assert.Equal(2, (select poolScoreAggregation.BestMember).Members.Length)
        let tied = source [|consistent; { exceptional with Members = consistent.Members }|]
        let selected = InitialPoolSelection.select (initialPoolSelection.Best (measure, poolScoreAggregation.Mean)) 1 tied |> Array.exactlyOne
        Assert.Equal(tied.Pools |> Array.map _.Id |> Array.min, selected.Id)

    [<Fact>]
    let ``pool selection rejects excessive counts and pools excluded by measure filters`` () =
        let input = source [|pool "only" [|2; 3|]|]
        Assert.Throws<ArgumentException>(fun () -> InitialPoolSelection.select InitialPoolSelection.defaultValue 2 input |> ignore) |> ignore
        let reflectionOnly = SorterEvalMeasure.fromCompactString "CeLen(fUnsorted=false, fRefl=true)"
        Assert.Throws<ArgumentException>(fun () -> InitialPoolSelection.select (initialPoolSelection.Best (reflectionOnly, poolScoreAggregation.Mean)) 1 input |> ignore) |> ignore

    [<Theory>]
    [<InlineData("Random(rng=Net, seed=-1)")>]
    [<InlineData("Best(aggregation=Total, measure=CeLen(fUnsorted=false, fRefl=false))")>]
    [<InlineData("Best(aggregation=Mean, measure=unknown)")>]
    let ``invalid pool selection cannot become a runtime value`` text =
        Assert.True(InitialPoolSelection.tryParse text |> Option.isNone)
