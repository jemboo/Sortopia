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
open Sortopia.Models.Sorting.Serialization.Simple.UfK
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Networks

let private prefix = [| ce.create 0 1; ce.create 0 2 |]
let private seedId = Guid.Parse("e623d822-0186-46cf-8c77-e95c89eca482") |> UMX.tag<sorterModelId>
let private generator (width: int) = MsufKRandGen.createUniform rngFactory.LcgFactory (UMX.tag width) prefix 12<stageLength>
let private bytes model = SimpleSorterModelDto.fromDomain (simpleSorterModel.MsufK model) |> MessagePackSetup.serialize

let private packed (m: msuf_k) =
    match m.TryGetPacked20() with
    | ValueSome codes -> codes
    | _ -> failwith "Expected packed 20-channel stages."

[<Fact>]
let ``all 19683 packed stages round trip and expand in original comparator order`` () =
    let codes = [| for seed in 0..80 do
                       for step in 0..242 do
                           yield byte seed
                           yield byte step |]
    let model = msuf_k.fromPacked20 seedId prefix codes
    let stages = model.Stages
    Assert.Equal(19683, stages.Length)
    let seeds = Array.init 81 (fun i -> stages[i * 243].Seed.Array)
    Assert.Equal<int[]>(seeds |> Array.distinct |> Array.sort, seeds)
    Assert.Equal<int>([|1; 0; 3; 2; 5; 4; 7; 6; 9; 8|], seeds[0])
    Assert.Equal<int>([|9 .. -1 .. 0|], seeds[80])
    let modes = [|twoOrbitPairType.Ortho; twoOrbitPairType.Para; twoOrbitPairType.SelfRefl|]
    for code = 0 to 242 do
        let expected = Array.init 5 (fun i -> modes[code / pown 3 i % 3])
        Assert.Equal<twoOrbitPairType>(expected, stages[code].Steps[0].TwoOrbitPairTypes)
    let rebuilt = msuf_k.create seedId 20<channelCount> prefix stages
    Assert.Equal<byte>(codes, packed rebuilt)
    let full = stages |> Array.collect (fun s -> Ce.fromPermSi s.MakePerm_Si)
    Assert.Equal<ce>(Array.append prefix full, (model.MakeSorter None).Ces)
    for n in [0; 1; 9; 10; 11; full.Length - 1; full.Length + 1] do
        Assert.Equal<ce>(Array.append prefix (Array.truncate n full), (model.MakeSorter(Some (UMX.tag n))).Ces)
    Assert.Throws<ArgumentException>(fun () -> model.MakeSorter(Some -1<ceLength>) |> ignore) |> ignore

[<Fact>]
let ``packed path activation agrees with Stage for every stage code and partial or complete prefixes`` () =
    // Visit every code once, interleaving unrelated seeds and unfolding decisions.
    let codes = [| for i in 0 .. 19682 do
                       let code = i * 7919 % 19683
                       yield byte (code / 243)
                       yield byte (code % 243) |]
    let stages =
        (msuf_k.fromPacked20 seedId [||] codes).Stages
        |> Array.map (fun s -> stage.create (Ce.fromPermSi s.MakePerm_Si) 20<channelCount>)
    let check prefix (minimum: int) =
        let model = msuf_k.fromPacked20 seedId prefix codes |> simpleSorterModel.MsufK
        let actual = simpleSorterModelS.createWithMinPathCount model (UMX.tag minimum)
        let mutable previous = stageSequence.createFromCes prefix 20<channelCount> |> Seq.tryLast
        let expected = stages |> Array.map (fun candidate ->
            let keep = previous |> Option.forall (fun p -> int (Stage.getPathCount p candidate) >= minimum)
            if keep then previous <- Some candidate
            keep)
        Assert.Equal<bool>(expected, actual.Activators)
    let complete = stages[0].Ces
    let partial = Array.append complete [|ce.create 0 0; ce.create 18 19|]
    for minimum in [0; 40; 41; 44; 45; 72; 76; 77; 80] do
        check [||] minimum
        check complete minimum
        check partial minimum

[<Theory>]
[<InlineData(20)>]
[<InlineData(24)>]
let ``selected MSUF_K suffixes preserve order and prefix at every cutoff`` width =
    let model = (generator width).MakeSorterModelFromId seedId
    let stages = model.Stages |> Array.map (fun s -> Ce.fromPermSi s.MakePerm_Si)
    for active in [Array.create stages.Length false; Array.init stages.Length (fun i -> i % 3 = 2); Array.create stages.Length true] do
        let selected = simpleSorterModelS.create (simpleSorterModel.MsufK model) active
        let expected = Array.zip active stages |> Array.filter fst |> Array.collect snd
        Assert.Equal<ce>(Array.append prefix expected, (selected.MakeSorter None).Ces)
        for limit in 0 .. expected.Length + 1 do
            let result = selected.MakeSorter (Some (UMX.tag limit))
            Assert.Equal<ce>(Array.append prefix (Array.truncate limit expected), result.Ces)
        Assert.Throws<ArgumentException>(fun () -> selected.MakeSorter (Some -1<ceLength>) |> ignore) |> ignore

[<Fact>]
let ``packing preserves seed and unfolding draws across generators and both mutation variants`` () =
    let seedRates = opsGenRates.create (0.15, 0.25, 0.60)
    let stepRates = opsGenRates.create (0.55, 0.40, 0.05)
    for factory in [rngFactory.LcgFactory; rngFactory.SmxFactory; rngFactory.NetFactory] do
        let gen = MsufKRandGen.create factory 20<channelCount> prefix 1024<stageLength> seedRates stepRates
        let rng = factory.Create %seedId
        let expected = Array.init 1024 (fun _ ->
            let seed = PermRsOps.makeRandomPerm_Rs rng.NextIndex rng.NextFloat seedRates 10
            let step = TwoOrbitTypeOps.makeRandomTwoOrbitUnfolderStep rng.NextFloat 10 stepRates
            msufKStage.create seed [|step|])
        let parent = gen.MakeSorterModelFromId seedId
        Assert.Equal<msufKStage>(expected, parent.Stages)
        for variant in [mutatorVariant.V1; mutatorVariant.V2] do
            let m = msufKRandMutate.createWithWeights factory 0.83 0.43 (1., 4., 3.) (3., 1., 2.) variant
            let seedActions = opsActionRates.createMod 0.83 1. 4. 3.
            let transitions = opsActionRates.createMod 0.43 3. 1. 2. |> opsTransitionRates.createUniformFromRates
            let id = m.MakeSorterModelId parent 3<mutationIndex> 7<mutationMod>
            let r = factory.Create %id
            let mutated = expected |> Array.map (fun s ->
                let mode = seedActions.PickMode r.NextFloat
                let seed = PermRsOps.mutatePerm_Rs r.NextIndex mode s.Seed
                let step = TwoOrbitTypeOps.mutateTwoOrbitUnfolderStep r.NextFloat transitions s.Steps[0]
                msufKStage.create seed [|step|])
            let child = m.MakeSorterModelFromIndexAndMod parent 3<mutationIndex> 7<mutationMod>
            Assert.Equal(id, child.Id)
            Assert.Equal<msufKStage>(mutated, child.Stages)
            Assert.Equal<msufKStage>(expected, parent.Stages)

[<Fact>]
let ``packed and legacy payloads preserve stages and reject invalid codes`` () =
    let model = (generator 20).MakeSorterModelFromId seedId
    let legacy = simpleSorterModelDto.MsufK (MsufKDto.fromDomain model) |> MessagePackSetup.serialize
    let current = bytes model
    Assert.True(current.Length < legacy.Length / 2)
    for payload in [legacy; current] do
        match MessagePackSetup.deserialize<simpleSorterModelDto> payload |> SimpleSorterModelDto.toDomain with
        | simpleSorterModel.MsufK saved ->
            Assert.Equal(seedId, saved.Id)
            Assert.Equal<ce>(prefix, saved.Prefix)
            Assert.Equal<byte>(packed model, packed saved)
        | _ -> failwith "Expected MSUF_K"
    for code in [null; [||]; [|0uy|]; [|0uy;0uy;81uy;0uy|]; [|80uy;243uy|]] do
        Assert.Throws<ArgumentException>(fun () -> msuf_k.fromPacked20 seedId prefix code |> ignore) |> ignore
    let ordinary = (generator 24).MakeSorterModelFromId seedId
    Assert.True(ordinary.TryGetPacked20().IsNone)
    Assert.Equal<byte>(simpleSorterModelDto.MsufK (MsufKDto.fromDomain ordinary) |> MessagePackSetup.serialize, bytes ordinary)

[<Fact>]
let ``activators and concurrent readers never expose the shared comparator table`` () =
    let codes = [| 0uy; 0uy; 7uy; 81uy; 80uy; 242uy |]
    let model = msuf_k.fromPacked20 seedId [||] codes
    let value = simpleSorterModel.MsufK model
    let expected = model.Stages |> Array.map (fun s -> Ce.fromPermSi s.MakePerm_Si)
    codes[0] <- 99uy
    (packed model)[1] <- 255uy
    let s = simpleSorterModelS.create value [|true;false;true|]
    let r = simpleSorterModelR.create value 2 [|1;-1;2|]
    let active = Array.append expected[0] expected[2] |> Array.take 14
    Assert.Equal<ce>(active, (s.MakeSorter(Some 14<ceLength>)).Ces)
    Assert.Equal<ce>(active, (r.MakeSorter(Some 14<ceLength>)).Ces)
    let stages = expected |> Array.map (fun ces -> stage.create ces 20<channelCount>)
    Assert.Equal<stage>(stages, (RandomNetwork.toStages value).Stages)
    System.Threading.Tasks.Parallel.For(0, 512, fun _ ->
        let ces = (model.MakeSorter None).Ces
        Assert.Equal<ce>(Array.concat expected, ces)
        ces[0] <- ce.create 0 19) |> ignore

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
