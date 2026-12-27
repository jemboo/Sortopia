module Sortopia.Models.Tests.SimpleSorterModelSTests

open System
open FSharp.UMX
open Xunit
open MessagePack
open MessagePack.FSharp
open MessagePack.Resolvers
open Sortopia.Core
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Models.Sorting.Simple.Ce
open Sortopia.Models.Sorting.Simple.Rs
open Sortopia.Models.Sorting.Simple.Si
open Sortopia.Models.Sorting.Simple.Uf4
open Sortopia.Models.Sorting.Simple.Uf6
open Sortopia.Models.Sorting.Serialization
open Sortopia.Models.Sorting.Serialization.Simple

let private model kind =
    let id = UMX.tag (Guid.NewGuid())
    match kind with
    | "Msce" -> msce.create id 4<channelCount> [||] [|0; 1; 2|] |> sorterEncodingModel.Msce
    | "Mssi" -> mssi.create id 4<channelCount> [||] ([|[|1; 0; 3; 2|]; [|2; 3; 0; 1|]; [|3; 2; 1; 0|]|] |> Array.map permSi.create) |> sorterEncodingModel.Mssi
    | "Msrs" -> msrs.create id 4<channelCount> [||] ([|[|1; 0; 3; 2|]; [|2; 3; 0; 1|]; [|3; 2; 1; 0|]|] |> Array.map permRs.create) |> sorterEncodingModel.Msrs
    | "Msuf4" -> msuf4.create id 4<channelCount> [||] ([|twoOrbitPairType.Ortho; twoOrbitPairType.Para; twoOrbitPairType.SelfRefl|] |> Array.map (fun seed -> twoOrbitUf4.create seed [||])) |> sorterEncodingModel.Msuf4
    | "Msuf6" -> msuf6.create id 6<channelCount> [||] ([|twoOrbitTripleType.Ortho1; twoOrbitTripleType.Ortho2; twoOrbitTripleType.SelfRefl|] |> Array.map (fun seed -> twoOrbitUf6.create seed [||])) |> sorterEncodingModel.Msuf6
    | _ -> failwith "Unknown test model"

let private mutator kind (rate: float) =
    let rng = rngFactory.LcgFactory
    let r = UMX.tag rate
    match kind with
    | "Msce" -> msceRandMutate.create rng (indelRates.create (rate, 0.0, 0.0)) (UMX.tag true) mutatorVariant.V1 |> SmmMsceRandMutate
    | "Mssi" -> SorterEncodingMutator.getMssiModelMutator rng (UMX.tag true) r (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V1
    | "Msrs" -> SorterEncodingMutator.getMsrsModelMutator rng (UMX.tag true) r (UMX.tag 1.0) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V1
    | "Msuf4" -> SorterEncodingMutator.getMsuf4ModelMutator 16<channelCount> rng (UMX.tag true) (UMX.tag rate) r (UMX.tag 1.0) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V2
    | "Msuf6" -> SorterEncodingMutator.getMsuf6ModelMutator 12<channelCount> rng (UMX.tag true) (UMX.tag rate) r (UMX.tag 1.0) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V1
    | "MsufK" -> SorterEncodingMutator.getMsufKModelMutator rng (UMX.tag rate) r
                    (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) mutatorVariant.V2
    | _ -> failwith "Unknown test mutator"

let private options =
    MessagePackSerializerOptions.Standard.WithResolver(
        CompositeResolver.Create(FSharpResolver.Instance, ContractlessStandardResolver.Instance))

let private roundTrip source =
    let bytes = MessagePackSerializer.Serialize(SorterModelDto.fromDomain source, options)
    MessagePackSerializer.Deserialize<sorterModelDto>(bytes, options) |> SorterModelDto.toDomain

[<Theory>]
[<InlineData("Msce", 8)>]
[<InlineData("Mssi", 9)>]
[<InlineData("Msrs", 18)>]
[<InlineData("Msuf4", 16)>]
[<InlineData("Msuf6", 12)>]
[<InlineData("MsufK", 20)>]
let ``Each encoding supports every activation through generation mutation evaluation and MessagePack`` name (width: int) =
    let encoding = SorterEncoding.fromString name
    let prefix = [|ce.create 0 1|]
    let generator = SorterEncodingGen.makeUniform rngFactory.LcgFactory (UMX.tag width) prefix 8<stageLength> encoding (UMX.tag true)
    let changes = mutator name 0.35
    let maximum = Stage.getMaxPairPathCount (UMX.tag width)
    let minimum = maximum - 4<stagePathCount>
    let cases = [
        activationGenerator.AllActive, activationMutation.AllActive
        activationGenerator.BoundedInteger (3, 1), activationMutation.BoundedInteger 0.6
        activationGenerator.IndependentBoolean 0.6, activationMutation.IndependentBoolean 0.4
        activationGenerator.PathThreshold minimum, activationMutation.PathThreshold None
        activationGenerator.PathThreshold minimum, activationMutation.PathThreshold (Some maximum) ]
    for ranked, (initial, mutation) in List.allPairs [false; true] cases do
        let kind = if ranked then SorterModelKind.ranked encoding initial.Kind else SorterModelKind.create encoding initial.Kind
        Assert.Equal(kind, SorterModelKind.fromString (SorterModelKind.toString kind))
        let gen = if ranked then sorterModelGen.createRanked generator initial else sorterModelGen.create generator initial
        let genBytes = MessagePackSerializer.Serialize(SorterModelGenDto.fromDomain gen, options)
        let decodedGen = MessagePackSerializer.Deserialize<sorterModelGenDto>(genBytes, options) |> SorterModelGenDto.toDomain
        Assert.Equal(kind, decodedGen.Kind)
        Assert.Equal(gen.Id, decodedGen.Id)
        let parent = gen.MakeSorterModelFromIndex 3<sortingGenIndex>
        Assert.Equal(parent.Id, gen.MakeSorterModelId 3<sortingGenIndex>)
        let seed = if ranked then gen.MakeEncodingId 3<sortingGenIndex> else parent.Id
        Assert.Equal(parent, decodedGen.MakeSorterModelFromId seed)
        if ranked then
            Assert.Equal<uint64>(rankedSorterModel.initialRanks (SorterEncodingModel.getLength parent.Encoding), parent.Ranking.Value.Ranker)
            let natural = sorterModel.create parent.Encoding parent.Activation
            Assert.Equal<ce>((natural.MakeSorter None).Ces, (parent.MakeSorter None).Ces)
        let underlying = sorterModelMutator.create changes mutation
        let change = if ranked then sorterModelMutator.withRanker underlying 1. else underlying
        let changeBytes = MessagePackSerializer.Serialize(SorterModelMutatorDto.fromDomain change, options)
        let restored = MessagePackSerializer.Deserialize<sorterModelMutatorDto>(changeBytes, options) |> SorterModelMutatorDto.toDomain
        Assert.Equal(kind, restored.Kind)
        Assert.Equal(mutation, restored.Activation)
        Assert.Equal(change.Id, restored.Id)
        let child = change.MakeSorterModelFromIndexAndMod parent 2<mutationIndex> 7<mutationMod>
        Assert.Equal(child.Id, change.MakeSorterModelId parent 2<mutationIndex> 7<mutationMod>)
        let childSeed = if ranked then change.MakeEncodingId parent 2<mutationIndex> 7<mutationMod> else child.Id
        Assert.Equal(child, restored.MakeSorterModelFromId (roundTrip parent) childSeed)
        if ranked then
            Array.iter2 (fun (before: uint64) after ->
                Assert.Equal(1, System.Numerics.BitOperations.PopCount(before ^^^ after)))
                parent.Ranking.Value.Ranker child.Ranking.Value.Ranker
        for model in [parent; child] do
            Assert.Equal(kind, model.Kind)
            Assert.Equal(model, roundTrip model)
            for limit in [None; Some 0<ceLength>; Some 3<ceLength>] do
                let whole = model.MakeSorter limit
                let suffix = model.MakeEvaluationSuffix limit
                Assert.Equal(whole.SorterId, suffix.SorterId)
                Assert.Equal<ce>(whole.Ces, Array.append prefix suffix.Ces)

[<Fact>]
let ``Independent and derived Boolean activations cannot be interchanged during mutation`` () =
    let encoded = model "Msrs"
    let derived = sorterModel.createWithMaxPaths encoded
    let independent = sorterModel.independent encoded derived.ActiveMask
    let changes = mutator "Msrs" 0.5
    let flips = sorterModelMutator.independent changes 1.
    let paths = sorterModelMutator.inheritPaths changes
    for change, parent in [flips, derived; paths, independent] do
        Assert.Throws<ArgumentException>(fun () -> change.MakeSorterModelFromId parent parent.Id |> ignore) |> ignore
        Assert.Throws<ArgumentException>(fun () -> change.MakeSorterModelId parent 0<mutationIndex> 0<mutationMod> |> ignore) |> ignore

[<Fact>]
let ``Max paths starts at the last prefix stage and skips any number of rejected stages`` () =
    let a = permSi.create [|1; 0; 3; 2; 5; 4; 7; 6|]
    let b = permSi.create [|1; 0; 3; 2; 6; 7; 4; 5|]
    let c = permSi.create [|2; 3; 0; 1; 6; 7; 4; 5|]
    // B shares pairs with both A and C. A and C have no pair in common.
    let prefix = Array.append (Ce.fromPermSi c) (Ce.fromPermSi a)
    let source = mssi.create (UMX.tag (Guid.NewGuid())) 8<channelCount> prefix [|a; b; b; c; c; a|] |> sorterEncodingModel.Mssi
    let selected = sorterModel.createWithMaxPaths source
    Assert.Same(source, selected.Encoding)
    Assert.Equal<bool>([|false; false; false; true; false; true|], selected.ActiveMask)
    let expected = Array.concat [prefix; Ce.fromPermSi c; Ce.fromPermSi a]
    Assert.Equal<ce>(expected, (selected.MakeSorter None).Ces)
    // Two repeated comparators reduce 32 reachable pairs to 24.
    let atLimit = sorterModel.createWithMinPathCount source 24<stagePathCount>
    Assert.Equal<bool>([|false; true; false; true; false; true|], atLimit.ActiveMask)
    Assert.Equal<bool>(selected.ActiveMask, (sorterModel.createWithMinPathCount source 25<stagePathCount>).ActiveMask)
    Assert.All((sorterModel.createWithMinPathCount source 0<stagePathCount>).ActiveMask, fun flag -> Assert.True(flag))
    for invalid in [-1; 33] do
        Assert.Throws<ArgumentException>(fun () -> sorterModel.createWithMinPathCount source (UMX.tag invalid) |> ignore) |> ignore

[<Fact>]
let ``The first suffix stage can meet the threshold exactly or leave only the fixed prefix`` () =
    let prefix = [|ce.create 0 1|]
    let suffix = [|ce.create 0 2; ce.create 1 3|]
    let source = msce.create (UMX.tag (Guid.NewGuid())) 4<channelCount> prefix (Array.map Ce.toIndex suffix) |> sorterEncodingModel.Msce
    let accepted = sorterModel.createWithMinPathCount source 12<stagePathCount>
    Assert.Equal<bool>([|true; true|], accepted.ActiveMask)
    Assert.Equal<ce>(Array.append prefix suffix, (accepted.MakeSorter None).Ces)
    let rejected = sorterModel.createWithMinPathCount source 13<stagePathCount>
    Assert.Equal<bool>([|false; false|], rejected.ActiveMask)
    Assert.Equal<ce>(prefix, (rejected.MakeSorter None).Ces)

[<Fact>]
let ``Path filtering and the diagram use the final prefix stage in source order`` () =
    // Moving (2,3) back to the first stage would make the final prefix stage incomplete.
    let prefix = [|ce.create 0 1; ce.create 0 1; ce.create 2 3|]
    let suffix = [|ce.create 0 2; ce.create 1 3|]
    let source = msce.create (UMX.tag (Guid.NewGuid())) 4<channelCount> prefix (Array.map Ce.toIndex suffix) |> sorterEncodingModel.Msce
    let selected = sorterModel.createWithMaxPaths source
    Assert.Equal<bool>([|true; true|], selected.ActiveMask)
    let stages = (RandomNetwork.toStages source).Stages
    Assert.Equal<ce>(prefix.[1..], stages.[1].Ces)
    Assert.Equal<ce>(suffix, stages.[2].Ces)

[<Fact>]
let ``Max paths activates complete MSCE groups in source order and skips partial groups`` () =
    let a = [|ce.create 2 3; ce.create 0 1|]
    let b = [|ce.create 1 2; ce.create 0 3|]
    let partial = [|ce.create 0 2|]
    let codes = Array.concat [a; partial; b; b; a; partial] |> Array.map Ce.toIndex
    let source = msce.create (UMX.tag (Guid.NewGuid())) 4<channelCount> a codes |> sorterEncodingModel.Msce
    let selected = sorterModel.createWithMaxPaths source
    let expected = [|false; false; false; true; true; false; false; true; true; false|]
    Assert.Equal<bool>(expected, selected.ActiveMask)
    Assert.Equal<ce>(Array.concat [a; b; a], (selected.MakeSorter None).Ces)
    let restored = selected |> roundTrip
    Assert.Equal<bool>(expected, restored.ActiveMask)
    Assert.Equal<ce>(Array.append a (Array.take 1 b), (restored.MakeSorter (Some 1<ceLength>)).Ces)

[<Fact>]
let ``Without a prefix Max paths keeps a partial first MSCE stage even when no later stage qualifies`` () =
    let ces = [|ce.create 0 1; ce.create 0 2; ce.create 1 3; ce.create 1 2; ce.create 0 3|]
    let source = msce.create (UMX.tag (Guid.NewGuid())) 4<channelCount> [||] (Array.map Ce.toIndex ces) |> sorterEncodingModel.Msce
    let selected = sorterModel.createWithMaxPaths source
    Assert.Equal<bool>([|true; false; false; false; false|], selected.ActiveMask)
    Assert.Equal<ce>([|ces.[0]|], (selected.MakeSorter None).Ces)

[<Theory>]
[<InlineData("mssi", 5)>]
[<InlineData("msrs", 8)>]
[<InlineData("msuf4", 16)>]
[<InlineData("msuf4", 32)>]
[<InlineData("msuf6", 12)>]
[<InlineData("msuf_k", 20)>]
let ``Max paths keeps the earliest eligible native stages`` kind width =
    let source = RandomNetwork.generateModel kind width 32 (Guid.Parse "0cbc035e-d491-48c8-a8ca-75468b3f2f01")
    let stages = (SorterEncodingModel.makeSorter None source).Ces |> Array.chunkBySize (width / 2)
    let selected = sorterModel.createWithMaxPaths source
    let mask = selected.ActiveMask
    Assert.Equal(stages.Length, mask.Length)
    Assert.True(mask.[0])
    let channels = width * 1<channelCount>
    let maximum = Stage.getMaxPairPathCount channels
    let mutable previous = stage.create stages.[0] channels
    for i in 1 .. stages.Length - 1 do
        let candidate = stage.create stages.[i] channels
        Assert.Equal(Stage.getPathCount previous candidate = maximum, mask.[i])
        if mask.[i] then previous <- candidate
    let expected = Array.zip mask stages |> Array.filter fst |> Array.collect snd
    Assert.Equal<ce>(expected, (selected.MakeSorter None).Ces)

[<Theory>]
[<InlineData("Msce", 1)>]
[<InlineData("Mssi", 2)>]
[<InlineData("Msrs", 2)>]
[<InlineData("Msuf4", 2)>]
[<InlineData("Msuf6", 3)>]
let ``Boolean entries filter before expansion and truncation and survive serialization`` kind blockSize =
    let source = model kind
    let blocks = (SorterEncodingModel.makeSorter None source).Ces |> Array.chunkBySize blockSize
    for mask in [ [|true; false; true|]; [|false; true; false|]; [|false; false; false|]; [|true; true; true|] ] do
        let paired = sorterModel.independent source mask
        let expected = blocks |> Array.indexed |> Array.filter (fun (i, _) -> mask.[i]) |> Array.collect snd
        for current in [paired; roundTrip paired] do
            Assert.Equal<bool>(mask, current.ActiveMask)
            Assert.Equal(SorterEncodingModel.getId source, SorterModel.getId current)
            Assert.Equal(SorterEncodingModel.getChannelCount source, SorterModel.getChannelCount current)
            Assert.Equal(expected.Length, int (SorterModel.getCeLength current))
            let active = mask |> Array.filter id |> Array.length
            let stages = if kind = "Msce" then 2 * active / 4 else active
            Assert.Equal(stages, int (SorterModel.getStageLength current))
            for limit in [None; Some 0<ceLength>; Some 1<ceLength>; Some 100<ceLength>] do
                let ces = match limit with None -> expected | Some n -> Array.truncate (int n) expected
                Assert.Equal<ce>(ces, (SorterModel.makeSorter current limit).Ces)
            Assert.Throws<ArgumentException>(fun () -> SorterModel.requireAllActive current |> ignore) |> ignore
            Assert.Equal(activationKind.IndependentBoolean, current.Kind.Activation)
    let tag = SorterModelKind.create (SorterEncoding.fromString kind) activationKind.IndependentBoolean
    Assert.Equal(kind + "/IndependentBoolean", SorterModelKind.toString tag)
    Assert.Equal(tag, SorterModelKind.fromString (SorterModelKind.toString tag))

[<Fact>]
let ``Boolean activators are validated and defensively copied including decoded data`` () =
    let source = model "Msrs"
    let mask = [|true; false; true|]
    let paired = sorterModel.independent source mask
    mask.[0] <- false
    paired.ActiveMask.[1] <- true
    Assert.Equal<bool>([|true; false; true|], paired.ActiveMask)
    for invalid in [null; [||]; [|true; false|]; [|true; true; false; false|]] do
        Assert.ThrowsAny<ArgumentException>(fun () -> sorterModel.independent source invalid |> ignore) |> ignore
        let dto = { SimpleSorterModelSDto.fromDomain paired with Activators = invalid }
        let bytes = MessagePackSerializer.Serialize(sorterModelDto.SimpleS dto, options)
        let decoded = MessagePackSerializer.Deserialize<sorterModelDto>(bytes, options)
        let error = Assert.ThrowsAny<ArgumentException>(fun () -> SorterModelDto.toDomain decoded |> ignore)
        Assert.Equal("activators", error.ParamName)
    Assert.Throws<ArgumentNullException>(fun () -> sorterModel.independent Unchecked.defaultof<_> [||] |> ignore) |> ignore
    let invalidEntry = msce.create (UMX.tag (Guid.NewGuid())) 4<channelCount> [||] [|-1; 1|] |> sorterEncodingModel.Msce
    Assert.Equal<ce>([|Ce.fromIndex 1|], (sorterModel.independent invalidEntry [|false; true|]).MakeSorter(None).Ces)

[<Theory>]
[<InlineData("Msce")>]
[<InlineData("Mssi")>]
[<InlineData("Msrs")>]
[<InlineData("Msuf4")>]
[<InlineData("Msuf6")>]
let ``Boolean generation and mutation replay through MessagePack`` kind =
    let width = if kind = "Msuf6" then 12 else 16
    let underlying = SorterEncodingGen.makeUniform rngFactory.LcgFactory (UMX.tag width) [||] 5<stageLength>
                        (SorterEncoding.fromString kind) (UMX.tag true)
    let gen = sorterModelGen.independent underlying 0.5
    let genBytes = MessagePackSerializer.Serialize(SorterModelGenDto.fromDomain gen, options)
    let decodedGen = MessagePackSerializer.Deserialize<sorterModelGenDto>(genBytes, options) |> SorterModelGenDto.toDomain
    Assert.Equal(SorterModelGen.getId gen, SorterModelGen.getId decodedGen)
    let models = SorterModelGen.makeSorterModelsFromIndexSpan 3<sorterCount> 32<sorterCount> gen
    let ids = models |> Array.map SorterModel.getId
    let fromIds = SorterModelGen.makeSorterModelsFromIds ids decodedGen
    let mutable observed = Set.empty
    for parent, replay in Array.zip models fromIds do
        observed <- Set.union observed (Set.ofArray parent.ActiveMask)
        Assert.Equal(SorterEncodingModel.getLength parent.Encoding, parent.ActiveMask.Length)
        Assert.Equal<bool>(parent.ActiveMask, replay.ActiveMask)
        for rate in [0.0; 0.35; 1.0] do
            let configured = sorterModelMutator.independent (mutator kind 1.0) rate
            let bytes = MessagePackSerializer.Serialize(SimpleSorterModelSMutatorDto.fromDomain configured, options)
            let restored = MessagePackSerializer.Deserialize<simpleSorterModelSMutatorDto>(bytes, options) |> SimpleSorterModelSMutatorDto.toDomain
            Assert.Equal(configured.Id, restored.Id)
            let child = SorterModelMutator.makeMutantSorterModelFromIndexAndMod configured parent (UMX.tag 2) (UMX.tag 7)
            let replay = SorterModelMutator.makeMutantSorterModelFromId restored parent (SorterModel.getId child)
            Assert.Equal<bool>(child.ActiveMask, replay.ActiveMask)
            let ordinary = SorterEncodingMutator.makeMutantSorterModelFromId configured.Encoding parent.Encoding (SorterModel.getId child)
            Assert.Equal<ce>((SorterEncodingModel.makeSorter None ordinary).Ces, (SorterEncodingModel.makeSorter None child.Encoding).Ces)
            if rate = 0.0 then Assert.Equal<bool>(parent.ActiveMask, child.ActiveMask)
            if rate = 1.0 then Assert.Equal<bool>(parent.ActiveMask |> Array.map not, child.ActiveMask)
            let parentMap = SorterModelMutator.makeMutantIdToParentIdMap configured [|parent|] 3 (UMX.tag 7)
            Assert.Equal(SorterModel.getId parent, parentMap.[SorterModel.getId child])
    Assert.Equal<Set<bool>>(set [false; true], observed)
    let setId = UMX.tag (Guid.NewGuid())
    let generated = SorterModelGen.makeSorterModelSetFromIndexSpan setId 3<sorterCount> 32<sorterCount> gen
    let bytes = MessagePackSerializer.Serialize(SorterModelSetDto.fromDomain generated, options)
    let decoded = MessagePackSerializer.Deserialize<sorterModelSetDto>(bytes, options) |> SorterModelSetDto.toDomain
    Assert.Equal(32, decoded.Count)
    Assert.Equal(SorterModelGen.getCeLength gen, decoded.RawCeLength)
    Assert.Equal(32, (SorterModelSet.makeSorterSet (UMX.tag (Guid.NewGuid())) None decoded).Sorters.Length)

[<Theory>]
[<InlineData(0)>]
[<InlineData(60)>]
[<InlineData(64)>]
let ``Path threshold generation replays by index and id through MessagePack`` (count: int) =
    let underlying = SorterEncodingGen.makeUniform rngFactory.LcgFactory 16<channelCount> [|ce.create 0 1|]
                        20<stageLength> sorterEncoding.Msrs (UMX.tag true)
    let minimum = count * 1<stagePathCount>
    let selected = sorterModelGen.createWithMinPathCount underlying minimum
    let maximum = sorterModelGen.createWithMaxPaths underlying
    Assert.Equal((count = 64), selected.Id = maximum.Id)
    Assert.Equal(activationGenerator.PathThreshold minimum, selected.Activation)
    for probability in [0.0; 0.5; 1.0] do
        Assert.NotEqual((sorterModelGen.independent underlying probability).Id, selected.Id)
    let bytes = MessagePackSerializer.Serialize(SorterModelGenDto.fromDomain selected, options)
    let restored = MessagePackSerializer.Deserialize<sorterModelGenDto>(bytes, options) |> SorterModelGenDto.toDomain
    Assert.Equal(selected.Id, SorterModelGen.getId restored)
    let batch = SorterModelGen.makeSorterModelsFromIndexSpan 3<sorterCount> 5<sorterCount> restored
    let ids = batch |> Array.map SorterModel.getId
    let replay = SorterModelGen.makeSorterModelsFromIds ids selected
    for i, id in Array.indexed ids do
        let expected = sorterModel.createWithMinPathCount (SorterEncodingGen.makeSorterModelFromId id underlying) minimum
        Assert.Equal(selected.MakeSorterModelId (UMX.tag (3 + i)), id)
        for model in [batch.[i]; replay.[i]] do
            Assert.Equal(Some minimum, model.MinPathCount)
            Assert.Equal<bool>(expected.ActiveMask, model.ActiveMask)
            Assert.Equal<ce>((expected.MakeSorter None).Ces, (SorterModel.makeSorter model None).Ces)

type LegacySimpleSMutatorDto = { ModelMutator: sorterEncodingMutatorDto; ActivatorMutationRate: float }

[<Theory>]
[<InlineData(false)>]
[<InlineData(true)>]
let ``An inactive MSUF_K stage can mutate and become active under both MaxPaths contracts`` explicitThreshold =
    let source = RandomNetwork.generateModel "msuf_k" 20 36 (Guid.Parse "02b1ab2c-b80e-4bf2-9283-8604cb16fb21")
    let parent = sorterModel.createWithMaxPaths source
    let original = parent.ActiveMask
    let stages = (RandomNetwork.toStages source).Stages
    let underlying = mutator "MsufK" 1.
    let changes =
        if explicitThreshold then sorterModelMutator.createWithMinPathCount underlying 80<stagePathCount>
        else sorterModelMutator.inheritPaths underlying
    let child = changes.MakeSorterModelFromIndexAndMod parent (UMX.tag 0) (UMX.tag 1)
    let after = (RandomNetwork.toStages child.Encoding).Stages
    let mask = child.ActiveMask
    let reactivated =
        [|1 .. mask.Length - 1|]
        |> Array.filter (fun i -> not original[i] && mask[i] && stages[i].Ces <> after[i].Ces)
    Assert.NotEmpty(reactivated)
    for i in reactivated do
        let previous = Array.findIndexBack id mask[..i-1]
        Assert.Equal(80<stagePathCount>, Stage.getPathCount after[previous] after[i])
    Assert.Equal<bool>(original, parent.ActiveMask)

[<Fact>]
let ``A mutant threshold overrides only new stages and replays after serialization`` () =
    let source = RandomNetwork.generateModel "msuf_k" 20 24 (Guid.Parse "02b1ab2c-b80e-4bf2-9283-8604cb16fb21")
    let parent = sorterModel.createWithMaxPaths source
    let original = parent.ActiveMask
    let underlying = mutator "MsufK" 0.
    let legacy = { ModelMutator = SorterEncodingMutatorDto.fromDomain underlying; ActivatorMutationRate = 0.0 }
    let restore bytes = MessagePackSerializer.Deserialize<simpleSorterModelSMutatorDto>(ReadOnlyMemory<byte>(bytes), options)
                        |> SimpleSorterModelSMutatorDto.forParent parent
    let inherited = restore (MessagePackSerializer.Serialize(legacy, options))
    let configured = sorterModelMutator.createWithMinPathCount underlying 0<stagePathCount>
    let restored = restore (MessagePackSerializer.Serialize(SimpleSorterModelSMutatorDto.fromDomain configured, options))
    let mutate (m: sorterModelMutator) = m.MakeSorterModelFromIndexAndMod parent (UMX.tag 0) (UMX.tag 1)
    Assert.Equal(Some 80<stagePathCount>, (mutate inherited).MinPathCount)
    Assert.Equal(configured.Id, restored.Id)
    Assert.NotEqual(configured.Id, (sorterModelMutator.createWithMinPathCount underlying 76<stagePathCount>).Id)
    let child = mutate restored
    Assert.Equal(Some 0<stagePathCount>, child.MinPathCount)
    Assert.All(child.ActiveMask, fun active -> Assert.True(active))
    Assert.Equal(Some 80<stagePathCount>, parent.MinPathCount)
    Assert.Equal<bool>(original, parent.ActiveMask)
    let childId = SorterModel.getId child
    Assert.NotEqual(SorterModel.getId (mutate inherited), childId)
    Assert.Equal(child, configured.MakeSorterModelFromId parent childId)
    let map = SorterModelMutator.makeMutantIdToParentIdMap restored [|parent|] 1 (UMX.tag 1)
    Assert.Equal(SorterModel.getId parent, map[childId])

[<Theory>]
[<InlineData("Msce", 8, 16)>]
[<InlineData("Mssi", 9, 29)>]
[<InlineData("Msrs", 16, 60)>]
[<InlineData("Msuf4", 16, 64)>]
[<InlineData("Msuf6", 12, 44)>]
[<InlineData("MsufK", 20, 76)>]
let ``Descendants recompute threshold activators after mutation after save and reload with inherited or explicit thresholds`` (kind: string) width count =
    let algorithm = if kind = "MsufK" then "msuf_k" else kind.ToLowerInvariant()
    let source = RandomNetwork.generateModel algorithm width 36 (Guid.Parse "02b1ab2c-b80e-4bf2-9283-8604cb16fb21")
    let minimum = count * 1<stagePathCount>
    let underlying = mutator kind 1.
    let inherited = sorterModelMutator.inheritPaths underlying
    let explicit = sorterModelMutator.createWithMinPathCount underlying minimum
    let mutable parent = sorterModel.createWithMinPathCount source minimum
    for index in 0 .. 3 do
        let restored = roundTrip parent
        let child mutator = SorterModelMutator.makeMutantSorterModelFromIndexAndMod mutator restored (UMX.tag index) (UMX.tag 2)
        let mutated = child inherited
        let id = SorterModel.getId mutated
        Assert.Equal(id, SorterModel.getId (child explicit))
        let idMap = SorterModelMutator.makeMutantIdToParentIdMap inherited [|parent|] 4 (UMX.tag 2)
        Assert.Equal(SorterModel.getId parent, idMap.[id])
        let changed = SorterEncodingMutator.makeMutantSorterModelFromId underlying parent.Encoding id
        let expected = sorterModel.createWithMinPathCount changed minimum
        let replay = SorterModelMutator.makeMutantSorterModelFromId explicit parent id
        for model in [mutated; child explicit; replay; roundTrip mutated] do
            Assert.Equal(Some minimum, model.MinPathCount)
            Assert.Equal<bool>(expected.ActiveMask, model.ActiveMask)
            Assert.Equal<ce>((expected.MakeSorter None).Ces, (model.MakeSorter None).Ces)
        parent <- mutated

[<Fact>]
let ``MSCE regroups after insertions and deletions before calculating activators`` () =
    let parent = sorterModel.createWithMinPathCount (model "Msce") 8<stagePathCount>
    for insert, delete in [1., 0.; 0., 1.] do
        let changes = msceRandMutate.create rngFactory.LcgFactory (indelRates.create (0., insert, delete)) (UMX.tag true) mutatorVariant.V1
                      |> SmmMsceRandMutate
        let child = (sorterModelMutator.inheritPaths changes).MakeSorterModelFromIndexAndMod parent (UMX.tag 0) (UMX.tag 2)
        // Indels shift the CE sequence and preserve its length by truncating or padding it.
        let expected = SorterEncodingMutator.makeMutantSorterModelFromId changes parent.Encoding (SorterModel.getId child)
        Assert.Equal(expected, child.Encoding)
        Assert.True(child.ActiveMask.[0])
        Assert.Equal<bool>((sorterModel.createWithMinPathCount expected 8<stagePathCount>).ActiveMask, child.ActiveMask)

type LegacySimpleSDto = { Model: sorterEncodingModelDto; Activators: bool[] }
type LegacyMaxPathsGenDto = { ModelGen: sorterEncodingGenDto; ActivationProbability: float; UseMaxPaths: bool }
type LegacySimpleSGenDto = { ModelGen: sorterEncodingGenDto; ActivationProbability: float }

[<Fact>]
let ``Legacy SimpleS masks stay independent and legacy MaxPaths generators use the exact maximum`` () =
    let dto = { Model = SorterEncodingModelDto.fromDomain (model "Msrs"); Activators = [|true; true; false|] }
    let bytes = MessagePackSerializer.Serialize(dto, options)
    let restored = MessagePackSerializer.Deserialize<simpleSorterModelSDto>(bytes, options) |> SimpleSorterModelSDto.toDomain
    Assert.True(restored.MinPathCount.IsNone)
    Assert.Equal<bool>(dto.Activators, restored.ActiveMask)
    let underlying = SorterEncodingGen.makeUniform rngFactory.LcgFactory 8<channelCount> [||]
                        20<stageLength> sorterEncoding.Msrs (UMX.tag true)
    let legacy = { ModelGen = SorterEncodingGenDto.fromDomain underlying; ActivationProbability = 0.; UseMaxPaths = true }
    let bytes = MessagePackSerializer.Serialize(legacy, options)
    let gen = MessagePackSerializer.Deserialize<simpleSorterModelSGenDto>(bytes, options) |> SimpleSorterModelSGenDto.toDomain
    Assert.Equal(activationGenerator.PathThreshold 32<stagePathCount>, gen.Activation)
    Assert.Equal((sorterModelGen.createWithMaxPaths underlying).Id, gen.Id)

[<Fact>]
let ``Existing SimpleS generators still load with their original probability and seeded activators`` () =
    let underlying = SorterEncodingGen.makeUniform rngFactory.LcgFactory 8<channelCount> [||]
                        20<stageLength> sorterEncoding.Msrs (UMX.tag true)
    let legacy = { ModelGen = SorterEncodingGenDto.fromDomain underlying; ActivationProbability = 0.35 }
    let bytes = MessagePackSerializer.Serialize(legacy, options)
    let restored = MessagePackSerializer.Deserialize<simpleSorterModelSGenDto>(bytes, options) |> SimpleSorterModelSGenDto.toDomain
    let original = sorterModelGen.independent underlying 0.35
    Assert.Equal(original.Id, restored.Id)
    Assert.Equal(activationGenerator.IndependentBoolean 0.35, restored.Activation)
    Assert.Equal(activationKind.IndependentBoolean, restored.Kind.Activation)
    let index = 7<sortingGenIndex>
    Assert.Equal<bool>((original.MakeSorterModelFromIndex index).ActiveMask, (restored.MakeSorterModelFromIndex index).ActiveMask)

[<Fact>]
let ``Probability endpoints and invalid settings are handled explicitly`` () =
    for factory in [rngFactory.LcgFactory; rngFactory.NetFactory; rngFactory.SmxFactory] do
        let underlying = SorterEncodingGen.makeUniform factory 4<channelCount> [||] 20<stageLength> sorterEncoding.Msrs (UMX.tag true)
        for probability in [0.0; 1.0] do
            let gen = sorterModelGen.independent underlying probability
            let paired = gen.MakeSorterModelFromIndex (UMX.tag 0)
            Assert.All(paired.ActiveMask, fun value -> Assert.Equal((probability = 1.0), value))
            let bytes = MessagePackSerializer.Serialize(SimpleSorterModelSGenDto.fromDomain gen, options)
            let restored = MessagePackSerializer.Deserialize<simpleSorterModelSGenDto>(bytes, options) |> SimpleSorterModelSGenDto.toDomain
            Assert.Equal(gen.Id, restored.Id)
            Assert.Equal<bool>(paired.ActiveMask, (restored.MakeSorterModelFromIndex (UMX.tag 0)).ActiveMask)
            let modelMutator = SorterEncodingMutator.getMsrsModelMutator factory (UMX.tag true)
                                   (UMX.tag 0.0) (UMX.tag 1.0) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V1
            for rate in [0.0; 1.0] do
                let child = (sorterModelMutator.independent modelMutator rate).MakeSorterModelFromIndexAndMod paired (UMX.tag 0) (UMX.tag 0)
                Assert.Equal<bool>((paired.ActiveMask |> Array.map (fun value -> if rate = 1.0 then not value else value)), child.ActiveMask)
        for invalid in [-0.1; 1.1; Double.NaN; Double.PositiveInfinity; Double.NegativeInfinity] do
            Assert.Throws<ArgumentException>(fun () -> sorterModelGen.independent underlying invalid |> ignore) |> ignore
            Assert.Throws<ArgumentException>(fun () -> sorterModelMutator.independent (mutator "Msrs" 0.0) invalid |> ignore) |> ignore
            let genDto = { ModelGen = SorterEncodingGenDto.fromDomain underlying; ActivationProbability = invalid; UseMaxPaths = false; MinPathCount = None }
            let bytes = MessagePackSerializer.Serialize(genDto, options)
            let decoded = MessagePackSerializer.Deserialize<simpleSorterModelSGenDto>(bytes, options)
            Assert.Throws<ArgumentException>(fun () -> SimpleSorterModelSGenDto.toDomain decoded |> ignore) |> ignore
            let mutDto = { ModelMutator = SorterEncodingMutatorDto.fromDomain (mutator "Msrs" 0.0); ActivatorMutationRate = invalid; MinPathCount = None }
            let bytes = MessagePackSerializer.Serialize(mutDto, options)
            let decoded = MessagePackSerializer.Deserialize<simpleSorterModelSMutatorDto>(bytes, options)
            Assert.Throws<ArgumentException>(fun () -> SimpleSorterModelSMutatorDto.toDomain decoded |> ignore) |> ignore
        Assert.NotEqual((sorterModelGen.independent underlying 0.25).Id, (sorterModelGen.independent underlying 0.75).Id)
        Assert.NotEqual(SorterEncodingGen.getId underlying, (sorterModelGen.independent underlying 0.5).Id)

[<Fact>]
let ``Boolean CE insertions and deletions retain alignment and insert inactive entries`` () =
    let parent = sorterModel.independent (model "Msce") [|true; false; true|]
    for insertion, deletion, expected in [1.0, 0.0, [|false; true; false|]; 0.0, 1.0, [|false; false; false|]] do
        let underlying = msceRandMutate.create rngFactory.LcgFactory (indelRates.create (0.0, insertion, deletion)) (UMX.tag true) mutatorVariant.V1 |> SmmMsceRandMutate
        let child = (sorterModelMutator.independent underlying 0.0).MakeSorterModelFromIndexAndMod parent (UMX.tag 0) (UMX.tag 0)
        Assert.Equal<bool>(expected, child.ActiveMask)
        Assert.Equal(SorterEncodingModel.getLength child.Encoding, child.ActiveMask.Length)
        if insertion = 1.0 then
            match child.Encoding, parent.Encoding with
            | sorterEncodingModel.Msce c, sorterEncodingModel.Msce p -> Assert.Equal(p.CeCodes.[0], c.CeCodes.[1])
            | _ -> failwith "Expected CE model"


[<Fact>]
let ``Ranked MSRS moves entire stages, preserves ties and truncates after reordering`` () =
    let encoding = model "Msrs"
    let stages = (RandomNetwork.toStages encoding).Stages |> Array.map _.Ces
    let ranks = [|UInt64.MaxValue; 0UL; 0UL|]
    let ranked = sorterModel.ranked encoding ranks
    let expected = Array.concat [stages[1]; stages[2]; stages[0]]
    Assert.Equal<ce>(expected, (ranked.MakeSorter None).Ces)
    Assert.Equal<ce>(expected[..2], (ranked.MakeSorter (Some 3<ceLength>)).Ces)
    let alternate = sorterModel.ranked encoding [|UInt64.MaxValue; 0UL; 1UL|]
    Assert.NotEqual(ranked.Id, alternate.Id)
    Assert.NotEqual(ranked.Id, (sorterModel.allActive encoding).Id)
    Assert.Equal<ce>(expected, (alternate.MakeSorter None).Ces)
    ranks[1] <- UInt64.MaxValue
    ranked.Ranking.Value.Ranker[2] <- 55UL
    Assert.Equal<uint64>([|UInt64.MaxValue; 0UL; 0UL|], ranked.Ranking.Value.Ranker)
    Assert.Throws<ArgumentException>(fun () -> sorterModel.ranked encoding [|0UL|] |> ignore) |> ignore
    Assert.Throws<ArgumentNullException>(fun () -> sorterModel.ranked encoding null |> ignore) |> ignore

[<Fact>]
let ``Ranking precedes path filtering, including with a fixed prefix`` () =
    let a = permSi.create [|1;0;3;2|]
    let b = permSi.create [|2;3;0;1|]
    let prefix = Ce.fromPermSi a
    let encoding = mssi.create (UMX.tag (Guid.NewGuid())) 4<channelCount> prefix [|a;b|] |> sorterEncodingModel.Mssi
    let ranks = [|9UL;1UL|]
    let natural = sorterModel.createWithMaxPaths encoding
    Assert.Equal<bool>([|false; true|], natural.ActiveMask)
    let ranked = sorterModel.withRanker natural ranks
    Assert.Equal<bool>([|true; true|], ranked.ActiveMask)
    Assert.Equal<ce>(Array.concat [prefix; Ce.fromPermSi b; prefix], (ranked.MakeSorter None).Ces)
    let fixedMask = sorterModel.createRanked encoding (sorterActivation.IndependentBoolean [|true;false|]) ranks
    Assert.Equal<ce>(Array.append prefix prefix, (fixedMask.MakeSorter None).Ces)
    Assert.Equal<ce>(prefix, (fixedMask.MakeSorter (Some 0<ceLength>)).Ces)

[<Fact>]
let ``Rank mutation freezes at zero, preserves CE alignment on insertion and rejects invalid rates`` () =
    let parent = sorterModel.createRanked (model "Msce") (sorterActivation.IndependentBoolean [|true;false;true|]) [|50UL;30UL;10UL|]
    let encoding = mutator "Msce" 0.0
    let freeze = sorterModelMutator.withRanker (sorterModelMutator.independent encoding 0.) 0.
    let child = freeze.MakeSorterModelFromIndexAndMod parent (UMX.tag 2) (UMX.tag 3)
    Assert.Equal<uint64>(parent.Ranking.Value.Ranker, child.Ranking.Value.Ranker)
    Assert.Equal<ce>([|Ce.fromIndex 2;Ce.fromIndex 0|], (child.MakeSorter None).Ces)
    Assert.Equal<uint64>([|0UL; UInt64.MaxValue / 2UL; UInt64.MaxValue|], rankedSorterModel.initialRanks 3)
    let insert = msceRandMutate.create rngFactory.LcgFactory (indelRates.create (0., 1., 0.)) (UMX.tag true) mutatorVariant.V1 |> SmmMsceRandMutate
    let change = sorterModelMutator.withRanker (sorterModelMutator.independent insert 0.) 0.
    let shifted = change.MakeSorterModelFromIndexAndMod parent (UMX.tag 2) (UMX.tag 3)
    Assert.Equal(50UL, shifted.Ranking.Value.Ranker[1])
    Assert.Equal<bool>([|false;true;false|], shifted.ActiveMask)
    for invalid in [-0.001;1.01;Double.NaN;Double.PositiveInfinity] do
        Assert.Throws<ArgumentException>(fun () -> sorterModelMutator.ranked encoding invalid |> ignore) |> ignore
