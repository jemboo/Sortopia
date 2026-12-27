namespace Sortopia.Models.Tests.Sorter.Uf

open System
open System.Threading.Tasks
open FSharp.UMX
open Xunit
open Sortopia.Core
open Sortopia.Core.Serialization
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Models.Sorting.Simple.Uf4
open Sortopia.Models.Sorting.Serialization.Simple
open Sortopia.Models.Sorting.Serialization.Simple.Uf4

module Msuf4Packed32Tests =
    let private id = Guid.Parse("47e4d2fe-2688-47e5-a39b-1da95feacf1d") |> UMX.tag<sorterModelId>
    let private prefix = [|ce.create 0 31; ce.create 2 5|]
    let private stage code =
        let kinds = [|twoOrbitPairType.Ortho; twoOrbitPairType.Para; twoOrbitPairType.SelfRefl|]
        let digits = Array.init 15 (fun i -> kinds[code / pown 3 i % 3])
        twoOrbitUf4.create digits[0]
            [| twoOrbitUfStep.create digits[1..2] 4
               twoOrbitUfStep.create digits[3..6] 8
               twoOrbitUfStep.create digits[7..14] 16 |]

    let private packed (model: msuf4) =
        match model.TryGetPacked32() with
        | ValueSome bytes -> bytes
        | _ -> failwith "Expected packed stages"

    [<Fact>]
    let ``packed bytes retain every ternary decision and suffix cutoff`` () =
        let codes = Array.append [|0; 1; 2; 255; 256; 65535; 65536; 14348906|] [|for i in 1..14 -> pown 3 i|]
        let originals = codes |> Array.map stage
        let model = msuf4.create id 32<channelCount> prefix originals
        let bytes = codes |> Array.collect (fun c -> [|byte c; byte (c >>> 8); byte (c >>> 16)|])
        Assert.Equal<byte>(bytes, packed model)
        let imported = msuf4.fromPacked32 id prefix bytes
        bytes[0] <- 99uy
        (packed imported)[1] <- 99uy
        Assert.Equal<twoOrbitUf4 array>(originals, imported.TwoOrbitUnfolder4s)
        let full = originals |> Array.collect (fun s -> Ce.fromPermSi s.MakePerm_Si)
        for n in [0; 1; 15; 16; 17; 31; 32; full.Length-1; full.Length; full.Length+1] do
            let actual = imported.MakeSorter(Some (UMX.tag n))
            Assert.Equal<ce>(Array.append prefix (Array.truncate n full), actual.Ces)
        Assert.Equal<ce>(Array.append prefix full, (model.MakeSorter None).Ces)
        Assert.Throws<ArgumentException>(fun () -> model.MakeSorter(Some -1<ceLength>) |> ignore) |> ignore
        for bytes in [null; [||]; [|0uy; 1uy|]; [|0uy; 0uy; 0uy; 255uy; 255uy; 255uy|]] do
            Assert.Throws<ArgumentException>(fun () -> msuf4.fromPacked32 id prefix bytes |> ignore) |> ignore

    [<Fact>]
    let ``network stages and activator models preserve order when skipping packed stages`` () =
        let originals = [|stage 123; stage 456; stage 789|]
        let model = msuf4.create id 32<channelCount> [||] originals |> sorterEncodingModel.Msuf4
        let expected = originals |> Array.map (fun s -> Ce.fromPermSi s.MakePerm_Si)
        let stages = expected |> Array.map (fun ces -> Sortopia.Sorting.Networks.stage.create ces 32<channelCount>)
        Assert.Equal<stage>(stages, (RandomNetwork.toStages model).Stages)
        let active = Array.append expected[0] expected[2] |> Array.take 19
        let s = sorterModel.independent model [|true; false; true|]
        let r = sorterModel.bounded model 2 [|2; -1; 1|]
        Assert.Equal<ce>(active, (s.MakeSorter (Some 19<ceLength>)).Ces)
        Assert.Equal<ce>(active, (r.MakeSorter (Some 19<ceLength>)).Ces)

    [<Fact>]
    let ``seeded generation and mutation agree with ordinary unfolders for every rng and both variants`` () =
        let a = opsGenRates.create (0.2, 0.3, 0.5)
        let b = opsGenRates.create (0.7, 0.2, 0.1)
        for factory in [rngFactory.LcgFactory; rngFactory.NetFactory; rngFactory.SmxFactory] do
            let gen = Msuf4RandGen.create factory 32<channelCount> prefix 101<stageLength> a [b;a;b]
            let rng = factory.Create (UMX.untag id)
            let originals = Array.init 101 (fun _ -> RandomUnfolderOps4.makeRandomTwoOrbitUf4 rng.NextFloat gen.GenRates)
            let parent = gen.MakeSorterModelFromId id
            Assert.Equal<twoOrbitUf4 array>(originals, parent.TwoOrbitUnfolder4s)
            for variant, make in [mutatorVariant.V1, Uf4MutationRates.makeV1; mutatorVariant.V2, Uf4MutationRates.makeV2] do
                let rates = make 32 0.67 0.32 2.5 1.0 0.05
                let mutator = msuf4RandMutate.create factory rates variant
                let childId = mutator.MakeSorterModelId parent 17<mutationIndex> 3<mutationMod>
                let random = factory.Create (UMX.untag childId)
                let expected = originals |> Array.map (RandomUnfolderOps4.mutateTwoOrbitUf4 random.NextFloat rates)
                let child = mutator.MakeSorterModelFromIndexAndMod parent 17<mutationIndex> 3<mutationMod>
                Assert.Equal(childId, child.Id)
                Assert.Equal<twoOrbitUf4 array>(expected, child.TwoOrbitUnfolder4s)
                Assert.Equal<twoOrbitUf4 array>(originals, parent.TwoOrbitUnfolder4s)
                Assert.Equal<ce>(prefix, child.Prefix)

    [<Fact>]
    let ``last unfolding choices agree with ordinary expansion for every 16 channel intermediate`` () =
        // Each of the eight final orbits takes all three decisions. Include
        // mixed decisions too, to detect any permutation of the eight orbits.
        for last in [0; 3280; 6560; 1379] do
            let stages = Array.init 2187 (fun i -> stage (i + last * 2187))
            let model = msuf4.create id 32<channelCount> [||] stages
            let expected = stages |> Array.collect (fun s -> Ce.fromPermSi s.MakePerm_Si)
            Assert.Equal<ce>(expected, (model.MakeSorter None).Ces)

    [<Fact>]
    let ``concurrent expansion keeps colliding cache entries and partial stages independent`` () =
        let cases = Array.init 16 (fun i ->
            let s = stage (12345 + i * (1 <<< 18))
            let model = msuf4.create id 32<channelCount> [||] [|s|]
            model, Ce.fromPermSi s.MakePerm_Si)
        Parallel.For(0, 2048, fun i ->
            let model, expected = cases[i % cases.Length]
            let actual = (model.MakeSorter None).Ces
            Assert.Equal<ce>(expected, actual)
            actual[0] <- ce.create 0 1
            Assert.Equal<ce>(Array.take 9 expected, (model.MakeSorter (Some 9<ceLength>)).Ces)) |> ignore

    [<Fact>]
    let ``legacy and packed model payloads agree and atypical shapes stay expanded`` () =
        let values = Array.init 128 (fun i -> stage (i * 99991))
        let original = msuf4.create id 32<channelCount> prefix values
        let old = sorterEncodingModelDto.Msuf4 (Msuf4Dto.fromDomain original) |> MessagePackSetup.serialize
        let current = sorterEncodingModel.Msuf4 original |> SorterEncodingModelDto.fromDomain |> MessagePackSetup.serialize
        Assert.True(current.Length < old.Length / 8)
        for bytes in [old; current] do
            match MessagePackSetup.deserialize<sorterEncodingModelDto> bytes |> SorterEncodingModelDto.toDomain with
            | sorterEncodingModel.Msuf4 restored ->
                Assert.Equal(id, restored.Id)
                Assert.Equal<ce>(prefix, restored.Prefix)
                Assert.Equal<byte>(packed original, packed restored)
            | _ -> failwith "Wrong model"
        let step = values[0].TwoOrbitUnfolderSteps[0]
        let unusual = twoOrbitUf4.create twoOrbitPairType.Para [|step;step;step|]
        let other = msuf4.create id 32<channelCount> prefix [|unusual|]
        Assert.True(other.TryGetPacked32().IsNone)
        Assert.Same(unusual, other.TwoOrbitUnfolder4s[0])
