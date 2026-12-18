module Sortopia.Models.Tests.MsufKTests

open System
open FSharp.UMX
open Xunit
open Sortopia.Core
open Sortopia.Core.Serialization
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Models.Sorting.Simple.UfK
open Sortopia.Models.Sorting.Serialization
open Sortopia.Models.Sorting.Serialization.Simple
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Networks

let private prefix = [| ce.create 0 1; ce.create 0 2 |]
let private seedId = Guid.Parse("e623d822-0186-46cf-8c77-e95c89eca482") |> UMX.tag<sorterModelId>
let private generator (width: int) = MsufKRandGen.createUniform rngFactory.LcgFactory (UMX.tag width) prefix 12<stageLength>
let private bytes model = SimpleSorterModelDto.fromDomain (simpleSorterModel.MsufK model) |> MessagePackSetup.serialize

[<Theory>]
[<InlineData(4, 4, 0)>]
[<InlineData(6, 6, 0)>]
[<InlineData(16, 4, 2)>]
[<InlineData(18, 18, 0)>]
[<InlineData(20, 10, 1)>]
[<InlineData(24, 6, 2)>]
[<InlineData(40, 10, 2)>]
[<InlineData(64, 4, 4)>]
let ``smallest seed uses the MSRS draws followed by the UF4 steps`` width seedWidth depth =
    let g = generator width
    let m = g.MakeSorterModelFromId seedId
    Assert.Equal(seedWidth / 2, m.K)
    Assert.Equal(depth, m.P)
    let rng = rngFactory.LcgFactory.Create %seedId
    let rates = opsGenRates.createUniform()
    for stage in m.Stages do
        let seed = PermRsOps.makeRandomPerm_Rs rng.NextIndex rng.NextFloat rates seedWidth
        Assert.Equal<int>(seed.Array, stage.Seed.Array)
        let mutable orbits = PermSi.getTwoOrbits seed.PermSi
        for i in 0 .. depth - 1 do
            let size = seedWidth <<< i
            let step = TwoOrbitTypeOps.makeRandomTwoOrbitUnfolderStep rng.NextFloat size rates
            Assert.Equal(step, stage.Steps[i])
            let pairs = Array.map2 (fun orbit mode -> TwoOrbitPairOps.unfoldTwoOrbitIntoTwoOrbitPair orbit size mode) orbits step.TwoOrbitPairTypes
            orbits <- TwoOrbitPairOps.makeTwoOrbits pairs |> Seq.toArray
        let actual = stage.MakePerm_Si
        Assert.True(PermSi.isReflectionSymmetric actual)
        Assert.Equal(width / 2, orbits.Length)
        for orbit in orbits do Assert.Equal(orbit.Second, actual.Permutation.permute orbit.First)
    let full = (m.MakeSorter None).Ces
    Assert.Equal(prefix.Length + 12 * width / 2, full.Length)
    for n in [0; 1; width / 2; width / 2 + 1; full.Length] do
        Assert.Equal<ce>(Array.truncate (n + prefix.Length) full, (m.MakeSorter (Some (UMX.tag n))).Ces)

[<Theory>]
[<InlineData(2)>]
[<InlineData(3)>]
[<InlineData(19)>]
let ``unsupported seed dimensions fail before generation`` width =
    Assert.Throws<ArgumentException>(fun () -> generator width |> ignore) |> ignore

[<Fact>]
let ``zero steps match the MSRS generator with the same model id`` () =
    let g = generator 18
    let rs = Rs.MsrsRandGen.createUniform g.RngFactory g.ChannelCount prefix g.StageLength
    let expected = rs.MakeSorterModelFromId seedId
    let actual = g.MakeSorterModelFromId seedId
    Assert.Equal<ce>((expected.MakeSorter None).Ces, (actual.MakeSorter None).Ces)

[<Fact>]
let ``separate seed and unfolding weights persist and replay across generation and mutation`` () =
    let gen = MsufKRandGen.create rngFactory.SmxFactory 20<channelCount> prefix 12<stageLength>
                  (opsGenRates.create(0.,0.,1.)) (opsGenRates.create(1.,0.,0.))
    let restored = SmmMsufKRandGen gen |> SimpleSorterModelGenDto.fromDomain |> MessagePackSetup.serialize
                   |> MessagePackSetup.deserialize<simpleSorterModelGenDto> |> SimpleSorterModelGenDto.toDomain
    Assert.Equal(gen.Id, SimpleSorterModelGen.getId restored)
    let parent = gen.MakeSorterModelFromIndex (UMX.tag 5)
    let serialized = bytes parent
    let decoded = serialized |> MessagePackSetup.deserialize<simpleSorterModelDto> |> SimpleSorterModelDto.toDomain
    Assert.Equal<byte>(serialized, SimpleSorterModelDto.fromDomain decoded |> MessagePackSetup.serialize)
    for stage in parent.Stages do
        Assert.Equal<int>([|9 .. -1 .. 0|], stage.Seed.Array)
        Assert.All(stage.Steps[0].TwoOrbitPairTypes, fun mode -> Assert.Equal(twoOrbitPairType.Ortho, mode))
    for seedRate, rate in [0., 1.; 1., 0.] do
        let m = msufKRandMutate.create rngFactory.SmxFactory seedRate rate 0. 1. 0. mutatorVariant.V2
        let mutator = SmmMsufKRandMutate m |> SimpleSorterModelMutateDto.fromDomain |> MessagePackSetup.serialize
                      |> MessagePackSetup.deserialize<simpleSorterModelMutateDto> |> SimpleSorterModelMutateDto.toDomain
        Assert.Equal(m.Id, SimpleSorterModelMutator.getId mutator)
        let child = m.MakeSorterModelFromIndexAndMod parent (UMX.tag 3) (UMX.tag 7)
        let replay = SimpleSorterModelMutator.makeMutantSorterModelFromId mutator decoded child.Id
        Assert.Equal<byte>(bytes child, SimpleSorterModelDto.fromDomain replay |> MessagePackSetup.serialize)
        Assert.Equal<ce>(prefix, child.Prefix)
        for before, after in Array.zip parent.Stages child.Stages do
            Assert.Equal((seedRate = 0.), (before.Seed.Array = after.Seed.Array))
            Assert.Equal((rate = 0.), (before.Steps = after.Steps))
        Assert.Equal<byte>(serialized, bytes parent)

[<Fact>]
let ``original MSUF_K mutator bytes restore both weight groups and the published identity`` () =
    // LCG, V2, 3% at both levels, shared weights (1, 0.1, 1), written before SeedWeights existed.
    let data = Convert.FromBase64String "kgWBpEl0ZW2Ho1JuZ4KiaWTZJDAwMDAwMDAwLTAwMDAtMDAwMC0wMDAwLTAwMDAwMDAwMDAwMapybmdUeXBlRHRvAKhTZWVkUmF0Zcs/nrhR64UeuKRSYXRlyz+euFHrhR64pU9ydGhvyz/wAAAAAAAApFBhcmHLP7mZmZmZmZqnU2VsZlN5bcs/8AAAAAAAAKdWYXJpYW50olYy"
    let restored = MessagePackSetup.deserialize<simpleSorterModelMutateDto> data |> SimpleSorterModelMutateDto.toDomain
    Assert.Equal(Guid.Parse("e02a768c-7e86-da4e-d6a5-04096b12d4d6"), UMX.untag (SimpleSorterModelMutator.getId restored))

[<Fact>]
let ``each mutation triple selects its own actions across all unfolding steps and survives replay`` () =
    let self = 0., 0., 3.
    let para = 0., 2., 0.
    let gen = MsufKRandGen.create rngFactory.SmxFactory 24<channelCount> prefix 12<stageLength>
                  (opsGenRates.create(0.,0.,1.)) (opsGenRates.create(1.,0.,0.))
    let parent = gen.MakeSorterModelFromId seedId
    for variant in [mutatorVariant.V1; mutatorVariant.V2] do
        let create seed unfolding = msufKRandMutate.createWithWeights rngFactory.SmxFactory 1. 1. seed unfolding variant
        let shared = msufKRandMutate.create rngFactory.SmxFactory 1. 1. 0. 2. 0. variant
        Assert.Equal(shared.Id, (create para para).Id)
        for seed, unfolding, expected in [self, para, twoOrbitPairType.Para; para, self, twoOrbitPairType.SelfRefl] do
            let m = create seed unfolding
            Assert.NotEqual(shared.Id, m.Id)
            let restored = SmmMsufKRandMutate m |> SimpleSorterModelMutateDto.fromDomain |> MessagePackSetup.serialize
                           |> MessagePackSetup.deserialize<simpleSorterModelMutateDto> |> SimpleSorterModelMutateDto.toDomain
            Assert.Equal(m.Id, SimpleSorterModelMutator.getId restored)
            let child = m.MakeSorterModelFromIndexAndMod parent (UMX.tag 3) (UMX.tag 7)
            let replay = SimpleSorterModelMutator.makeMutantSorterModelFromId restored (simpleSorterModel.MsufK parent) child.Id
            Assert.Equal<byte>(bytes child, SimpleSorterModelDto.fromDomain replay |> MessagePackSetup.serialize)
            for stage in child.Stages do
                Assert.Equal((seed = self), (stage.Seed.Array = [|5 .. -1 .. 0|]))
                for step in stage.Steps do
                    Assert.All(step.TwoOrbitPairTypes, fun mode -> Assert.Equal(expected, mode))
        for invalid in [(0., 0., 0.); (-1., 1., 1.); (nan, 0., 1.)] do
            Assert.Throws<ArgumentException>(fun () -> create invalid para |> ignore) |> ignore
            Assert.Throws<ArgumentException>(fun () -> create para invalid |> ignore) |> ignore
