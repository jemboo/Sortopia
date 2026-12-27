module Sortopia.Models.Tests.SimpleSorterModelRTests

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

let private boundedState (model: sorterModel) =
    match model.Activation with
    | sorterActivation.BoundedInteger (maximum, values) -> maximum, values
    | _ -> failwith "Expected bounded activation"

let maximumOf model = fst (boundedState model)
let valuesOf model = snd (boundedState model)

let private model kind =
    let id = UMX.tag (Guid.NewGuid())
    match kind with
    | "Msce" -> msce.create id 4<channelCount> [||] [|0; 1; 2|] |> sorterEncodingModel.Msce
    | "Mssi" -> mssi.create id 4<channelCount> [||] ([|[|1; 0; 3; 2|]; [|2; 3; 0; 1|]; [|3; 2; 1; 0|]|] |> Array.map permSi.create) |> sorterEncodingModel.Mssi
    | "Msrs" -> msrs.create id 4<channelCount> [||] ([|[|1; 0; 3; 2|]; [|2; 3; 0; 1|]; [|3; 2; 1; 0|]|] |> Array.map permRs.create) |> sorterEncodingModel.Msrs
    | "Msuf4" -> msuf4.create id 4<channelCount> [||] ([|twoOrbitPairType.Ortho; twoOrbitPairType.Para; twoOrbitPairType.SelfRefl|] |> Array.map (fun seed -> twoOrbitUf4.create seed [||])) |> sorterEncodingModel.Msuf4
    | "Msuf6" -> msuf6.create id 6<channelCount> [||] ([|twoOrbitTripleType.Ortho1; twoOrbitTripleType.Ortho2; twoOrbitTripleType.SelfRefl|] |> Array.map (fun seed -> twoOrbitUf6.create seed [||])) |> sorterEncodingModel.Msuf6
    | _ -> failwith "Unknown test model"

[<Theory>]
[<InlineData("Msce")>]
[<InlineData("Mssi")>]
[<InlineData("Msrs")>]
[<InlineData("Msuf4")>]
[<InlineData("Msuf6")>]
let ``Pairs every model variant with one activator per underlying array entry`` kind =
    let source = model kind
    let paired = sorterModel.bounded source 5 [|-5; 0; 5|]
    Assert.Equal(3, SorterEncodingModel.getLength source)
    Assert.Same(source, paired.Encoding)
    Assert.Equal(5, (maximumOf paired))
    Assert.Equal<int>([|-5; 0; 5|], (valuesOf paired))
    // Array length is not expanded CE count or a computed stage count for Msce.
    let otherLength = if kind = "Msce" then int (SorterEncodingModel.getStageLength source) else int (SorterEncodingModel.getCeLength source)
    Assert.NotEqual(3, otherLength)
    for length in [0; 2; 4; otherLength] do
        let error = Assert.Throws<ArgumentException>(fun () -> sorterModel.bounded source 5 (Array.zeroCreate length) |> ignore)
        Assert.Equal("activators", error.ParamName)
        Assert.Contains("Expected 3 activators", error.Message)

[<Theory>]
[<InlineData(-6)>]
[<InlineData(6)>]
[<InlineData(Int32.MinValue)>]
[<InlineData(Int32.MaxValue)>]
let ``Rejects activators outside the inclusive bounds`` value =
    let error = Assert.Throws<ArgumentException>(fun () -> sorterModel.bounded (model "Msrs") 5 [|0; value; 0|] |> ignore)
    Assert.Equal("activators", error.ParamName)

[<Fact>]
let ``Zero maximum permits only zeros`` () =
    let source = model "Msce"
    let paired = sorterModel.bounded source 0 [|0; 0; 0|]
    Assert.Equal<int>([|0; 0; 0|], (valuesOf paired))
    for value in [-1; 1] do
        Assert.Throws<ArgumentException>(fun () -> sorterModel.bounded source 0 [|value; 0; 0|] |> ignore) |> ignore

[<Theory>]
[<InlineData(-1)>]
[<InlineData(Int32.MinValue)>]
let ``Rejects negative maximum`` maximum =
    let error = Assert.Throws<ArgumentException>(fun () -> sorterModel.bounded (model "Msce") maximum [|0; 0; 0|] |> ignore)
    Assert.Equal("aMax", error.ParamName)

[<Fact>]
let ``Maximum integer bound handles endpoints without overflow`` () =
    let source = model "Msce"
    let values = [|-Int32.MaxValue; 0; Int32.MaxValue|]
    Assert.Equal<int>(values, (valuesOf (sorterModel.bounded source Int32.MaxValue values)))
    Assert.Throws<ArgumentException>(fun () -> sorterModel.bounded source Int32.MaxValue [|Int32.MinValue; 0; 0|] |> ignore) |> ignore

[<Fact>]
let ``Rejects null model or activator array`` () =
    Assert.Throws<ArgumentNullException>(fun () -> sorterModel.bounded Unchecked.defaultof<sorterEncodingModel> 5 [|0|] |> ignore) |> ignore
    Assert.Throws<ArgumentNullException>(fun () -> sorterModel.bounded (model "Msce") 5 null |> ignore) |> ignore

[<Fact>]
let ``External array mutation cannot change stored activators`` () =
    let values = [|-5; 0; 5|]
    let paired = sorterModel.bounded (model "Msce") 5 values
    values.[0] <- 99
    let exposed = (valuesOf paired)
    exposed.[1] <- 99
    Assert.Equal<int>([|-5; 0; 5|], (valuesOf paired))

[<Theory>]
[<InlineData("Msce", 1)>]
[<InlineData("Mssi", 2)>]
[<InlineData("Msrs", 2)>]
[<InlineData("Msuf4", 2)>]
[<InlineData("Msuf6", 3)>]
let ``Sorter includes whole active entries in original order before truncation`` kind cesPerEntry =
    let source = model kind
    let original = SorterEncodingModel.makeSorter None source
    let blocks = original.Ces |> Array.chunkBySize cesPerEntry
    for activators, indices in
        [ [|0; -2; 1|], [|2|]
          [|1; 0; 2|], [|0; 2|]
          [|-1; 2; 0|], [|1|]
          [|1; 2; 1|], [|0; 1; 2|]
          [|0; -1; -2|], [||] ] do
        let paired = sorterModel.bounded source 2 activators
        let expected = indices |> Array.collect (fun index -> blocks.[index])
        for limit in [None; Some 0<ceLength>; Some 1<ceLength>; Some 3<ceLength>; Some 100<ceLength>] do
            let sorter = paired.MakeSorter limit
            let expectedCes = match limit with None -> expected | Some n -> Array.truncate (int n) expected
            Assert.Equal<ce>(expectedCes, sorter.Ces)
            Assert.Equal(original.ChannelCount, sorter.ChannelCount)
            Assert.Equal((expectedCes = original.Ces), (original.SorterId = sorter.SorterId))
    Assert.Equal<ce>(original.Ces, (SorterEncodingModel.makeSorter None source).Ces)

[<Fact>]
let ``Inactive permutations are skipped before expanding their orbits`` () =
    let source = mssi.create (UMX.tag (Guid.NewGuid())) 4<channelCount> [||]
                    [|permSi.create [|0; 1; 2; 3|]; permSi.create [|1; 0; 2; 3|]; permSi.create [|3; 2; 1; 0|]|]
                 |> sorterEncodingModel.Mssi
    // Inactive entries contribute no CEs, including identity permutations.
    let sorter = (sorterModel.bounded source 1 [|0; -1; 1|]).MakeSorter None
    Assert.Equal<ce>([|ce.create 0 3; ce.create 1 2|], sorter.Ces)

[<Fact>]
let ``Inactive entries are not converted to comparison elements`` () =
    let source = msce.create (UMX.tag (Guid.NewGuid())) 4<channelCount> [||] [|-1; 1; -1|] |> sorterEncodingModel.Msce
    let sorter = (sorterModel.bounded source 1 [|-1; 1; 0|]).MakeSorter None
    Assert.Equal<ce>([|Ce.fromIndex 1|], sorter.Ces)

let private options =
    MessagePackSerializerOptions.Standard.WithResolver(
        CompositeResolver.Create(FSharpResolver.Instance, ContractlessStandardResolver.Instance))

let private roundTrip (source: sorterModel) =
    let bytes = MessagePackSerializer.Serialize(SorterModelDto.fromDomain source, options)
    MessagePackSerializer.Deserialize<sorterModelDto>(bytes, options) |> SorterModelDto.toDomain

[<Theory>]
[<InlineData("Msce", 2, 1)>]
[<InlineData("Mssi", 4, 2)>]
[<InlineData("Msrs", 4, 2)>]
[<InlineData("Msuf4", 4, 2)>]
[<InlineData("Msuf6", 6, 2)>]
let ``Bounded activation helpers and MessagePack preserve active entries and model data`` kind ceCount stageCount =
    let source = model kind
    let paired = sorterModel.bounded source 5 [|1; 0; 5|]
    let restored = roundTrip paired
    for current in [paired; restored] do
        Assert.Equal(5, (maximumOf current))
        Assert.Equal<int>([|1; 0; 5|], (valuesOf current))
        Assert.Equal(SorterEncodingModel.getId source, SorterModel.getId current)
        Assert.Equal(SorterEncodingModel.getChannelCount source, SorterModel.getChannelCount current)
        Assert.Equal(ceCount, int (SorterModel.getCeLength current))
        Assert.Equal(stageCount, int (SorterModel.getStageLength current))
        Assert.Equal(SorterModel.getId current, SorterModelSet.getId current)
        Assert.Equal(SorterModel.getChannelCount current, SorterModelSet.getChannelCount current)
        Assert.Equal(SorterModel.getStageLength current, SorterModelSet.getStageLength current)
        Assert.Equal<ce>((SorterEncodingModel.makeSorter None source).Ces, (SorterEncodingModel.makeSorter None current.Encoding).Ces)
        for limit in [None; Some 1<ceLength>; Some 100<ceLength>] do
            Assert.Equal<ce>((paired.MakeSorter limit).Ces, (SorterModel.makeSorter current limit).Ces)
        Assert.Throws<ArgumentException>(fun () -> SorterModel.requireAllActive current |> ignore) |> ignore
    let tag = SorterModelKind.create (SorterEncoding.fromString kind) activationKind.BoundedInteger
    Assert.Equal(kind + "/BoundedInteger", SorterModelKind.toString tag)
    Assert.Equal(tag, SorterModelKind.fromString (SorterModelKind.toString tag))

[<Fact>]
let ``Inactive SimpleR survives serialization as an empty sorter`` () =
    let wrapped = sorterModel.bounded (model "Msrs") 5 [|-5; 0; -1|] |> roundTrip
    Assert.Empty((SorterModel.makeSorter wrapped None).Ces)
    Assert.Equal(0<ceLength>, SorterModel.getCeLength wrapped)
    Assert.Equal(0<stageLength>, SorterModel.getStageLength wrapped)
    Assert.Equal<int>([|-5; 0; -1|], (valuesOf wrapped))

[<Fact>]
let ``All-active models round-trip and unknown model tags are rejected`` () =
    let source = model "Msce"
    let restored = source |> sorterModel.allActive |> roundTrip
    Assert.Equal(SorterEncodingModel.getId source, SorterEncodingModel.getId (SorterModel.requireAllActive restored))
    Assert.Equal<ce>((SorterEncodingModel.makeSorter None source).Ces, (SorterModel.makeSorter restored None).Ces)
    Assert.Equal(activationKind.AllActive, restored.Kind.Activation)
    Assert.Throws<ArgumentException>(fun () -> SorterModelDto.toDomain (sorterModelDto.Unknown UnknownDto) |> ignore) |> ignore

[<Fact>]
let ``MessagePack rejects invalid SimpleR activator data through domain validation`` () =
    let valid = sorterModel.bounded (model "Msrs") 5 [|-5; 0; 5|] |> SimpleSorterModelRDto.fromDomain
    for invalid in
        [ { valid with AMax = -1 }
          { valid with Activators = [|0; 0|] }
          { valid with Activators = [|0; 0; 6|] }
          { valid with Activators = null } ] do
        let bytes = MessagePackSerializer.Serialize(sorterModelDto.SimpleR invalid, options)
        let decoded = MessagePackSerializer.Deserialize<sorterModelDto>(bytes, options)
        let error = Assert.ThrowsAny<ArgumentException>(fun () -> SorterModelDto.toDomain decoded |> ignore)
        Assert.Equal((if invalid.AMax < 0 then "aMax" else "activators"), error.ParamName)

[<Fact>]
let ``Model sets containing Simple and SimpleR serialize and produce filtered sorter sets`` () =
    let models = [|
        model "Msce" |> sorterModel.allActive
        sorterModel.bounded (model "Msrs") 2 [|0; 1; -2|]
        sorterModel.bounded (model "Msuf6") 0 [|0; 0; 0|]
    |]
    let original = sorterModelSet.create (UMX.tag (Guid.NewGuid())) models 100<ceLength>
    let bytes = MessagePackSerializer.Serialize(SorterModelSetDto.fromDomain original, options)
    let restored = MessagePackSerializer.Deserialize<sorterModelSetDto>(bytes, options) |> SorterModelSetDto.toDomain
    Assert.Equal(3, restored.Count)
    for current in restored.SorterModels do
        let expected = models |> Array.find (fun expected -> SorterModel.getId expected = SorterModel.getId current)
        Assert.Equal<ce>((SorterModel.makeSorter expected None).Ces, (SorterModel.makeSorter current None).Ces)
    let sorters = SorterModelSet.makeSorterSet (UMX.tag (Guid.NewGuid())) None restored
    Assert.Equal(3, sorters.Sorters.Length)
    Assert.Equal<int>([|0; 2; 3|], sorters.Sorters |> Array.map (fun sorter -> int sorter.ceLength) |> Array.sort)

let private mutator kind (rate: float) =
    let rng = rngFactory.LcgFactory
    let r = UMX.tag rate
    match kind with
    | "Msce" -> msceRandMutate.create rng (indelRates.create (rate, 0.0, 0.0)) (UMX.tag true) mutatorVariant.V1 |> SmmMsceRandMutate
    | "Mssi" -> SorterEncodingMutator.getMssiModelMutator rng (UMX.tag true) r (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V1
    | "Msrs" -> SorterEncodingMutator.getMsrsModelMutator rng (UMX.tag true) r (UMX.tag 1.0) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V1
    | "Msuf4" -> SorterEncodingMutator.getMsuf4ModelMutator 16<channelCount> rng (UMX.tag true) (UMX.tag rate) r (UMX.tag 1.0) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V2
    | "Msuf6" -> SorterEncodingMutator.getMsuf6ModelMutator 12<channelCount> rng (UMX.tag true) (UMX.tag rate) r (UMX.tag 1.0) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V1
    | _ -> failwith "Unknown test mutator"

[<Theory>]
[<InlineData("Msce")>]
[<InlineData("Mssi")>]
[<InlineData("Msrs")>]
[<InlineData("Msuf4")>]
[<InlineData("Msuf6")>]
let ``SimpleR mutation delegates model changes and reproduces bounded activators by ID`` kind =
    let id = Guid.Parse("9081a492-6ec3-42e9-a962-b14476d560b4") |> UMX.tag<sorterModelId>
    let source =
        match kind with
        | "Msuf4" -> msuf4.create id 16<channelCount> [||] (Array.init 3 (fun _ -> RandomUnfolderOps4.makeRandomTwoOrbitUf4 (fun () -> 0.5) (Uf4GenRates.makeUniform 16))) |> sorterEncodingModel.Msuf4
        | "Msuf6" -> msuf6.create id 12<channelCount> [||] (Array.init 3 (fun _ -> RandomUnfolderOps6.makeRandomTwoOrbitUf6 (fun () -> 0.5) (Uf6GenRates.makeUniform 12))) |> sorterEncodingModel.Msuf6
        | _ -> model kind
    let parent = sorterModel.bounded source 2 [|-2; 0; 2|]
    let underlying = mutator kind 1.0
    let configured = sorterModelMutator.bounded underlying 1.0
    Assert.Equal(configured.Id, SorterModelMutator.getId configured)
    let parentMap = SorterModelMutator.makeMutantIdToParentIdMap configured [|parent|] 32 (UMX.tag 7)
    let mutable sawModelChange = false
    let mutable seenZeroSteps = Set.empty
    for index in 0 .. 31 do
        let child = SorterModelMutator.makeMutantSorterModelFromIndexAndMod configured parent (UMX.tag index) (UMX.tag 7)
        let id = SorterModel.getId child
        Assert.Equal(SorterModel.getId parent, parentMap.[id])
        let reconstructed = SorterModelMutator.makeMutantSorterModelFromId configured parent id
        let ordinary = SorterEncodingMutator.makeMutantSorterModelFromId underlying source id
        Assert.Equal<ce>((SorterEncodingModel.makeSorter None ordinary).Ces, (SorterEncodingModel.makeSorter None child.Encoding).Ces)
        Assert.Equal<int>((valuesOf child), (valuesOf reconstructed))
        Assert.Equal(2, (maximumOf child))
        Assert.All((valuesOf child), fun value -> Assert.InRange(value, -2, 2))
        Assert.Equal(1, abs (valuesOf child).[1])
        seenZeroSteps <- Set.add (valuesOf child).[1] seenZeroSteps
        sawModelChange <- sawModelChange || (SorterEncodingModel.makeSorter None source).Ces <> (SorterEncodingModel.makeSorter None child.Encoding).Ces
        Assert.Equal<ce>((child.MakeSorter None).Ces, (SorterModel.makeSorter (roundTrip child) None).Ces)
    Assert.True(sawModelChange)
    Assert.Equal<Set<int>>(set [-1; 1], seenZeroSteps)
    Assert.Equal<int>([|-2; 0; 2|], (valuesOf parent))

[<Theory>]
[<InlineData(0)>]
[<InlineData(1)>]
[<InlineData(Int32.MaxValue)>]
let ``Activator random walks respect bounds including zero and maximum integer`` maximum =
    let configured = sorterModelMutator.bounded (mutator "Msrs" 0.0) 1.0
    let mutable current = sorterModel.bounded (model "Msrs") maximum [|-maximum; 0; maximum|]
    for index in 0 .. 199 do
        let previous = (valuesOf current)
        current <- configured.MakeSorterModelFromIndexAndMod current (UMX.tag index) (UMX.tag 0)
        Assert.All((valuesOf current), fun value -> Assert.InRange(value, -maximum, maximum))
        Array.iter2 (fun before after -> Assert.InRange(abs (int64 after - int64 before), 0L, 1L)) previous (valuesOf current)

[<Fact>]
let ``Zero activator mutation rate preserves values and parent while the model mutates`` () =
    let source = model "Msrs"
    let parent = sorterModel.bounded source 5 [|-5; 0; 5|]
    let configured = sorterModelMutator.bounded (mutator "Msrs" 1.0) 0.0
    let child = configured.MakeSorterModelFromIndexAndMod parent (UMX.tag 0) (UMX.tag 0)
    Assert.Equal<int>((valuesOf parent), (valuesOf child))
    Assert.NotEqual(SorterModel.getId parent, SorterModel.getId child)
    Assert.Equal<int>([|-5; 0; 5|], (valuesOf parent))

[<Fact>]
let ``CE insertions and deletions preserve entry activator alignment`` () =
    let parent = sorterModel.bounded (model "Msce") 3 [|1; -2; 3|]
    for insertion, deletion, expected in [1.0, 0.0, [|0; 1; 0|]; 0.0, 1.0, [|0; 0; 0|]] do
        let underlying = msceRandMutate.create rngFactory.LcgFactory (indelRates.create (0.0, insertion, deletion)) (UMX.tag true) mutatorVariant.V1 |> SmmMsceRandMutate
        let child = (sorterModelMutator.bounded underlying 0.0).MakeSorterModelFromIndexAndMod parent (UMX.tag 0) (UMX.tag 0)
        Assert.Equal<int>(expected, (valuesOf child))
        Assert.Equal(SorterEncodingModel.getLength child.Encoding, (valuesOf child).Length)
        if insertion = 1.0 then
            match child.Encoding, parent.Encoding with
            | sorterEncodingModel.Msce childCe, sorterEncodingModel.Msce parentCe -> Assert.Equal(parentCe.CeCodes.[0], childCe.CeCodes.[1])
            | _ -> failwith "Expected CE model"

[<Fact>]
let ``All inactive SimpleR models can mutate with zero maximum`` () =
    let source = model "Msce"
    let parent = sorterModel.bounded source 0 [|0; 0; 0|]
    let child = (sorterModelMutator.bounded (mutator "Msce" 1.0) 1.0).MakeSorterModelFromIndexAndMod parent (UMX.tag 0) (UMX.tag 0)
    Assert.Equal<int>([|0; 0; 0|], (valuesOf child))
    Assert.Empty((child.MakeSorter None).Ces)

[<Fact>]
let ``SimpleR mutators validate rates and serialize their configuration`` () =
    let underlying = mutator "Msrs" 0.5
    for rate in [-0.1; 1.1; Double.NaN; Double.PositiveInfinity; Double.NegativeInfinity] do
        Assert.Throws<ArgumentException>(fun () -> sorterModelMutator.bounded underlying rate |> ignore) |> ignore
    let configured = sorterModelMutator.bounded underlying 0.25
    let bytes = MessagePackSerializer.Serialize(SimpleSorterModelRMutatorDto.fromDomain configured, options)
    let restored = MessagePackSerializer.Deserialize<simpleSorterModelRMutatorDto>(bytes, options) |> SimpleSorterModelRMutatorDto.toDomain
    Assert.Equal(configured.Id, restored.Id)
    Assert.NotEqual(configured.Id, (sorterModelMutator.bounded underlying 0.5).Id)
    let parent = sorterModel.bounded (model "Msrs") 2 [|-2; 0; 2|]
    let original = configured.MakeSorterModelFromIndexAndMod parent (UMX.tag 3) (UMX.tag 4)
    let decoded = restored.MakeSorterModelFromIndexAndMod parent (UMX.tag 3) (UMX.tag 4)
    Assert.Equal<int>((valuesOf original), (valuesOf decoded))
    Assert.Equal<ce>((original.MakeSorter None).Ces, (decoded.MakeSorter None).Ces)
    Assert.NotEqual(SorterModel.getId original, configured.MakeSorterModelId parent (UMX.tag 4) (UMX.tag 4))
    Assert.NotEqual(SorterModel.getId original, configured.MakeSorterModelId parent (UMX.tag 3) (UMX.tag 5))

[<Fact>]
let ``Bounded mutation rejects mismatched encodings and activation kinds`` () =
    let configured = sorterModelMutator.bounded (mutator "Msrs" 1.0) 1.0
    let parent = sorterModel.bounded (model "Msce") 2 [|0; 0; 0|]
    Assert.Throws<ArgumentException>(fun () -> configured.MakeSorterModelFromIndexAndMod parent (UMX.tag 0) (UMX.tag 0) |> ignore) |> ignore
    Assert.Throws<ArgumentException>(fun () -> SorterModelMutator.makeMutantSorterModelFromId configured (model "Msrs" |> sorterModel.allActive) (UMX.tag (Guid.NewGuid())) |> ignore) |> ignore
