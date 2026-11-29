namespace Sortopia.Evaluation.Tests

open System
open System.Collections.Generic
open System.Threading.Tasks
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
open Sortopia.Models.Sorting.Serialization
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd
open Sortopia.Evaluation.Serialization

// The actual v2 wire shape: pools had only three fields.
[<MessagePackObject>]
type legacyGenealogyPoolDto = {
    [<Key(0)>] Id: Guid
    [<Key(1)>] RawCeLength: int
    [<Key(2)>] Members: sorterPoolMemberDto array
}
[<MessagePackObject>]
type legacyGenealogySetDto = {
    [<Key(0)>] Version: int
    [<Key(1)>] Generation: int
    [<Key(2)>] TestsId: Guid
    [<Key(3)>] Pools: legacyGenealogyPoolDto array
}

module SorterPoolGenealogyTests =
    let private guid name = GuidUtils.guidFromObjs [box name]
    let private settings = {
        PoolCount = 2; SortersPerPool = 3; RetainedParentsPerPool = 0; ChildrenPerParent = 3
        Generations = 6; MutationMod = 17; InitialPoolSeed = 42; InitialPoolSelection = initialPoolSelection.Random
        AdjustCeLengthFrequency = 2; SortedFraction = 1.0; PrioritizeNewMutants = true; DistinctSorterHashes = false
        SelectionMeasure = SorterEvalMeasure.stageBiased_UnsortedCount }
    let private fixture kind activation (rate: float) =
        let width = if kind = "Msuf6" then 12 else 8
        let channels = UMX.tag<channelCount> width
        let rng = rngFactory.SmxFactory
        let prefix = [|ce.create 0 1|]
        let gen = SimpleSorterModelGen.makeUniform rng channels prefix 6<stageLength> (SimpleSorterModelType.fromString kind) (UMX.tag true)
        let models = SimpleSorterModelGen.makeSorterModelsFromIndexSpan 0<sorterCount> 6<sorterCount> gen
        let underlying =
            match kind with
            | "Msce" -> SimpleSorterModelMutator.getMsceModelMutator rng (UMX.tag true) (UMX.tag rate) (UMX.tag 1.0) (UMX.tag 0.2) (UMX.tag 0.2) mutatorVariant.V1
            | "Mssi" -> SimpleSorterModelMutator.getMssiModelMutator rng (UMX.tag true) (UMX.tag rate) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V2
            | "Msrs" -> SimpleSorterModelMutator.getMsrsModelMutator rng (UMX.tag true) (UMX.tag rate) (UMX.tag 1.0) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V1
            | "Msuf4" -> SimpleSorterModelMutator.getMsuf4ModelMutator channels rng (UMX.tag true) (UMX.tag rate) (UMX.tag rate) (UMX.tag 1.0) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V2
            | _ -> SimpleSorterModelMutator.getMsuf6ModelMutator channels rng (UMX.tag true) (UMX.tag rate) (UMX.tag rate) (UMX.tag 1.0) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V1
        let wrap model =
            match activation with
            | "R" -> simpleSorterModelR.create model 2 (Array.create (SimpleSorterModel.getLength model) 1) |> sorterModel.SimpleR
            | "S" -> simpleSorterModelS.create model (Array.create (SimpleSorterModel.getLength model) true) |> sorterModel.SimpleS
            | _ -> sorterModel.Simple model
        let mutator =
            match activation with
            | "R" -> simpleSorterModelRMutator.create underlying rate |> sorterModelMutator.SimpleR
            | "S" -> simpleSorterModelSMutator.create underlying rate |> sorterModelMutator.SimpleS
            | _ -> sorterModelMutator.Simple underlying
        let tests =
            Array.init 64 (fun mask -> sortableBoolArray.create(Array.init width (fun bit -> mask &&& (1 <<< bit) <> 0), channels))
            |> fun rows -> sortableBinaryTests.create (UMX.tag (guid kind)) channels rows |> sortableTests.Bools
        sorterModelSet.create (UMX.tag (guid (kind + activation))) (models |> Array.map wrap) 24<ceLength>, tests, mutator

    let private bytes value = value |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
    let private restore value = bytes value |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
    let private modelBytes value = value |> SorterModelDto.fromDomain |> MessagePackSetup.serialize
    let private boundaries = set [0; 3; 6]
    let private run configuration mutator models tests =
        let observed = ResizeArray<sorterPoolSet>()
        StandardSgd.runObservedWithSnapshots boundaries observed.Add (ParallelOptions(MaxDegreeOfParallelism = 2)) configuration mutator models tests |> ignore
        observed.ToArray()

    [<Theory>]
    [<InlineData("Msce")>]
    [<InlineData("Mssi")>]
    [<InlineData("Msrs")>]
    [<InlineData("Msuf4")>]
    [<InlineData("Msuf6")>]
    let ``every model family replays surviving ancestors across permanent snapshots`` kind =
        for activation in [""; "R"; "S"] do
            let models, tests, mutator = fixture kind activation 0.4
            let observed = run settings mutator models tests
            let historical = Dictionary<Guid<sorterPoolMemberId>, sorterPoolMember>()
            for snapshot in observed do
                for pool in snapshot.Pools do
                    for memberValue in pool.Members do historical[memberValue.Id] <- memberValue
            for generation in [3; 6] do
                let previous, current = restore observed[generation - 3], restore observed[generation]
                for poolIndex = 0 to current.Pools.Length - 1 do
                    let pool = current.Pools[poolIndex]
                    let genealogy = pool.Genealogy.Value
                    Assert.Equal(generation - 3, genealogy.BaseGeneration)
                    Assert.InRange(genealogy.Births.Length, pool.Members.Length, settings.SortersPerPool * 3)
                    let needed = HashSet<Guid<sorterPoolMemberId>>()
                    for survivor in pool.Members do
                        let lineage = SorterPoolGenealogy.reconstructLineage mutator previous current poolIndex survivor.Id
                        Assert.Equal(4, lineage.Length)
                        Assert.Equal(survivor.Id, (Array.last lineage).Id)
                        for ancestor in lineage do
                            needed.Add ancestor.Id |> ignore
                            let actual = historical[ancestor.Id]
                            // Compare full model payloads, not model equality (which may compare only IDs).
                            Assert.Equal<byte>(modelBytes actual.Model, modelBytes ancestor.Model)
                            Assert.Equal(actual.ParentId, ancestor.ParentId)
                            Assert.Equal(actual.Birthday, ancestor.Birthday)
                        Assert.Equal<sorterPoolAncestor>(lineage |> Array.take 3,
                            SorterPoolGenealogy.reconstructAncestors mutator previous current poolIndex survivor.Id)
                    Assert.Equal(needed.Count, genealogy.Roots.Length + genealogy.Births.Length)
                    Assert.All(genealogy.Births, fun birth -> Assert.True(needed.Contains birth.Id))
            // Later pruning/rebasing cannot mutate an already observed snapshot.
            Assert.Equal<byte>(bytes observed[3], bytes (restore observed[3]))

    [<Fact>]
    let ``permanent and temporary checkpoint resume preserve identical genealogies across workers`` () =
        let models, tests, mutator = fixture "Msce" "R" 0.5
        let observed = run settings mutator models tests
        for generation in [0; 2; 3; 4; 6] do
            let resumed = ResizeArray<sorterPoolSet>()
            let result = StandardSgd.resumeObservedWithSnapshots boundaries resumed.Add (ParallelOptions(MaxDegreeOfParallelism = 1))
                             settings mutator (restore observed[generation]) tests
            Assert.Equal<byte>(bytes observed[6], bytes result)
            for snapshot in resumed do Assert.Equal<byte>(bytes observed[snapshot.Generation], bytes snapshot)
        // Extending a run from its former final snapshot starts the next interval.
        let first = run { settings with Generations = 3 } mutator models tests |> Array.last
        let continued = StandardSgd.resumeObservedWithSnapshots boundaries ignore (ParallelOptions()) settings mutator (restore first) tests
        Assert.Equal<byte>(bytes observed[6], bytes continued)

    [<Fact>]
    let ``retained parents advance cursors and birth records use the actual cursor`` () =
        let models, tests, mutator = fixture "Msce" "" 0.0
        let keep = { settings with PoolCount = 1; SortersPerPool = 1; RetainedParentsPerPool = 1; Generations = 3; PrioritizeNewMutants = false }
        let observed = run keep mutator models tests
        let parent = observed[3].Pools[0].Members[0]
        Assert.Equal(9, parent.MutationIndex)
        Assert.Empty(observed[3].Pools[0].Genealogy.Value.Births)
        Assert.Empty(SorterPoolGenealogy.reconstructAncestors mutator observed[0] observed[3] 0 parent.Id)
        let childSnapshot = StandardSgd.resumeObservedWithSnapshots boundaries ignore (ParallelOptions())
                                { keep with Generations = 4; RetainedParentsPerPool = 0 } mutator observed[3] tests
        let child = Assert.Single(childSnapshot.Pools[0].Members)
        let birth = Assert.Single(childSnapshot.Pools[0].Genealogy.Value.Births)
        Assert.InRange(birth.BirthMutationIndex, 9, 11)
        Assert.Equal(0, child.MutationIndex)
        let ancestors = SorterPoolGenealogy.reconstructAncestors mutator observed[3] childSnapshot 0 child.Id
        Assert.Equal(parent.Id, (Assert.Single ancestors).Id)

    [<Fact>]
    let ``shared dead ancestors stay once and extinct branches disappear`` () =
        let models, tests, mutator = fixture "Msce" "" 0.5
        let initial = run { settings with PoolCount = 1; Generations = 0 } mutator models tests |> Array.exactlyOne
        let rootPool = initial.Pools[0]
        let born generation index (parent: sorterPoolMember) =
            let id = SorterPoolGenealogy.makeMemberId parent.Id index (SorterModelMutator.getId mutator)
            let child = { parent with Id = id; ParentId = Some parent.Id; Birthday = generation; MutationIndex = 0
                                      Model = SorterModelMutator.makeMutantSorterModelFromIndexAndMod mutator parent.Model (UMX.tag index) (UMX.tag parent.MutationMod) }
            let birth : sorterPoolBirth = { Id = id; ParentId = parent.Id; Birthday = generation; BirthMutationIndex = index }
            child, birth
        let shared, sharedBirth = born 0 1 rootPool.Members[0]
        let extinct, extinctBirth = born 0 2 rootPool.Members[1]
        let first = { rootPool with Members = [|shared; extinct|] } |> SorterPoolGenealogy.retain [|sharedBirth; extinctBirth|]
        let left, leftBirth = born 1 0 shared
        let right, rightBirth = born 1 1 shared
        let second = { first with Members = [|left; right|] } |> SorterPoolGenealogy.retain [|leftBirth; rightBirth|]
        Assert.Equal(3, second.Genealogy.Value.Births.Length)
        Assert.Equal(rootPool.Members[0].Id, Assert.Single second.Genealogy.Value.Roots)
        Assert.DoesNotContain(second.Genealogy.Value.Births, fun birth -> birth.Id = extinct.Id)
        let last, lastBirth = born 2 0 left
        let third = { second with Members = [|last|] } |> SorterPoolGenealogy.retain [|lastBirth|]
        let current = { initial with Generation = 3; Pools = [|third|] } |> SorterPoolSet.validate
        Assert.Equal<Guid<sorterPoolMemberId>>([|shared.Id; left.Id; last.Id|], third.Genealogy.Value.Births |> Array.map _.Id)
        Assert.Equal<Guid<sorterPoolMemberId>>([|rootPool.Members[0].Id; shared.Id; left.Id|],
            SorterPoolGenealogy.reconstructAncestors mutator initial current 0 last.Id |> Array.map _.Id)

    [<Fact>]
    let ``wrong anchors mutators and malformed ancestry are rejected`` () =
        let models, tests, mutator = fixture "Msce" "" 0.4
        let observed = run settings mutator models tests
        let initial, current = observed[0], observed[3]
        let memberId = current.Pools[0].Members[0].Id
        let reject previous snapshot mutation =
            Assert.Throws<ArgumentException>(fun () -> SorterPoolGenealogy.reconstructLineage mutation previous snapshot 0 memberId |> ignore) |> ignore
        let _, _, different = fixture "Msce" "" 0.6
        reject initial current different
        reject observed[1] current mutator
        reject { initial with TestsId = UMX.tag (guid "other-tests") } current mutator
        let wrongPool = { initial.Pools[0] with Members = initial.Pools[0].Members |> Array.map (fun m -> { m with MutationIndex = m.MutationIndex + 1 }) }
        reject { initial with Pools = [|wrongPool; initial.Pools[1]|] } current mutator
        let alter change =
            let pool = current.Pools[0]
            { current with Pools = [|{ pool with Genealogy = Some (change pool.Genealogy.Value) }; current.Pools[1]|] }
        let changes : (sorterPoolGenealogy -> sorterPoolGenealogy) list =
                      [ (fun g -> { g with Roots = [||] })
                        (fun g -> { g with Births = g.Births |> Array.skip 1 })
                        (fun g -> { g with Births = Array.append g.Births [|g.Births[0]|] })
                        (fun g -> { g with Births = [|{ g.Births[0] with ParentId = g.Births[0].Id }|] })
                        (fun g -> { g with Roots = Array.append g.Roots [|UMX.tag (guid "unreachable")|] })
                        (fun g -> { g with Version = 99 }) ]
        for change in changes do
            Assert.Throws<ArgumentException>(fun () -> alter change |> SorterPoolSet.validate |> ignore) |> ignore
        let wrongCursor = alter (fun g ->
            let births = g.Births |> Array.map (fun b ->
                if b.Id = memberId then { b with BirthMutationIndex = b.BirthMutationIndex + 1 } else b)
            { g with Births = births })
        reject initial wrongCursor mutator
        Assert.Throws<ArgumentException>(fun () -> StandardSgd.resumeObserved ignore (ParallelOptions()) settings different current tests |> ignore) |> ignore
        let otherMod = run { settings with MutationMod = 18; Generations = 0 } mutator models tests |> Array.exactlyOne
        // Member IDs deliberately remain run-scoped, so the mod must also be checked.
        Assert.Equal<Guid<sorterPoolMemberId>>(initial.Pools[0].Members |> Array.map _.Id, otherMod.Pools[0].Members |> Array.map _.Id)
        reject otherMod current mutator

    [<Fact>]
    let ``long survivor chains prune validate serialize and replay without recursion`` () =
        let models, tests, mutator = fixture "Msce" "" 0.0
        let initial = run { settings with PoolCount = 1; SortersPerPool = 1; Generations = 0 } mutator models tests |> Array.exactlyOne
        let rootPool = initial.Pools[0]
        let mutable parent = rootPool.Members[0]
        let count = 10000
        let births = Array.init count (fun generation ->
            let childId = SorterPoolGenealogy.makeMemberId parent.Id 0 (SorterModelMutator.getId mutator)
            let birth : sorterPoolBirth = { Id = childId; ParentId = parent.Id; BirthMutationIndex = 0; Birthday = generation }
            parent <- { parent with Id = childId; ParentId = Some parent.Id; Birthday = generation
                                    Model = SorterModelMutator.makeMutantSorterModelFromIndexAndMod mutator parent.Model (UMX.tag 0) (UMX.tag parent.MutationMod) }
            birth)
        let pool = { rootPool with Members = [|parent|] } |> SorterPoolGenealogy.retain births
        let current = { initial with Generation = count; Pools = [|pool|] } |> restore
        let lineage = SorterPoolGenealogy.reconstructLineage mutator initial current 0 parent.Id
        Assert.Equal(count + 1, lineage.Length)
        Assert.Equal<byte>(modelBytes parent.Model, modelBytes (Array.last lineage).Model)

    [<Fact>]
    let ``v2 snapshots remain readable and resume starts genealogy at the legacy checkpoint`` () =
        let models, tests, mutator = fixture "Msce" "" 0.4
        let saved = run settings mutator models tests
        let dto = SorterPoolSetDto.fromDomain saved[2]
        let legacy : legacyGenealogySetDto =
            { Version = 2; Generation = dto.Generation; TestsId = dto.TestsId
              Pools = dto.Pools |> Array.map (fun pool -> { Id = pool.Id; RawCeLength = pool.RawCeLength; Members = pool.Members }) }
        let loaded = legacy |> MessagePackSetup.serialize |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
        Assert.All(loaded.Pools, fun pool -> Assert.True(pool.Genealogy.IsNone))
        let result = StandardSgd.resumeObserved ignore (ParallelOptions()) { settings with Generations = 3 } mutator loaded tests
        Assert.Equal(2, result.Pools[0].Genealogy.Value.BaseGeneration)
        for survivor in result.Pools[0].Members do
            Assert.Equal(2, (SorterPoolGenealogy.reconstructLineage mutator loaded result 0 survivor.Id).Length)
        Assert.Equal<byte>(bytes result, bytes (restore result))
