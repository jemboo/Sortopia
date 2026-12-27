namespace Sortopia.Evaluation.Tests

open System
open System.Threading
open System.Threading.Tasks
open FSharp.UMX
open Xunit
open Sortopia.Core
open Sortopia.Core.Serialization
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Inputs
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Models.Sorting.Simple.Ce
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd
open Sortopia.Evaluation.Serialization

module ToroidalPoolSetTests =
    let private guid name = GuidUtils.guidFromObjs [box name]
    let private models count =
        let network = [|ce.create 0 1; ce.create 2 3; ce.create 0 2; ce.create 1 3; ce.create 1 2|] |> Array.map Ce.toIndex
        let values = Array.init count (fun index ->
            msce.create (UMX.tag (guid (string index))) 4<channelCount> [||] network
            |> sorterEncodingModel.Msce |> sorterModel.allActive)
        sorterModelSet.create (UMX.tag (guid "toroidal-models")) values 5<ceLength>

    let private tests (width: int) =
        let channels = UMX.tag<channelCount> width
        Array.init (1 <<< width) (fun mask ->
            sortableBoolArray.create(Array.init width (fun bit -> (mask &&& (1 <<< bit)) <> 0), channels))
        |> sortableBinaryTests.create (UMX.tag (guid $"toroidal-tests-{width}")) channels
        |> sortableTests.Bools

    let private create width height source inputs =
        ToroidalPoolSet.create (ParallelOptions(MaxDegreeOfParallelism = 1)) width height source inputs

    [<Theory>]
    [<InlineData(6, 20, 6)>]
    [<InlineData(30, 20, 16)>]
    [<InlineData(12, 3, 3)>]
    let ``unified initializer caps selection and leaves remaining slots empty`` (initialCount: int) sourceCount expected =
        let source = models sourceCount
        let value = ToroidalPoolSet.createToroidal (ParallelOptions(MaxDegreeOfParallelism = 1)) 2<latticeDistance> 2<latticeDistance>
                        4<sorterCount> (UMX.tag initialCount) initialSorterSelection.InOrder source (tests 4)
        Assert.Equal(4, value.Pools.Length)
        Assert.Equal(expected, value.Pools |> Array.sumBy (fun p -> p.Members.Length))
        value.Pools |> Array.iteri (fun i p ->
            Assert.Equal<sorterModel>([| for j in i .. 4 .. expected - 1 -> source.SorterModels[j] |], p.Members |> Array.map _.Model))
        SorterPoolSet.validate value |> ignore

    [<Fact>]
    let ``unified InOrder preserves legacy complete payload and identities`` () =
        let source, inputs = models 14, tests 4
        let old = create 2<latticeDistance> 3<latticeDistance> source inputs
        let next = ToroidalPoolSet.createToroidal (ParallelOptions()) 2<latticeDistance> 3<latticeDistance> 3<sorterCount> 14<sorterCount>
                       initialSorterSelection.InOrder source inputs
        Assert.Equal(old, next)

    [<Fact>]
    let ``unified random and Best preserve legacy selection payloads`` () =
        let source, inputs = models 12, tests 4
        for selection in [InitialSorterSelection.defaultValue; initialSorterSelection.Best (SorterEvalMeasure.stageBiasedFilterUnsorted, false)] do
            let old = ToroidalPoolSet.createSelected (ParallelOptions()) 2<latticeDistance> 2<latticeDistance> 2<sorterCount> selection source inputs
            let next = ToroidalPoolSet.createToroidal (ParallelOptions()) 2<latticeDistance> 2<latticeDistance> 2<sorterCount> 8<sorterCount> selection source inputs
            Assert.Equal(old, next)

    [<Fact>]
    let ``unified Best uses all eligible distinct models when fewer qualify`` () =
        let selection = initialSorterSelection.Best (SorterEvalMeasure.stageBiasedFilterUnsorted, true)
        let value = ToroidalPoolSet.createToroidal (ParallelOptions()) 2<latticeDistance> 2<latticeDistance> 2<sorterCount> 8<sorterCount> selection (models 12) (tests 4)
        Assert.Equal<int>([|1;0;0;0|], value.Pools |> Array.map (fun p -> p.Members.Length))
        Assert.Equal(initialSorterSelection.InOrder, InitialSorterSelection.fromString (InitialSorterSelection.toString initialSorterSelection.InOrder))

    [<Fact>]
    let ``partial InOrder populations have distinct pool identities`` () =
        let source, inputs = models 12, tests 4
        let make count = ToroidalPoolSet.createToroidal (ParallelOptions()) 2<latticeDistance> 2<latticeDistance> 4<sorterCount> count initialSorterSelection.InOrder source inputs
        Assert.NotEqual((make 5<sorterCount>).Pools[0].Id, (make 6<sorterCount>).Pools[0].Id)

    [<Theory>]
    [<InlineData(2, 3, 14)>]
    [<InlineData(2, 3, 12)>]
    [<InlineData(1, 1, 3)>]
    [<InlineData(1, 3, 3)>]
    [<InlineData(3, 1, 7)>]
    let ``every model is assigned once in round robin order on a fully occupied torus`` width height modelCount =
        let source, inputs = models modelCount, tests 4
        let value = create width height source inputs
        let count = int width * int height
        Assert.Equal(0<generation>, value.Generation)
        Assert.Equal(SortableTests.getId inputs, value.TestsId)
        Assert.Equal(count, value.Pools.Length)
        Assert.Equal(bigint count, value.Lattice.Value.Count)
        Assert.Equal<int<latticeDistance>>([|width; height|], value.Lattice.Value.Lengths)
        let ordered = source.SorterModels
        value.Pools |> Array.iteri (fun poolIndex pool ->
            let expected = [|for index in poolIndex .. count .. modelCount - 1 -> ordered[index]|]
            Assert.Equal<sorterModel>(expected, pool.Members |> Array.map _.Model)
            Assert.Equal(5<ceIndex>, pool.RawCeLength)
            Assert.Equal(None, pool.Genealogy)
            Assert.Equal(latticePoint.create [|UMX.tag (poolIndex % int width); UMX.tag (poolIndex / int width)|], value.Lattice.Value.Positions[pool.Id])
            for memberValue in pool.Members do
                Assert.Equal(0<mutationIndex>, memberValue.MutationIndex)
                Assert.Equal(0<mutationMod>, memberValue.MutationMod)
                Assert.Equal(0<generation>, memberValue.Birthday)
                Assert.Equal(None, memberValue.ParentId)
                Assert.Equal(SorterPoolHistory.empty, memberValue.History)
                Assert.Equal(0, int (SorterEval.getUnsortedCount memberValue.Evaluation)))
        let ids = value.Pools |> Array.collect _.Members |> Array.map (fun memberValue -> SorterModel.getId memberValue.Model)
        Assert.Equal(modelCount, ids.Length)
        Assert.Equal(modelCount, (Array.distinct ids).Length)
        Assert.Equal(value, create width height source inputs)
        let restored = value |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
                             |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
        Assert.Equal(value, restored)
        Assert.Equal(Some value.Pools[count - 1], SorterPoolSet.tryGetPoolAt (latticePoint.create [|-1<latticeDistance>; -1<latticeDistance>|]) value)

    [<Fact>]
    let ``changing lattice shape gives pools distinct identities`` () =
        let source, inputs = models 6, tests 4
        let first, second = create 2<latticeDistance> 3<latticeDistance> source inputs, create 3<latticeDistance> 2<latticeDistance> source inputs
        Assert.Empty(Set.intersect (first.Pools |> Seq.map _.Id |> Set.ofSeq) (second.Pools |> Seq.map _.Id |> Set.ofSeq))

    [<Theory>]
    [<InlineData(0, 2)>]
    [<InlineData(2, 0)>]
    [<InlineData(-1, 2)>]
    [<InlineData(2147483647, 2)>]
    let ``invalid or unrepresentable grid sizes are rejected`` width height =
        Assert.Throws<ArgumentException>(fun () -> create width height (models 6) (tests 4) |> ignore) |> ignore

    [<Theory>]
    [<InlineData(0)>]
    [<InlineData(5)>]
    let ``too few models cannot leave empty pools`` count =
        let error = Assert.Throws<ArgumentException>(fun () -> create 2<latticeDistance> 3<latticeDistance> (models count) (tests 4) |> ignore)
        Assert.Contains("at least one model", error.Message)

    [<Fact>]
    let ``source models and tests must have matching widths`` () =
        Assert.Throws<ArgumentException>(fun () -> create 2<latticeDistance> 3<latticeDistance> (models 6) (tests 8) |> ignore) |> ignore

    [<Fact>]
    let ``cancelled initialization does not evaluate models`` () =
        use cancellation = new CancellationTokenSource()
        cancellation.Cancel()
        let options = ParallelOptions(CancellationToken = cancellation.Token)
        Assert.Throws<OperationCanceledException>(fun () -> ToroidalPoolSet.create options 2<latticeDistance> 3<latticeDistance> (models 6) (tests 4) |> ignore) |> ignore

    [<Fact>]
    let ``best selected population fills each site and preserves rank round robin order`` () =
        let source, inputs = models 12, tests 4
        let options = ParallelOptions(MaxDegreeOfParallelism = 1)
        let selection = initialSorterSelection.Best(SorterEvalMeasure.stageBiasedFilterUnsorted, false)
        let value = ToroidalPoolSet.createSelected options 2<latticeDistance> 2<latticeDistance> 2<sorterCount> selection source inputs
        // Equal-scoring networks break ties by model ID, independently of source insertion order.
        let expected = source.SorterModels |> Array.take 8
        Assert.Equal(12, source.Count)
        Assert.Equal<int<latticeDistance>>([|2<latticeDistance>; 2<latticeDistance>|], value.Lattice.Value.Lengths)
        value.Pools |> Array.iteri (fun index pool ->
            Assert.Equal<sorterModel>([|expected[index]; expected[index + 4]|], pool.Members |> Array.map _.Model)
            Assert.All(pool.Members, fun memberValue -> Assert.Equal(0, int (SorterEval.getUnsortedCount memberValue.Evaluation))))
        Assert.Equal(value, ToroidalPoolSet.createSelected options 2<latticeDistance> 2<latticeDistance> 2<sorterCount> selection source inputs)
        let different = ToroidalPoolSet.createSelected options 2<latticeDistance> 2<latticeDistance> 1<sorterCount> selection source inputs
        Assert.Empty(Set.intersect (value.Pools |> Seq.map _.Id |> Set.ofSeq) (different.Pools |> Seq.map _.Id |> Set.ofSeq))
        let deduplicated = initialSorterSelection.Best(SorterEvalMeasure.stageBiasedFilterUnsorted, true)
        Assert.Throws<ArgumentException>(fun () -> ToroidalPoolSet.createSelected options 2<latticeDistance> 2<latticeDistance> 2<sorterCount> deduplicated source inputs |> ignore) |> ignore

    [<Fact>]
    let ``random selection is reproducible and never duplicates or invents source models`` () =
        let source, inputs = models 12, tests 4
        let options = ParallelOptions(MaxDegreeOfParallelism = 1)
        let selection = initialSorterSelection.Random(rngType.Smx, 42)
        let value = ToroidalPoolSet.createSelected options 2<latticeDistance> 2<latticeDistance> 2<sorterCount> selection source inputs
        let ids = value.Pools |> Array.collect _.Members |> Array.map (fun memberValue -> SorterModel.getId memberValue.Model)
        Assert.Equal(8, (Array.distinct ids).Length)
        Assert.All(ids, fun id -> Assert.Contains(id, source.SorterModels |> Array.map SorterModel.getId))
        Assert.All(value.Pools, fun pool -> Assert.Equal(2, pool.Members.Length))
        Assert.Equal(value, ToroidalPoolSet.createSelected options 2<latticeDistance> 2<latticeDistance> 2<sorterCount> selection source inputs)

    [<Theory>]
    [<InlineData(0)>]
    [<InlineData(4)>]
    [<InlineData(2147483647)>]
    let ``invalid or unavailable selected population sizes are rejected`` size =
        Assert.Throws<ArgumentException>(fun () ->
            ToroidalPoolSet.createSelected (ParallelOptions()) 2<latticeDistance> 2<latticeDistance> size InitialSorterSelection.defaultValue (models 12) (tests 4) |> ignore) |> ignore
