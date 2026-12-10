namespace Sortopia.Models.Tests.Sorter.Uf

open System
open System.Threading.Tasks
open FSharp.UMX
open Xunit
open Sortopia.Core
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Models.Sorting.Simple.Uf4
open Sortopia.Models.Sorting.Serialization.Simple.Uf4

module Msuf4StageSharingTests =
    let private stage value =
        let kinds = [|twoOrbitPairType.Ortho; twoOrbitPairType.Para; twoOrbitPairType.SelfRefl|]
        let digits = Array.init 7 (fun position -> kinds[value / pown 3 position % 3])
        twoOrbitUf4.create digits[0]
            [|twoOrbitUfStep.create digits[1..2] 4; twoOrbitUfStep.create digits[3..6] 8|]

    let private model stages = msuf4.create (UMX.tag Guid.Empty) 16<channelCount> [|ce.create 0 1|] stages
    let private expand (value: twoOrbitUf4) = value.MakePerm_Si |> PermSi.getTwoOrbits |> Array.map Ce.fromTwoOrbit

    [<Fact>]
    let ``all 2187 stages share by value and preserve every cutoff and prefix`` () =
        let indices = System.Collections.Generic.HashSet<int>()
        for value = 0 to 2186 do
            let original = stage value
            match TwoOrbitUnfolder4.tryGet16ChannelIndex original with
            | ValueSome index -> Assert.True(indices.Add index)
            | ValueNone -> failwith "Conventional 16-channel stage was not indexed."
            let other = stage ((value + 1) % 2187)
            let first = model [|original; other|]
            let second = model [|stage value; stage ((value + 1) % 2187)|]
            Assert.Equal(original, first.TwoOrbitUnfolder4s[0])
            Assert.Same(first.TwoOrbitUnfolder4s[0], second.TwoOrbitUnfolder4s[0])
            let restored = first |> Msuf4Dto.fromDomain |> Msuf4Dto.toDomain
            Assert.Same(first.TwoOrbitUnfolder4s[0], restored.TwoOrbitUnfolder4s[0])
            let suffix = Array.append (expand original) (expand other)
            for cutoff in [None; Some 0; Some 1; Some 7; Some 8; Some 9; Some 15; Some 16; Some 17] do
                let actual = first.MakeSorter (cutoff |> Option.map UMX.tag)
                let expected = Array.append first.Prefix (match cutoff with None -> suffix | Some n -> Array.truncate n suffix)
                Assert.Equal<ce>(expected, actual.Ces)
                Assert.Equal(actual.SorterId, (restored.MakeSorter (cutoff |> Option.map UMX.tag)).SorterId)
        Assert.Equal(2187, indices.Count)

    [<Fact>]
    let ``concurrent creation and expansion publish one immutable representative`` () =
        let values = Array.zeroCreate<msuf4> 1024
        Parallel.For(0, values.Length, fun index ->
            let value = model [|stage 1701|]
            Assert.Equal<ce>(Array.append value.Prefix (expand (stage 1701)), (value.MakeSorter None).Ces)
            values[index] <- value) |> ignore
        let shared = values[0].TwoOrbitUnfolder4s[0]
        for value in values do Assert.Same(shared, value.TwoOrbitUnfolder4s[0])
        let expected = (values[0].MakeSorter None).Ces
        let exposed = values[0].TwoOrbitUnfolder4s
        exposed[0] <- stage 12
        let steps = shared.TwoOrbitUnfolderSteps
        let kinds = steps[0].TwoOrbitPairTypes
        kinds[0] <- twoOrbitPairType.SelfRefl
        steps[0] <- twoOrbitUfStep.create [|twoOrbitPairType.Para; twoOrbitPairType.Para|] 4
        let ces = (values[0].MakeSorter None).Ces
        ces[0] <- ce.create 14 15
        Assert.Equal<ce>(expected, (values[0].MakeSorter None).Ces)

    [<Fact>]
    let ``mutation shares equal values without changing the random stream`` () =
        let originals = Array.init 32 (fun index -> stage (index * 61))
        let parent = model originals
        let rates = Uf4MutationRates.makeV2 16 0.03 0.03 2.5 1.0 0.05
        let mutator = msuf4RandMutate.create rngFactory.LcgFactory rates mutatorVariant.V2
        let id = mutator.MakeSorterModelId parent 17<mutationIndex> 3<mutationMod>
        let expectedRng = rngFactory.LcgFactory.Create (UMX.untag id)
        let expected = originals |> Array.map (RandomUnfolderOps4.mutateTwoOrbitUf4 expectedRng.NextFloat rates)
        let actual = mutator.MakeSorterModelFromIndexAndMod parent 17<mutationIndex> 3<mutationMod>
        Assert.Equal<twoOrbitUf4 array>(expected, actual.TwoOrbitUnfolder4s)
        Assert.Equal(id, actual.Id)
        let restored = actual |> Msuf4Dto.fromDomain |> Msuf4Dto.toDomain
        Array.iter2 (fun a b -> Assert.Same(a, b)) actual.TwoOrbitUnfolder4s restored.TwoOrbitUnfolder4s

    [<Theory>]
    [<InlineData(4)>]
    [<InlineData(8)>]
    [<InlineData(32)>]
    let ``other widths retain ordinary expansion`` width =
        let original = twoOrbitUf4.create twoOrbitPairType.Para
                           (Array.init (MathUtils.exactLog2 (width / 4)) (fun index ->
                               let order = 4 * pown 2 index
                               twoOrbitUfStep.create (Array.create (order / 2) twoOrbitPairType.Ortho) order))
        Assert.Equal(ValueNone, TwoOrbitUnfolder4.tryGet16ChannelIndex original)
        let value = msuf4.create (UMX.tag Guid.Empty) (UMX.tag width) [||] [|original|]
        Assert.Same(original, value.TwoOrbitUnfolder4s[0])
        Assert.Equal<ce>(expand original, (value.MakeSorter None).Ces)

    [<Fact>]
    let ``unusual step shapes are not aliased into the conventional cache`` () =
        let step = twoOrbitUfStep.create [|twoOrbitPairType.Ortho; twoOrbitPairType.Para|] 4
        let original = twoOrbitUf4.create twoOrbitPairType.Ortho [|step; step|]
        Assert.Equal(ValueNone, TwoOrbitUnfolder4.tryGet16ChannelIndex original)
        Assert.Same(original, (model [|original|]).TwoOrbitUnfolder4s[0])
