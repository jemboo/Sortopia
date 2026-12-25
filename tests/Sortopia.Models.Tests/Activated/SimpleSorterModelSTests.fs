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
    | "Msce" -> msce.create id 4<channelCount> [||] [|0; 1; 2|] |> simpleSorterModel.Msce
    | "Mssi" -> mssi.create id 4<channelCount> [||] ([|[|1; 0; 3; 2|]; [|2; 3; 0; 1|]; [|3; 2; 1; 0|]|] |> Array.map permSi.create) |> simpleSorterModel.Mssi
    | "Msrs" -> msrs.create id 4<channelCount> [||] ([|[|1; 0; 3; 2|]; [|2; 3; 0; 1|]; [|3; 2; 1; 0|]|] |> Array.map permRs.create) |> simpleSorterModel.Msrs
    | "Msuf4" -> msuf4.create id 4<channelCount> [||] ([|twoOrbitPairType.Ortho; twoOrbitPairType.Para; twoOrbitPairType.SelfRefl|] |> Array.map (fun seed -> twoOrbitUf4.create seed [||])) |> simpleSorterModel.Msuf4
    | "Msuf6" -> msuf6.create id 6<channelCount> [||] ([|twoOrbitTripleType.Ortho1; twoOrbitTripleType.Ortho2; twoOrbitTripleType.SelfRefl|] |> Array.map (fun seed -> twoOrbitUf6.create seed [||])) |> simpleSorterModel.Msuf6
    | _ -> failwith "Unknown test model"

let private mutator kind (rate: float) =
    let rng = rngFactory.LcgFactory
    let r = UMX.tag rate
    match kind with
    | "Msce" -> msceRandMutate.create rng (indelRates.create (rate, 0.0, 0.0)) (UMX.tag true) mutatorVariant.V1 |> SmmMsceRandMutate
    | "Mssi" -> SimpleSorterModelMutator.getMssiModelMutator rng (UMX.tag true) r (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V1
    | "Msrs" -> SimpleSorterModelMutator.getMsrsModelMutator rng (UMX.tag true) r (UMX.tag 1.0) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V1
    | "Msuf4" -> SimpleSorterModelMutator.getMsuf4ModelMutator 16<channelCount> rng (UMX.tag true) (UMX.tag rate) r (UMX.tag 1.0) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V2
    | "Msuf6" -> SimpleSorterModelMutator.getMsuf6ModelMutator 12<channelCount> rng (UMX.tag true) (UMX.tag rate) r (UMX.tag 1.0) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V1
    | "MsufK" -> SimpleSorterModelMutator.getMsufKModelMutator rng (UMX.tag rate) r
                    (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) mutatorVariant.V2
    | _ -> failwith "Unknown test mutator"

let private options =
    MessagePackSerializerOptions.Standard.WithResolver(
        CompositeResolver.Create(FSharpResolver.Instance, ContractlessStandardResolver.Instance))

let private roundTrip source =
    let bytes = MessagePackSerializer.Serialize(SorterModelDto.fromDomain source, options)
    MessagePackSerializer.Deserialize<sorterModelDto>(bytes, options) |> SorterModelDto.toDomain

[<Fact>]
let ``Max paths starts at the last prefix stage and skips any number of rejected stages`` () =
    let a = permSi.create [|1; 0; 3; 2; 5; 4; 7; 6|]
    let b = permSi.create [|1; 0; 3; 2; 6; 7; 4; 5|]
    let c = permSi.create [|2; 3; 0; 1; 6; 7; 4; 5|]
    // B shares pairs with both A and C. A and C have no pair in common.
    let prefix = Array.append (Ce.fromPermSi c) (Ce.fromPermSi a)
    let source = mssi.create (UMX.tag (Guid.NewGuid())) 8<channelCount> prefix [|a; b; b; c; c; a|] |> simpleSorterModel.Mssi
    let selected = simpleSorterModelS.createWithMaxPaths source
    Assert.Same(source, selected.Model)
    Assert.Equal<bool>([|false; false; false; true; false; true|], selected.Activators)
    let expected = Array.concat [prefix; Ce.fromPermSi c; Ce.fromPermSi a]
    Assert.Equal<ce>(expected, (selected.MakeSorter None).Ces)
    // Two repeated comparators reduce 32 reachable pairs to 24.
    let atLimit = simpleSorterModelS.createWithMinPathCount source 24<stagePathCount>
    Assert.Equal<bool>([|false; true; false; true; false; true|], atLimit.Activators)
    Assert.Equal<bool>(selected.Activators, (simpleSorterModelS.createWithMinPathCount source 25<stagePathCount>).Activators)
    Assert.All((simpleSorterModelS.createWithMinPathCount source 0<stagePathCount>).Activators, fun flag -> Assert.True(flag))
    for invalid in [-1; 33] do
        Assert.Throws<ArgumentException>(fun () -> simpleSorterModelS.createWithMinPathCount source (UMX.tag invalid) |> ignore) |> ignore

[<Fact>]
let ``The first suffix stage can meet the threshold exactly or leave only the fixed prefix`` () =
    let prefix = [|ce.create 0 1|]
    let suffix = [|ce.create 0 2; ce.create 1 3|]
    let source = msce.create (UMX.tag (Guid.NewGuid())) 4<channelCount> prefix (Array.map Ce.toIndex suffix) |> simpleSorterModel.Msce
    let accepted = simpleSorterModelS.createWithMinPathCount source 12<stagePathCount>
    Assert.Equal<bool>([|true; true|], accepted.Activators)
    Assert.Equal<ce>(Array.append prefix suffix, (accepted.MakeSorter None).Ces)
    let rejected = simpleSorterModelS.createWithMinPathCount source 13<stagePathCount>
    Assert.Equal<bool>([|false; false|], rejected.Activators)
    Assert.Equal<ce>(prefix, (rejected.MakeSorter None).Ces)

[<Fact>]
let ``Path filtering and the diagram use the final prefix stage in source order`` () =
    // Moving (2,3) back to the first stage would make the final prefix stage incomplete.
    let prefix = [|ce.create 0 1; ce.create 0 1; ce.create 2 3|]
    let suffix = [|ce.create 0 2; ce.create 1 3|]
    let source = msce.create (UMX.tag (Guid.NewGuid())) 4<channelCount> prefix (Array.map Ce.toIndex suffix) |> simpleSorterModel.Msce
    let selected = simpleSorterModelS.createWithMaxPaths source
    Assert.Equal<bool>([|true; true|], selected.Activators)
    let stages = (RandomNetwork.toStages source).Stages
    Assert.Equal<ce>(prefix.[1..], stages.[1].Ces)
    Assert.Equal<ce>(suffix, stages.[2].Ces)

[<Fact>]
let ``Max paths activates complete MSCE groups in source order and skips partial groups`` () =
    let a = [|ce.create 2 3; ce.create 0 1|]
    let b = [|ce.create 1 2; ce.create 0 3|]
    let partial = [|ce.create 0 2|]
    let codes = Array.concat [a; partial; b; b; a; partial] |> Array.map Ce.toIndex
    let source = msce.create (UMX.tag (Guid.NewGuid())) 4<channelCount> a codes |> simpleSorterModel.Msce
    let selected = simpleSorterModelS.createWithMaxPaths source
    let expected = [|false; false; false; true; true; false; false; true; true; false|]
    Assert.Equal<bool>(expected, selected.Activators)
    Assert.Equal<ce>(Array.concat [a; b; a], (selected.MakeSorter None).Ces)
    let restored = sorterModel.SimpleS selected |> roundTrip |> SorterModel.asSimpleSorterModelS
    Assert.Equal<bool>(expected, restored.Activators)
    Assert.Equal<ce>(Array.append a (Array.take 1 b), (restored.MakeSorter (Some 1<ceLength>)).Ces)

[<Fact>]
let ``Without a prefix Max paths keeps a partial first MSCE stage even when no later stage qualifies`` () =
    let ces = [|ce.create 0 1; ce.create 0 2; ce.create 1 3; ce.create 1 2; ce.create 0 3|]
    let source = msce.create (UMX.tag (Guid.NewGuid())) 4<channelCount> [||] (Array.map Ce.toIndex ces) |> simpleSorterModel.Msce
    let selected = simpleSorterModelS.createWithMaxPaths source
    Assert.Equal<bool>([|true; false; false; false; false|], selected.Activators)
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
    let stages = (SimpleSorterModel.makeSorter None source).Ces |> Array.chunkBySize (width / 2)
    let selected = simpleSorterModelS.createWithMaxPaths source
    let mask = selected.Activators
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
    let blocks = (SimpleSorterModel.makeSorter None source).Ces |> Array.chunkBySize blockSize
    for mask in [ [|true; false; true|]; [|false; true; false|]; [|false; false; false|]; [|true; true; true|] ] do
        let paired = simpleSorterModelS.create source mask
        let wrapped = sorterModel.SimpleS paired
        let expected = blocks |> Array.indexed |> Array.filter (fun (i, _) -> mask.[i]) |> Array.collect snd
        for current in [wrapped; roundTrip wrapped] do
            Assert.Equal<bool>(mask, (SorterModel.asSimpleSorterModelS current).Activators)
            Assert.Equal(SimpleSorterModel.getId source, SorterModel.getId current)
            Assert.Equal(SimpleSorterModel.getChannelCount source, SorterModel.getChannelCount current)
            Assert.Equal(expected.Length, int (SorterModel.getCeLength current))
            let active = mask |> Array.filter id |> Array.length
            let stages = if kind = "Msce" then 2 * active / 4 else active
            Assert.Equal(stages, int (SorterModel.getStageLength current))
            for limit in [None; Some 0<ceLength>; Some 1<ceLength>; Some 100<ceLength>] do
                let ces = match limit with None -> expected | Some n -> Array.truncate (int n) expected
                Assert.Equal<ce>(ces, (SorterModel.makeSorter current limit).Ces)
            Assert.Throws<ArgumentException>(fun () -> SorterModel.asSimpleSorterModel current |> ignore) |> ignore
            Assert.Throws<ArgumentException>(fun () -> SorterModel.asSimpleSorterModelR current |> ignore) |> ignore
    let tag = sorterModelType.SimpleS (SimpleSorterModelType.fromString kind)
    Assert.Equal(kind + "S", SorterModelType.toString tag)
    Assert.Equal(tag, SorterModelType.fromString (kind + "S"))

[<Fact>]
let ``Boolean activators are validated and defensively copied including decoded data`` () =
    let source = model "Msrs"
    let mask = [|true; false; true|]
    let paired = simpleSorterModelS.create source mask
    mask.[0] <- false
    paired.Activators.[1] <- true
    Assert.Equal<bool>([|true; false; true|], paired.Activators)
    for invalid in [null; [||]; [|true; false|]; [|true; true; false; false|]] do
        Assert.ThrowsAny<ArgumentException>(fun () -> simpleSorterModelS.create source invalid |> ignore) |> ignore
        let dto = { SimpleSorterModelSDto.fromDomain paired with Activators = invalid }
        let bytes = MessagePackSerializer.Serialize(sorterModelDto.SimpleS dto, options)
        let decoded = MessagePackSerializer.Deserialize<sorterModelDto>(bytes, options)
        Assert.Throws<Exception>(fun () -> SorterModelDto.toDomain decoded |> ignore) |> ignore
    Assert.Throws<ArgumentNullException>(fun () -> simpleSorterModelS.create Unchecked.defaultof<_> [||] |> ignore) |> ignore
    let invalidEntry = msce.create (UMX.tag (Guid.NewGuid())) 4<channelCount> [||] [|-1; 1|] |> simpleSorterModel.Msce
    Assert.Equal<ce>([|Ce.fromIndex 1|], (simpleSorterModelS.create invalidEntry [|false; true|]).MakeSorter(None).Ces)

[<Theory>]
[<InlineData("Msce")>]
[<InlineData("Mssi")>]
[<InlineData("Msrs")>]
[<InlineData("Msuf4")>]
[<InlineData("Msuf6")>]
let ``Boolean generation and mutation replay through unions and MessagePack`` kind =
    let width = if kind = "Msuf6" then 12 else 16
    let underlying = SimpleSorterModelGen.makeUniform rngFactory.LcgFactory (UMX.tag width) [||] 5<stageLength>
                        (SimpleSorterModelType.fromString kind) (UMX.tag true)
    let gen = simpleSorterModelSGen.create underlying 0.5 |> sorterModelGen.SimpleS
    let genBytes = MessagePackSerializer.Serialize(SorterModelGenDto.fromDomain gen, options)
    let decodedGen = MessagePackSerializer.Deserialize<sorterModelGenDto>(genBytes, options) |> SorterModelGenDto.toDomain
    Assert.Equal(SorterModelGen.getId gen, SorterModelGen.getId decodedGen)
    let models = SorterModelGen.makeSorterModelsFromIndexSpan 3<sorterCount> 32<sorterCount> gen
    let ids = models |> Array.map SorterModel.getId
    let fromIds = SorterModelGen.makeSorterModelsFromIds ids decodedGen
    let mutable observed = Set.empty
    for parent, replay in Array.zip models fromIds do
        let paired = SorterModel.asSimpleSorterModelS parent
        observed <- Set.union observed (Set.ofArray paired.Activators)
        Assert.Equal(SimpleSorterModel.getLength paired.Model, paired.Activators.Length)
        Assert.Equal<bool>(paired.Activators, (SorterModel.asSimpleSorterModelS replay).Activators)
        for rate in [0.0; 0.35; 1.0] do
            let configured = simpleSorterModelSMutator.create (mutator kind 1.0) rate
            let bytes = MessagePackSerializer.Serialize(SimpleSorterModelSMutatorDto.fromDomain configured, options)
            let restored = MessagePackSerializer.Deserialize<simpleSorterModelSMutatorDto>(bytes, options) |> SimpleSorterModelSMutatorDto.toDomain
            Assert.Equal(configured.Id, restored.Id)
            let wrapped = sorterModelMutator.SimpleS configured
            let child = SorterModelMutator.makeMutantSorterModelFromIndexAndMod wrapped parent (UMX.tag 2) (UMX.tag 7)
            let actual = SorterModel.asSimpleSorterModelS child
            let replay = SorterModelMutator.makeMutantSorterModelFromId (sorterModelMutator.SimpleS restored) parent (SorterModel.getId child)
            Assert.Equal<bool>(actual.Activators, (SorterModel.asSimpleSorterModelS replay).Activators)
            let ordinary = SimpleSorterModelMutator.makeMutantSorterModelFromId configured.ModelMutator paired.Model (SorterModel.getId child)
            Assert.Equal<ce>((SimpleSorterModel.makeSorter None ordinary).Ces, (SimpleSorterModel.makeSorter None actual.Model).Ces)
            if rate = 0.0 then Assert.Equal<bool>(paired.Activators, actual.Activators)
            if rate = 1.0 then Assert.Equal<bool>(paired.Activators |> Array.map not, actual.Activators)
            let parentMap = SorterModelMutator.makeMutantIdToParentIdMap wrapped [|parent|] 3 (UMX.tag 7)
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
    let underlying = SimpleSorterModelGen.makeUniform rngFactory.LcgFactory 16<channelCount> [|ce.create 0 1|]
                        20<stageLength> simpleSorterModelType.Msrs (UMX.tag true)
    let minimum = count * 1<stagePathCount>
    let selected = simpleSorterModelSGen.createWithMinPathCount underlying minimum
    let maximum = simpleSorterModelSGen.createWithMaxPaths underlying
    Assert.Equal((count = 64), selected.Id = maximum.Id)
    Assert.Equal(simpleSActivation.MaxPaths minimum, selected.Activation)
    for probability in [0.0; 0.5; 1.0] do
        Assert.NotEqual((simpleSorterModelSGen.create underlying probability).Id, selected.Id)
    let gen = sorterModelGen.SimpleS selected
    let bytes = MessagePackSerializer.Serialize(SorterModelGenDto.fromDomain gen, options)
    let restored = MessagePackSerializer.Deserialize<sorterModelGenDto>(bytes, options) |> SorterModelGenDto.toDomain
    Assert.Equal(selected.Id, SorterModelGen.getId restored)
    let batch = SorterModelGen.makeSorterModelsFromIndexSpan 3<sorterCount> 5<sorterCount> restored
    let ids = batch |> Array.map SorterModel.getId
    let replay = SorterModelGen.makeSorterModelsFromIds ids gen
    for i, id in Array.indexed ids do
        let expected = simpleSorterModelS.createWithMinPathCount (SimpleSorterModelGen.makeSorterModelFromId id underlying) minimum
        Assert.Equal(selected.MakeSorterModelId (UMX.tag (3 + i)), id)
        for model in [batch.[i]; replay.[i]] do
            Assert.Equal(Some minimum, (SorterModel.asSimpleSorterModelS model).MinPathCount)
            Assert.Equal<bool>(expected.Activators, (SorterModel.asSimpleSorterModelS model).Activators)
            Assert.Equal<ce>((expected.MakeSorter None).Ces, (SorterModel.makeSorter model None).Ces)

type LegacySimpleSMutatorDto = { ModelMutator: simpleSorterModelMutateDto; ActivatorMutationRate: float }

[<Theory>]
[<InlineData(false)>]
[<InlineData(true)>]
let ``An inactive MSUF_K stage can mutate and become active under both MaxPaths contracts`` explicitThreshold =
    let source = RandomNetwork.generateModel "msuf_k" 20 36 (Guid.Parse "02b1ab2c-b80e-4bf2-9283-8604cb16fb21")
    let parent = simpleSorterModelS.createWithMaxPaths source
    let original = parent.Activators
    let stages = (RandomNetwork.toStages source).Stages
    let underlying = mutator "MsufK" 1.
    let changes =
        if explicitThreshold then simpleSorterModelSMutator.createWithMinPathCount underlying 80<stagePathCount>
        else simpleSorterModelSMutator.create underlying 0.
    let child = changes.MakeSorterModelFromIndexAndMod parent (UMX.tag 0) (UMX.tag 1)
    let after = (RandomNetwork.toStages child.Model).Stages
    let mask = child.Activators
    let reactivated =
        [|1 .. mask.Length - 1|]
        |> Array.filter (fun i -> not original[i] && mask[i] && stages[i].Ces <> after[i].Ces)
    Assert.NotEmpty(reactivated)
    for i in reactivated do
        let previous = Array.findIndexBack id mask[..i-1]
        Assert.Equal(80<stagePathCount>, Stage.getPathCount after[previous] after[i])
    Assert.Equal<bool>(original, parent.Activators)

[<Fact>]
let ``A mutant threshold overrides only new stages and replays after serialization`` () =
    let source = RandomNetwork.generateModel "msuf_k" 20 24 (Guid.Parse "02b1ab2c-b80e-4bf2-9283-8604cb16fb21")
    let parent = simpleSorterModelS.createWithMaxPaths source
    let original = parent.Activators
    let underlying = mutator "MsufK" 0.
    let legacy = { ModelMutator = SimpleSorterModelMutateDto.fromDomain underlying; ActivatorMutationRate = 0.0 }
    let restore bytes = MessagePackSerializer.Deserialize<simpleSorterModelSMutatorDto>(ReadOnlyMemory<byte>(bytes), options)
                        |> SimpleSorterModelSMutatorDto.toDomain
    let inherited = restore (MessagePackSerializer.Serialize(legacy, options))
    let configured = simpleSorterModelSMutator.createWithMinPathCount underlying 0<stagePathCount>
    let restored = restore (MessagePackSerializer.Serialize(SimpleSorterModelSMutatorDto.fromDomain configured, options))
    let mutate (m: simpleSorterModelSMutator) = m.MakeSorterModelFromIndexAndMod parent (UMX.tag 0) (UMX.tag 1)
    Assert.Equal(Some 80<stagePathCount>, (mutate inherited).MinPathCount)
    Assert.Equal(configured.Id, restored.Id)
    Assert.NotEqual(configured.Id, (simpleSorterModelSMutator.createWithMinPathCount underlying 76<stagePathCount>).Id)
    let child = mutate restored
    Assert.Equal(Some 0<stagePathCount>, child.MinPathCount)
    Assert.All(child.Activators, fun active -> Assert.True(active))
    Assert.Equal(Some 80<stagePathCount>, parent.MinPathCount)
    Assert.Equal<bool>(original, parent.Activators)
    let childId = SimpleSorterModelS.getId child
    Assert.NotEqual(SimpleSorterModelS.getId (mutate inherited), childId)
    Assert.Equal(child, configured.MakeSorterModelFromId parent childId)
    let map = SorterModelMutator.makeMutantIdToParentIdMap (sorterModelMutator.SimpleS restored) [|sorterModel.SimpleS parent|] 1 (UMX.tag 1)
    Assert.Equal(SimpleSorterModelS.getId parent, map[childId])

[<Theory>]
[<InlineData("Msce", 8, 16)>]
[<InlineData("Mssi", 9, 29)>]
[<InlineData("Msrs", 16, 60)>]
[<InlineData("Msuf4", 16, 64)>]
[<InlineData("Msuf6", 12, 44)>]
[<InlineData("MsufK", 20, 76)>]
let ``Descendants recompute threshold activators after mutation regardless of flip rate or save and reload`` (kind: string) width count =
    let algorithm = if kind = "MsufK" then "msuf_k" else kind.ToLowerInvariant()
    let source = RandomNetwork.generateModel algorithm width 36 (Guid.Parse "02b1ab2c-b80e-4bf2-9283-8604cb16fb21")
    let minimum = count * 1<stagePathCount>
    let underlying = mutator kind 1.
    let wrapped flip = simpleSorterModelSMutator.create underlying flip |> sorterModelMutator.SimpleS
    let mutable parent = simpleSorterModelS.createWithMinPathCount source minimum |> sorterModel.SimpleS
    for index in 0 .. 3 do
        let restored = roundTrip parent
        let child flip = SorterModelMutator.makeMutantSorterModelFromIndexAndMod (wrapped flip) restored (UMX.tag index) (UMX.tag 2)
        let mutated = child 1.
        let id = SorterModel.getId mutated
        Assert.Equal(id, SorterModel.getId (child 0.))
        let idMap = SorterModelMutator.makeMutantIdToParentIdMap (wrapped 0.5) [|parent|] 4 (UMX.tag 2)
        Assert.Equal(SorterModel.getId parent, idMap.[id])
        let changed = SimpleSorterModelMutator.makeMutantSorterModelFromId underlying (SorterModel.asSimpleSorterModelS parent).Model id
        let expected = simpleSorterModelS.createWithMinPathCount changed minimum
        let replay = SorterModelMutator.makeMutantSorterModelFromId (wrapped 0.25) parent id
        for model in [mutated; child 0.; replay; roundTrip mutated] do
            let actual = SorterModel.asSimpleSorterModelS model
            Assert.Equal(Some minimum, actual.MinPathCount)
            Assert.Equal<bool>(expected.Activators, actual.Activators)
            Assert.Equal<ce>((expected.MakeSorter None).Ces, (actual.MakeSorter None).Ces)
        parent <- mutated

[<Fact>]
let ``MSCE regroups after insertions and deletions before calculating activators`` () =
    let parent = simpleSorterModelS.createWithMinPathCount (model "Msce") 8<stagePathCount>
    for insert, delete in [1., 0.; 0., 1.] do
        let changes = msceRandMutate.create rngFactory.LcgFactory (indelRates.create (0., insert, delete)) (UMX.tag true) mutatorVariant.V1
                      |> SmmMsceRandMutate
        let child = (simpleSorterModelSMutator.create changes 1.).MakeSorterModelFromIndexAndMod parent (UMX.tag 0) (UMX.tag 2)
        // Indels shift the CE sequence and preserve its length by truncating or padding it.
        let expected = SimpleSorterModelMutator.makeMutantSorterModelFromId changes parent.Model (SimpleSorterModelS.getId child)
        Assert.Equal(expected, child.Model)
        Assert.True(child.Activators.[0])
        Assert.Equal<bool>((simpleSorterModelS.createWithMinPathCount expected 8<stagePathCount>).Activators, child.Activators)

type LegacySimpleSDto = { Model: simpleSorterModelDto; Activators: bool[] }
type LegacyMaxPathsGenDto = { ModelGen: simpleSorterModelGenDto; ActivationProbability: float; UseMaxPaths: bool }
type LegacySimpleSGenDto = { ModelGen: simpleSorterModelGenDto; ActivationProbability: float }

[<Fact>]
let ``Legacy SimpleS masks stay independent and legacy MaxPaths generators use the exact maximum`` () =
    let dto = { Model = SimpleSorterModelDto.fromDomain (model "Msrs"); Activators = [|true; true; false|] }
    let bytes = MessagePackSerializer.Serialize(dto, options)
    let restored = MessagePackSerializer.Deserialize<simpleSorterModelSDto>(bytes, options) |> SimpleSorterModelSDto.toDomain
    Assert.True(restored.MinPathCount.IsNone)
    Assert.Equal<bool>(dto.Activators, restored.Activators)
    let underlying = SimpleSorterModelGen.makeUniform rngFactory.LcgFactory 8<channelCount> [||]
                        20<stageLength> simpleSorterModelType.Msrs (UMX.tag true)
    let legacy = { ModelGen = SimpleSorterModelGenDto.fromDomain underlying; ActivationProbability = 0.; UseMaxPaths = true }
    let bytes = MessagePackSerializer.Serialize(legacy, options)
    let gen = MessagePackSerializer.Deserialize<simpleSorterModelSGenDto>(bytes, options) |> SimpleSorterModelSGenDto.toDomain
    Assert.Equal(simpleSActivation.MaxPaths 32<stagePathCount>, gen.Activation)
    Assert.Equal((simpleSorterModelSGen.createWithMaxPaths underlying).Id, gen.Id)

[<Fact>]
let ``Existing SimpleS generators still load with their original probability and seeded activators`` () =
    let underlying = SimpleSorterModelGen.makeUniform rngFactory.LcgFactory 8<channelCount> [||]
                        20<stageLength> simpleSorterModelType.Msrs (UMX.tag true)
    let legacy = { ModelGen = SimpleSorterModelGenDto.fromDomain underlying; ActivationProbability = 0.35 }
    let bytes = MessagePackSerializer.Serialize(legacy, options)
    let restored = MessagePackSerializer.Deserialize<simpleSorterModelSGenDto>(bytes, options) |> SimpleSorterModelSGenDto.toDomain
    let original = simpleSorterModelSGen.create underlying 0.35
    Assert.Equal(original.Id, restored.Id)
    Assert.Equal(simpleSActivation.Probability 0.35, restored.Activation)
    Assert.Equal(0.35, restored.ActivationProbability)
    let index = 7<sortingGenIndex>
    Assert.Equal<bool>((original.MakeSorterModelFromIndex index).Activators, (restored.MakeSorterModelFromIndex index).Activators)

[<Fact>]
let ``Probability endpoints and invalid settings are handled explicitly`` () =
    for factory in [rngFactory.LcgFactory; rngFactory.NetFactory; rngFactory.SmxFactory] do
        let underlying = SimpleSorterModelGen.makeUniform factory 4<channelCount> [||] 20<stageLength> simpleSorterModelType.Msrs (UMX.tag true)
        for probability in [0.0; 1.0] do
            let gen = simpleSorterModelSGen.create underlying probability
            let paired = gen.MakeSorterModelFromIndex (UMX.tag 0)
            Assert.All(paired.Activators, fun value -> Assert.Equal((probability = 1.0), value))
            let bytes = MessagePackSerializer.Serialize(SimpleSorterModelSGenDto.fromDomain gen, options)
            let restored = MessagePackSerializer.Deserialize<simpleSorterModelSGenDto>(bytes, options) |> SimpleSorterModelSGenDto.toDomain
            Assert.Equal(gen.Id, restored.Id)
            Assert.Equal<bool>(paired.Activators, (restored.MakeSorterModelFromIndex (UMX.tag 0)).Activators)
            let modelMutator = SimpleSorterModelMutator.getMsrsModelMutator factory (UMX.tag true)
                                   (UMX.tag 0.0) (UMX.tag 1.0) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V1
            for rate in [0.0; 1.0] do
                let child = (simpleSorterModelSMutator.create modelMutator rate).MakeSorterModelFromIndexAndMod paired (UMX.tag 0) (UMX.tag 0)
                Assert.Equal<bool>((paired.Activators |> Array.map (fun value -> if rate = 1.0 then not value else value)), child.Activators)
        for invalid in [-0.1; 1.1; Double.NaN; Double.PositiveInfinity; Double.NegativeInfinity] do
            Assert.Throws<ArgumentException>(fun () -> simpleSorterModelSGen.create underlying invalid |> ignore) |> ignore
            Assert.Throws<ArgumentException>(fun () -> simpleSorterModelSMutator.create (mutator "Msrs" 0.0) invalid |> ignore) |> ignore
            let genDto = { ModelGen = SimpleSorterModelGenDto.fromDomain underlying; ActivationProbability = invalid; UseMaxPaths = false; MinPathCount = None }
            let bytes = MessagePackSerializer.Serialize(genDto, options)
            let decoded = MessagePackSerializer.Deserialize<simpleSorterModelSGenDto>(bytes, options)
            Assert.Throws<ArgumentException>(fun () -> SimpleSorterModelSGenDto.toDomain decoded |> ignore) |> ignore
            let mutDto = { ModelMutator = SimpleSorterModelMutateDto.fromDomain (mutator "Msrs" 0.0); ActivatorMutationRate = invalid; MinPathCount = None }
            let bytes = MessagePackSerializer.Serialize(mutDto, options)
            let decoded = MessagePackSerializer.Deserialize<simpleSorterModelSMutatorDto>(bytes, options)
            Assert.Throws<ArgumentException>(fun () -> SimpleSorterModelSMutatorDto.toDomain decoded |> ignore) |> ignore
        Assert.NotEqual((simpleSorterModelSGen.create underlying 0.25).Id, (simpleSorterModelSGen.create underlying 0.75).Id)
        Assert.NotEqual(SimpleSorterModelGen.getId underlying, (simpleSorterModelSGen.create underlying 0.5).Id)

[<Fact>]
let ``Boolean CE insertions and deletions retain alignment and insert inactive entries`` () =
    let parent = simpleSorterModelS.create (model "Msce") [|true; false; true|]
    for insertion, deletion, expected in [1.0, 0.0, [|false; true; false|]; 0.0, 1.0, [|false; false; false|]] do
        let underlying = msceRandMutate.create rngFactory.LcgFactory (indelRates.create (0.0, insertion, deletion)) (UMX.tag true) mutatorVariant.V1 |> SmmMsceRandMutate
        let child = (simpleSorterModelSMutator.create underlying 0.0).MakeSorterModelFromIndexAndMod parent (UMX.tag 0) (UMX.tag 0)
        Assert.Equal<bool>(expected, child.Activators)
        Assert.Equal(SimpleSorterModel.getLength child.Model, child.Activators.Length)
        if insertion = 1.0 then
            match child.Model, parent.Model with
            | simpleSorterModel.Msce c, simpleSorterModel.Msce p -> Assert.Equal(p.CeCodes.[0], c.CeCodes.[1])
            | _ -> failwith "Expected CE model"

