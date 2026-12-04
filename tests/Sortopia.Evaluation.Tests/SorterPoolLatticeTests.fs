namespace Sortopia.Evaluation.Tests

open System
open FSharp.UMX
open MessagePack
open Xunit
open Sortopia.Core
open Sortopia.Core.Serialization
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Models.Sorting.Simple.Ce
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd
open Sortopia.Evaluation.Serialization

// The actual pre-lattice v3 wire shape has four set fields.
[<MessagePackObject>]
type legacyLatticeSetDto = {
    [<Key(0)>] Version: int
    [<Key(1)>] Generation: int
    [<Key(2)>] TestsId: Guid
    [<Key(3)>] Pools: sorterPoolDto array
}

[<MessagePackObject>]
type legacyUnboundedLatticeDto = {
    [<Key(0)>] Dimension: int
    [<Key(1)>] Positions: sorterPoolPositionDto array
}

[<MessagePackObject>]
type legacyUnboundedLatticeSetDto = {
    [<Key(0)>] Version: int
    [<Key(1)>] Generation: int
    [<Key(2)>] TestsId: Guid
    [<Key(3)>] Pools: sorterPoolDto array
    [<Key(4)>] Lattice: legacyUnboundedLatticeDto option
}

module SorterPoolLatticeTests =
    let private sourceWithPoolCount count : sorterPoolSet =
        let pools: sorterPool array = Array.init count (fun index ->
            let id = GuidUtils.guidFromObjs [box "lattice"; box index]
            let model = msce.create (UMX.tag id) 4<channelCount> [||] [|1|] |> simpleSorterModel.Msce |> sorterModel.Simple
            let evaluation = sorterEvalV1.create (UMX.tag id) (UMX.tag "all") 4<channelCount> 0<sortableCount> (UMX.tag 0)
                                (UMX.tag 0) 1<stageLength> (UMX.tag 1) (UMX.tag false) 0<stageCrossings> (UMX.tag 0) |> sorterEval.V1
            { Id = UMX.tag id; RawCeLength = 1; Genealogy = None
              Members = [|{ Id = UMX.tag id; Model = model; Evaluation = evaluation; MutationIndex = 0; MutationMod = 0
                            Birthday = 0; ParentId = None; History = SorterPoolHistory.empty }|] })
        { Generation = 0; TestsId = UMX.tag (Guid.NewGuid()); Pools = pools; Lattice = None; MigrationLog = None }

    let private source () = sourceWithPoolCount 3

    let private placeAt lengths coordinates =
        let value = sourceWithPoolCount (Array.length coordinates)
        let positions = Array.map2 (fun (pool: sorterPool) coords -> pool.Id, latticePoint.create coords) value.Pools coordinates |> Map.ofArray
        SorterPoolSet.withLattice lengths positions value

    let private place dimension (value: sorterPoolSet) =
        let positions = value.Pools |> Array.mapi (fun index pool ->
            pool.Id, latticePoint.create (Array.init dimension (fun axis -> index * 10 - axis))) |> Map.ofArray
        SorterPoolSet.withLattice (Array.init dimension (fun axis -> 31 + axis)) positions value

    let private bytes value = value |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
    let private restore value = bytes value |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain

    [<Fact>]
    let ``lattice count includes empty sites and survives selection and persistence`` () =
        let value = placeAt [|4; 6|] [| [|0; 0|]; [|1; 0|]; [|0; 1|] |]
        Assert.Equal(24I, value.Lattice.Value.Count)
        Assert.Equal(3, value.Lattice.Value.Positions.Count)
        let selected = InitialPoolSelection.selectSet InitialPoolSelection.defaultValue 1 value |> restore
        Assert.Equal(24I, selected.Lattice.Value.Count)
        Assert.Equal(1, selected.Lattice.Value.Positions.Count)

    [<Theory>]
    [<InlineData(1, 7, "7")>]
    [<InlineData(3, 1, "1")>]
    [<InlineData(2, 65536, "4294967296")>]
    [<InlineData(3, 2097152, "9223372036854775808")>]
    let ``lattice count handles singleton axes and exceeds fixed integer ranges`` dimension length expected =
        let value = placeAt (Array.create dimension length) [|Array.zeroCreate dimension|]
        Assert.Equal(bigint.Parse expected, value.Lattice.Value.Count)

    [<Theory>]
    [<InlineData(1)>]
    [<InlineData(2)>]
    [<InlineData(5)>]
    let ``toroidal lattice maps positions by identity and preserves unequal lengths through persistence`` dimension =
        let value = source () |> place dimension
        Assert.Equal(UMX.tag<latticeDimension> dimension, value.Lattice.Value.Dimension)
        Assert.Equal<int>(Array.init dimension (fun axis -> 31 + axis), value.Lattice.Value.Lengths)
        let reordered = { value with Pools = Array.rev value.Pools } |> SorterPoolSet.validate
        Assert.Equal(value.Lattice, reordered.Lattice)
        for pool in value.Pools do
            Assert.Equal(Some value.Lattice.Value.Positions[pool.Id], SorterPoolSet.tryGetPosition pool.Id reordered)
        Assert.Equal(None, SorterPoolSet.tryGetPosition (UMX.tag (Guid.NewGuid())) value)
        let restored = restore reordered
        Assert.Equal(reordered, restored)
        Assert.Equal<byte>(bytes reordered, bytes restored)
        Assert.Equal(value.Lattice, (SorterPoolSet.toV1 value).Lattice)

    [<Fact>]
    let ``each axis wraps at its own boundary in both directions`` () =
        let value = source ()
        let input = [| [|-1; 6|]; [|4; -1|]; [|5; 13|] |]
        let positions = Array.map2 (fun (pool: sorterPool) coords -> pool.Id, latticePoint.create coords) value.Pools input |> Map.ofArray
        let mapped = SorterPoolSet.withLattice [|4; 6|] positions value
        let expected = [| [|3; 0|]; [|0; 5|]; [|1; 1|] |]
        Array.iter2 (fun (pool: sorterPool) coords -> Assert.Equal(latticePoint.create coords, mapped.Lattice.Value.Positions[pool.Id])) value.Pools expected
        Assert.Equal(latticePoint.create [|0; 0|], SorterPoolLattice.wrapPoint [|4; 6|] (latticePoint.create [|-8; -12|]))

    [<Fact>]
    let ``wrapping handles extreme integers and singleton axes without overflow`` () =
        let wrapped = SorterPoolLattice.wrapPoint [|Int32.MaxValue; 1; 2|] (latticePoint.create [|Int32.MinValue; Int32.MaxValue; -1|])
        Assert.Equal(latticePoint.create [|Int32.MaxValue - 1; 0; 1|], wrapped)
        let value = source ()
        let positions = value.Pools |> Array.mapi (fun index pool -> pool.Id, latticePoint.create [|-1; index; 7|]) |> Map.ofArray
        let mapped = SorterPoolSet.withLattice [|1; 3; 1|] positions value |> restore
        value.Pools |> Array.iteri (fun index pool -> Assert.Equal(latticePoint.create [|0; index; 0|], mapped.Lattice.Value.Positions[pool.Id]))

    [<Fact>]
    let ``positions that coincide after wrapping are rejected`` () =
        let value = source ()
        let positions = value.Pools |> Array.mapi (fun index pool -> pool.Id, latticePoint.create [|index; 0|]) |> Map.ofArray
        Assert.Throws<ArgumentException>(fun () -> SorterPoolSet.withLattice [|2; 1|] positions value |> ignore) |> ignore
        let aliases = positions |> Map.add value.Pools[0].Id (latticePoint.create [|-1; 6|])
                                |> Map.add value.Pools[1].Id (latticePoint.create [|3; 0|])
        Assert.Throws<ArgumentException>(fun () -> SorterPoolSet.withLattice [|4; 6|] aliases value |> ignore) |> ignore

    [<Fact>]
    let ``construction and DTO conversion copy lengths and positions`` () =
        let value = source ()
        let lengths = [|4; 6|]
        let positions = value.Pools |> Array.mapi (fun index pool -> pool.Id, latticePoint.create [|index; 0|]) |> Map.ofArray
        let mapped = SorterPoolSet.withLattice lengths positions value
        lengths[0] <- 1
        positions[value.Pools[0].Id].Coords[0] <- 3
        let dto = SorterPoolSetDto.fromDomain mapped
        dto.Lattice.Value.Lengths[0] <- 5
        dto.Lattice.Value.Positions[0].Coordinates[1] <- 1
        Assert.Equal<int>([|4; 6|], mapped.Lattice.Value.Lengths)
        Assert.Equal(latticePoint.create [|0; 0|], mapped.Lattice.Value.Positions[value.Pools[0].Id])

    [<Fact>]
    let ``unmapped pools remain optional and a mapping can be removed`` () =
        let value = source ()
        Assert.Equal(None, (restore value).Lattice)
        Assert.Equal(None, SorterPoolSet.tryGetPosition value.Pools[0].Id value)
        Assert.Equal(value, value |> place 2 |> SorterPoolSet.withoutLattice)

    [<Fact>]
    let ``duplicate coordinates are rejected even when a point has a stale cached hash`` () =
        let value = source () |> place 2
        let first, second = value.Lattice.Value.Positions[value.Pools[0].Id], value.Lattice.Value.Positions[value.Pools[1].Id]
        Array.Copy(first.Coords, second.Coords, first.Dimension)
        Assert.Throws<ArgumentException>(fun () -> SorterPoolSet.validate value |> ignore) |> ignore

    [<Theory>]
    [<InlineData("empty lengths")>]
    [<InlineData("zero length")>]
    [<InlineData("negative length")>]
    [<InlineData("null lengths")>]
    [<InlineData("wrong dimension")>]
    [<InlineData("negative coordinate")>]
    [<InlineData("coordinate at length")>]
    [<InlineData("missing pool")>]
    [<InlineData("extra pool")>]
    [<InlineData("unknown pool")>]
    [<InlineData("duplicate point")>]
    [<InlineData("empty coordinates")>]
    [<InlineData("null point")>]
    [<InlineData("null map")>]
    [<InlineData("null lattice")>]
    let ``invalid pool placements are rejected at domain and persistence boundaries`` failure =
        let value = source () |> place 2
        let lattice = value.Lattice.Value
        let id, other = value.Pools[0].Id, value.Pools[1].Id
        let changed =
            match failure with
            | "empty lengths" -> { lattice with Lengths = [||] }
            | "zero length" -> { lattice with Lengths = [|0; 32|] }
            | "negative length" -> { lattice with Lengths = [|31; -1|] }
            | "null lengths" -> { lattice with Lengths = null }
            | "wrong dimension" -> { lattice with Lengths = [|31; 32; 33|] }
            | "negative coordinate" -> { lattice with Positions = Map.add id (latticePoint.create [|-1; 0|]) lattice.Positions }
            | "coordinate at length" -> { lattice with Positions = Map.add id (latticePoint.create [|31; 0|]) lattice.Positions }
            | "missing pool" -> { lattice with Positions = Map.remove id lattice.Positions }
            | "extra pool" -> { lattice with Positions = Map.add (UMX.tag (Guid.NewGuid())) (latticePoint.create [|50; 50|]) lattice.Positions }
            | "unknown pool" -> { lattice with Positions = lattice.Positions |> Map.remove id |> Map.add (UMX.tag (Guid.NewGuid())) lattice.Positions[id] }
            | "duplicate point" -> { lattice with Positions = Map.add id lattice.Positions[other] lattice.Positions }
            | "empty coordinates" -> { lattice with Positions = Map.add id (latticePoint.create [||]) lattice.Positions }
            | "null point" -> { lattice with Positions = Map.add id Unchecked.defaultof<latticePoint> lattice.Positions }
            | "null map" -> { lattice with Positions = Unchecked.defaultof<_> }
            | _ -> Unchecked.defaultof<_>
        let invalid = { value with Lattice = Some changed }
        Assert.Throws<ArgumentException>(fun () -> SorterPoolSet.validate invalid |> ignore) |> ignore
        Assert.Throws<ArgumentException>(fun () -> bytes invalid |> ignore) |> ignore

    [<Theory>]
    [<InlineData("duplicate id")>]
    [<InlineData("duplicate point")>]
    [<InlineData("missing pool")>]
    [<InlineData("null coordinates")>]
    [<InlineData("wrong dimension")>]
    [<InlineData("missing lengths")>]
    [<InlineData("zero length")>]
    [<InlineData("negative coordinate")>]
    [<InlineData("coordinate at length")>]
    let ``malformed lattice payloads are rejected on read`` failure =
        let dto = source () |> place 2 |> SorterPoolSetDto.fromDomain
        let lattice = dto.Lattice.Value
        let positions = Array.copy lattice.Positions
        let changed =
            match failure with
            | "duplicate id" -> positions[1] <- { positions[1] with PoolId = positions[0].PoolId }; lattice
            | "duplicate point" -> positions[1] <- { positions[1] with Coordinates = positions[0].Coordinates }; lattice
            | "missing pool" -> { lattice with Positions = positions[1..] }
            | "null coordinates" -> positions[1] <- { positions[1] with Coordinates = null }; lattice
            | "missing lengths" -> { lattice with Lengths = null }
            | "zero length" -> { lattice with Lengths = [|31; 0|] }
            | "negative coordinate" -> positions[1] <- { positions[1] with Coordinates = [|-1; 0|] }; lattice
            | "coordinate at length" -> positions[1] <- { positions[1] with Coordinates = [|31; 0|] }; lattice
            | _ -> { lattice with Dimension = 0 }
        let changed = if failure = "missing pool" then changed else { changed with Positions = positions }
        let payload = { dto with Lattice = Some changed } |> MessagePackSetup.serialize |> MessagePackSetup.deserialize<sorterPoolSetDto>
        Assert.Throws<ArgumentException>(fun () -> SorterPoolSetDto.toDomain payload |> ignore) |> ignore

    [<Fact>]
    let ``v3 snapshots without a lattice field remain readable`` () =
        let value = source ()
        let dto = SorterPoolSetDto.fromDomain value
        let legacy: legacyLatticeSetDto = { Version = 3; Generation = dto.Generation; TestsId = dto.TestsId; Pools = dto.Pools }
        let restored = legacy |> MessagePackSetup.serialize |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
        Assert.Equal(value, restored)

    [<Theory>]
    [<InlineData(false)>]
    [<InlineData(true)>]
    let ``v4 snapshots remain readable only when no unbounded lattice needs lengths`` mapped =
        let value = source ()
        let dto = value |> place 2 |> SorterPoolSetDto.fromDomain
        let legacy: legacyUnboundedLatticeSetDto = {
            Version = 4; Generation = dto.Generation; TestsId = dto.TestsId; Pools = dto.Pools
            Lattice = if mapped then Some { Dimension = 2; Positions = dto.Lattice.Value.Positions } else None }
        let restored = legacy |> MessagePackSetup.serialize |> MessagePackSetup.deserialize<sorterPoolSetDto>
        if mapped then
            let error = Assert.Throws<ArgumentException>(fun () -> SorterPoolSetDto.toDomain restored |> ignore)
            Assert.Contains("explicit toroidal lengths", error.Message)
        else Assert.Equal(value, SorterPoolSetDto.toDomain restored)

    [<Fact>]
    let ``pool set selection retains exactly the selected pool positions`` () =
        let value = source () |> place 3
        for count in [1; 2; 3] do
            let selected = InitialPoolSelection.selectSet InitialPoolSelection.defaultValue count value |> SorterPoolSet.validate
            Assert.Equal(count, selected.Lattice.Value.Positions.Count)
            Assert.Equal(3<latticeDimension>, selected.Lattice.Value.Dimension)
            Assert.Equal<int>(value.Lattice.Value.Lengths, selected.Lattice.Value.Lengths)
            for pool in selected.Pools do
                Assert.Equal(value.Lattice.Value.Positions[pool.Id], selected.Lattice.Value.Positions[pool.Id])

    [<Theory>]
    [<InlineData(1)>]
    [<InlineData(2)>]
    [<InlineData(5)>]
    let ``neighbors include both directions on every axis and wrap unequal boundaries`` dimension =
        let lengths = Array.init dimension (fun axis -> axis + 4)
        let origin = Array.zeroCreate dimension
        let adjacent = [| for axis in 0 .. dimension - 1 do
                             for coordinate in [1; lengths[axis] - 1] do
                                 let point = Array.copy origin
                                 point[axis] <- coordinate
                                 yield point |]
        let value = placeAt lengths (Array.append [|origin|] adjacent)
        let before = bytes value
        let neighbors = SorterPoolSet.getNeighbors value.Pools[0].Id value
        Assert.Equal<sorterPool>(value.Pools[1..], neighbors)
        for neighbor in neighbors do
            Assert.Contains(value.Pools[0], SorterPoolSet.getNeighbors neighbor.Id value)
        Assert.Equal<byte>(before, bytes value)

    [<Fact>]
    let ``interior neighbors exclude diagonals and distant pools`` () =
        let value = placeAt [|5; 7|] [| [|2; 3|]; [|1; 3|]; [|3; 3|]; [|2; 2|]; [|2; 4|]; [|3; 4|]; [|4; 3|] |]
        Assert.Equal<sorterPool>(value.Pools[1..4], SorterPoolSet.getNeighbors value.Pools[0].Id value)

    [<Fact>]
    let ``sparse neighbors ignore empty sites without jumping to the next occupied site`` () =
        let value = placeAt [|5; 7|] [| [|0; 0|]; [|4; 0|]; [|0; 2|]; [|4; 6|] |]
        Assert.Equal<sorterPool>([|value.Pools[1]|], SorterPoolSet.getNeighbors value.Pools[0].Id value)
        let selected = { value with Pools = [|value.Pools[0]; value.Pools[2]|]
                                    Lattice = value.Lattice |> Option.map (SorterPoolLattice.restrict [value.Pools[0].Id; value.Pools[2].Id]) }
                      |> SorterPoolSet.validate
        Assert.Empty(SorterPoolSet.getNeighbors selected.Pools[0].Id selected)

    [<Fact>]
    let ``length one and two axes exclude self and duplicate neighbors`` () =
        let value = placeAt [|1; 2; 2|] [| [|0; 0; 0|]; [|0; 1; 0|]; [|0; 0; 1|]; [|0; 1; 1|] |]
        Assert.Equal<sorterPool>(value.Pools[1..2], SorterPoolSet.getNeighbors value.Pools[0].Id value)
        let singleton = placeAt [|1; 1; 1|] [|[|0; 0; 0|]|]
        Assert.Empty(SorterPoolSet.getNeighbors singleton.Pools[0].Id singleton)

    [<Fact>]
    let ``neighbors handle maximum axis lengths without overflow`` () =
        let value = placeAt [|Int32.MaxValue|] [| [|0|]; [|Int32.MaxValue - 1|]; [|1|]; [|Int32.MaxValue - 2|] |]
        Assert.Equal<sorterPool>(value.Pools[1..2], SorterPoolSet.getNeighbors value.Pools[0].Id value)
        Assert.Equal<sorterPool>([|value.Pools[0]; value.Pools[3]|], SorterPoolSet.getNeighbors value.Pools[1].Id value)

    [<Fact>]
    let ``neighbor lookup returns no pools for unmapped or unknown identities`` () =
        let value = source ()
        Assert.Empty(SorterPoolSet.getNeighbors value.Pools[0].Id value)
        Assert.Empty(SorterPoolSet.getNeighbors (UMX.tag (Guid.NewGuid())) (value |> place 2))

    [<Fact>]
    let ``neighbors follow pool order and survive snapshot persistence`` () =
        let value = placeAt [|4; 6|] [| [|0; 0|]; [|3; 0|]; [|0; 5|] |]
        let reordered = { value with Pools = Array.rev value.Pools } |> restore
        Assert.Equal<sorterPool>(reordered.Pools[0..1], SorterPoolSet.getNeighbors value.Pools[0].Id reordered)

    [<Theory>]
    [<InlineData(3, 0, 0)>]
    [<InlineData(-1, 6, 0)>]
    [<InlineData(7, -12, 0)>]
    [<InlineData(0, 5, 1)>]
    [<InlineData(4, -1, 1)>]
    [<InlineData(-7, 13, 2)>]
    let ``pool lookup wraps signed coordinates independently without changing the inputs`` x y poolIndex =
        let value = placeAt [|4; 6|] [| [|3; 0|]; [|0; 5|]; [|1; 1|] |]
        let point = latticePoint.create [|x; y|]
        let before = bytes value
        let found = SorterPoolSet.tryGetPoolAt point value
        Assert.Same(value.Pools[poolIndex], found.Value)
        Assert.Equal<int>([|x; y|], point.Coords)
        Assert.Equal<byte>(before, bytes value)

    [<Fact>]
    let ``pool lookup returns None for empty sites and unmapped sets`` () =
        let value = placeAt [|4; 6|] [| [|3; 0|]; [|0; 5|]; [|1; 1|] |]
        for coords in [ [|2; 2|]; [|6; -4|]; [|-2; 8|] ] do
            Assert.Equal(None, SorterPoolSet.tryGetPoolAt (latticePoint.create coords) value)
        Assert.Equal(None, SorterPoolSet.tryGetPoolAt (latticePoint.create [|3; 0|]) (SorterPoolSet.withoutLattice value))

    [<Fact>]
    let ``pool lookup handles singleton axes and extreme integer coordinates`` () =
        let value = placeAt [|Int32.MaxValue; 1; 2|] [| [|Int32.MaxValue - 1; 0; 1|]; [|0; 0; 0|] |]
        let negative = latticePoint.create [|Int32.MinValue; Int32.MaxValue; -1|]
        let multiples = latticePoint.create [|Int32.MaxValue; Int32.MinValue; Int32.MinValue|]
        Assert.Equal(Some value.Pools[0], SorterPoolSet.tryGetPoolAt negative value)
        Assert.Equal(Some value.Pools[1], SorterPoolSet.tryGetPoolAt multiples value)

    [<Fact>]
    let ``pool lookup rejects invalid point dimensions on a mapped set`` () =
        let value = source () |> place 2
        let invalid = [ latticePoint.create [||]; latticePoint.create [|0|]; latticePoint.create [|0; 0; 0|]; Unchecked.defaultof<latticePoint> ]
        for point in invalid do
            Assert.Throws<ArgumentException>(fun () -> SorterPoolSet.tryGetPoolAt point value |> ignore) |> ignore

    [<Fact>]
    let ``pool lookup follows identity after reordering and persistence`` () =
        let value = placeAt [|4; 6|] [| [|3; 0|]; [|0; 5|]; [|1; 1|] |]
        let reordered = { value with Pools = Array.rev value.Pools } |> restore
        Assert.Equal(Some value.Pools[0], SorterPoolSet.tryGetPoolAt (latticePoint.create [|-1; 0|]) reordered)

    [<Fact>]
    let ``pool lookup compares coordinates even when a stored point has a stale cached hash`` () =
        let value = placeAt [|4; 6|] [| [|3; 0|]; [|0; 5|]; [|1; 1|] |]
        value.Lattice.Value.Positions[value.Pools[0].Id].Coords[1] <- 2
        SorterPoolSet.validate value |> ignore
        Assert.Equal(Some value.Pools[0], SorterPoolSet.tryGetPoolAt (latticePoint.create [|-1; 8|]) value)
