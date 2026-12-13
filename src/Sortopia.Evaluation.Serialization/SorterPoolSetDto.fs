namespace Sortopia.Evaluation.Serialization

open System
open MessagePack
open FSharp.UMX
open Sortopia.Permutations
open Sortopia.Evaluation
open Sortopia.Models.Sorting.Serialization
open Sortopia.Evaluation.Sgd

[<MessagePackObject>]
type sorterPoolMemberDto = {
    [<Key(0)>] Id: Guid
    [<Key(1)>] Model: sorterModelDto
    [<Key(2)>] MutationIndex: int
    [<Key(3)>] MutationMod: int
    [<Key(4)>] Birthday: int
    [<Key(5)>] ParentId: Guid option
    [<Key(6)>] Evaluation: sorterEvalDto
    [<Key(7)>] Lifespan: int
}

[<Struct; MessagePackObject>]
type sorterPoolBirthDto = {
    [<Key(0)>] Id: Guid
    [<Key(1)>] ParentId: Guid
    [<Key(2)>] BirthMutationIndex: int
    [<Key(3)>] Birthday: int
}

[<MessagePackObject>]
type sorterPoolGenealogyDto = {
    [<Key(0)>] Version: int
    [<Key(1)>] BaseGeneration: int
    [<Key(2)>] BaseFingerprint: Guid
    [<Key(3)>] MutatorId: Guid
    [<Key(4)>] MutationMod: int
    [<Key(5)>] Roots: Guid array
    [<Key(6)>] Births: sorterPoolBirthDto array
}

[<MessagePackObject>]
type sorterPoolDto = {
    [<Key(0)>] Id: Guid
    [<Key(1)>] RawCeLength: int
    [<Key(2)>] Members: sorterPoolMemberDto array
    [<Key(3)>] Genealogy: sorterPoolGenealogyDto option
}

[<MessagePackObject>]
type sorterPoolPositionDto = {
    [<Key(0)>] PoolId: Guid
    [<Key(1)>] Coordinates: int array
}

[<MessagePackObject>]
type sorterPoolLatticeDto = {
    [<Key(0)>] Dimension: int
    [<Key(1)>] Positions: sorterPoolPositionDto array
    [<Key(2)>] Lengths: int array
}

[<MessagePackObject>]
type sorterPoolSetDto = {
    [<Key(0)>] Version: int
    [<Key(1)>] Generation: int
    [<Key(2)>] TestsId: Guid
    [<Key(3)>] Pools: sorterPoolDto array
    [<Key(4)>] Lattice: sorterPoolLatticeDto option
}

module SorterPoolLatticeDto =
    let fromDomain (value: sorterPoolLattice) : sorterPoolLatticeDto =
        { Dimension = int value.Dimension; Lengths = value.Lengths |> Array.map int
          Positions = value.Positions |> Map.toArray |> Array.map (fun (id, point) ->
              { PoolId = %id; Coordinates = point.Coords |> Array.map int }) }

    let toDomain (dto: sorterPoolLatticeDto) : sorterPoolLattice =
        if isNull (box dto) || isNull dto.Positions || isNull dto.Lengths || dto.Dimension <> dto.Lengths.Length then
            invalidArg "dto" "Invalid toroidal pool lattice dimensions or lengths."
        let ids = System.Collections.Generic.HashSet<Guid>()
        let positions = dto.Positions |> Array.map (fun position ->
            if isNull (box position) || isNull position.Coordinates || not (ids.Add position.PoolId) then
                invalidArg "dto" "Invalid or duplicate pool lattice identity."
            UMX.tag position.PoolId, latticePoint.create (position.Coordinates |> Array.map UMX.tag)) |> Map.ofArray
        { sorterPoolLattice.Lengths = dto.Lengths |> Array.map UMX.tag; Positions = positions }
        |> SorterPoolLattice.validate (positions |> Map.keys)

    let fromSnapshot version lattice =
        if version < 4 then None
        elif version = 4 && Option.isSome lattice then
            invalidArg "dto" "Version 4 pool lattices are unbounded. Supply explicit toroidal lengths to migrate their positions."
        else lattice |> Option.map toDomain

module SorterPoolSetDto =
    [<Literal>]
    let currentVersion = 8

    let private genealogyFromDomain (roots: Guid<sorterPoolMemberId> array, births: sorterPoolBirth array) (value: sorterPoolGenealogy) : sorterPoolGenealogyDto =
        { Version = int value.Version; BaseGeneration = int value.BaseGeneration; BaseFingerprint = %value.BaseFingerprint
          MutatorId = %value.MutatorId; MutationMod = int value.MutationMod; Roots = roots |> Array.map UMX.untag
          Births = births |> Array.map (fun birth -> {
              Id = %birth.Id; ParentId = %birth.ParentId; BirthMutationIndex = int birth.BirthMutationIndex; Birthday = int birth.Birthday }) }

    let private genealogyToDomain (value: sorterPoolGenealogyDto) : sorterPoolGenealogy =
        if isNull (box value) || isNull value.Roots || isNull value.Births then
            invalidArg "dto" "Invalid survivor genealogy payload."
        { Version = UMX.tag value.Version; BaseGeneration = UMX.tag value.BaseGeneration; BaseFingerprint = UMX.tag value.BaseFingerprint
          MutatorId = UMX.tag value.MutatorId; MutationMod = UMX.tag value.MutationMod }

    let fromDomain (value: sorterPoolSet) : sorterPoolSetDto =
        let histories = SorterPoolSet.flatten value
        let value = SorterPoolSet.toV1 value
        { Version = currentVersion; Generation = int value.Generation; TestsId = %value.TestsId
          Lattice = value.Lattice |> Option.map SorterPoolLatticeDto.fromDomain
          Pools = value.Pools |> Array.mapi (fun index pool -> {
              Id = %pool.Id; RawCeLength = int pool.RawCeLength
              Genealogy = pool.Genealogy |> Option.map (fun genealogy -> genealogyFromDomain histories[index].Value genealogy)
              Members = pool.Members |> Array.map (fun m -> {
                  Id = %m.Id; Model = SorterModelDto.fromDomain m.Model; MutationIndex = int m.MutationIndex
                  MutationMod = int m.MutationMod; Birthday = int m.Birthday; Lifespan = int m.Lifespan
                  ParentId = m.ParentId |> Option.map UMX.untag; Evaluation = SorterEvalDto.fromDomain m.Evaluation }) }) }

    let toDomain (dto: sorterPoolSetDto) : sorterPoolSet =
        if isNull (box dto) || dto.Version < 2 || dto.Version > currentVersion || isNull dto.Pools then
            invalidArg "dto" "Unsupported or invalid SGD pool payload."
        { Generation = UMX.tag dto.Generation; TestsId = UMX.tag dto.TestsId
          Lattice = SorterPoolLatticeDto.fromSnapshot dto.Version dto.Lattice
          Pools = dto.Pools |> Array.map (fun pool ->
            let restored: sorterPool = {
              Id = UMX.tag pool.Id; RawCeLength = UMX.tag pool.RawCeLength
              Genealogy = if dto.Version = 2 then None else pool.Genealogy |> Option.map genealogyToDomain
              Members = pool.Members |> Array.map (fun m -> {
                  Id = UMX.tag m.Id; Model = SorterModelDto.toDomain m.Model; MutationIndex = UMX.tag m.MutationIndex
                  MutationMod = UMX.tag m.MutationMod; Birthday = UMX.tag m.Birthday
                  Lifespan = if dto.Version < 8 then 0<generation> else UMX.tag m.Lifespan
                  ParentId = m.ParentId |> Option.map UMX.tag; Evaluation = SorterEvalDto.toDomain m.Evaluation
                  History = SorterPoolHistory.empty }) }
            match restored.Genealogy with
            | None -> restored
            | Some _ ->
                let genealogy = pool.Genealogy.Value
                SorterPoolGenealogy.restore (genealogy.Roots |> Array.map UMX.tag)
                    (genealogy.Births |> Array.map (fun b -> { sorterPoolBirth.Id = UMX.tag b.Id; ParentId = UMX.tag b.ParentId; Birthday = UMX.tag b.Birthday; BirthMutationIndex = UMX.tag b.BirthMutationIndex })) restored) }
        |> SorterPoolSet.validate
        |> SorterPoolSet.toV1
