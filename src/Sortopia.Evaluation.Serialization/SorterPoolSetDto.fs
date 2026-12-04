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
type sorterPoolMigrationEventDto = {
    [<Key(0)>] Generation: int
    [<Key(1)>] SourcePoolId: Guid
    [<Key(2)>] DestinationPoolId: Guid
    [<Key(3)>] MemberId: Guid
    [<Key(4)>] AlreadyPresent: bool
    [<Key(5)>] Retained: bool
}

[<MessagePackObject>]
type sorterPoolMigrationLogDto = {
    [<Key(0)>] BaseGeneration: int
    [<Key(1)>] Events: sorterPoolMigrationEventDto array
}

[<MessagePackObject>]
type sorterPoolSetDto = {
    [<Key(0)>] Version: int
    [<Key(1)>] Generation: int
    [<Key(2)>] TestsId: Guid
    [<Key(3)>] Pools: sorterPoolDto array
    [<Key(4)>] Lattice: sorterPoolLatticeDto option
    [<Key(5)>] MigrationLog: sorterPoolMigrationLogDto option
}

module SorterPoolMigrationLogDto =
    let fromDomain (value: sorterPoolMigrationLog) : sorterPoolMigrationLogDto =
        { BaseGeneration = value.BaseGeneration
          Events = value.Events |> List.rev |> List.map (fun event -> {
              Generation = event.Generation; SourcePoolId = %event.SourcePoolId; DestinationPoolId = %event.DestinationPoolId
              MemberId = %event.MemberId; AlreadyPresent = event.AlreadyPresent; Retained = event.Retained }) |> List.toArray }

    let toDomain (dto: sorterPoolMigrationLogDto) : sorterPoolMigrationLog =
        if isNull (box dto) || isNull dto.Events || dto.Events |> Array.exists (box >> isNull) then
            invalidArg "dto" "Invalid recorded migration payload."
        { BaseGeneration = dto.BaseGeneration
          Events = dto.Events |> Array.map (fun event -> {
              sorterPoolMigrationEvent.Generation = event.Generation; SourcePoolId = UMX.tag event.SourcePoolId
              DestinationPoolId = UMX.tag event.DestinationPoolId; MemberId = UMX.tag event.MemberId
              AlreadyPresent = event.AlreadyPresent; Retained = event.Retained }) |> Array.rev |> Array.toList }

module SorterPoolLatticeDto =
    let fromDomain (value: sorterPoolLattice) : sorterPoolLatticeDto =
        { Dimension = int value.Dimension; Lengths = Array.copy value.Lengths
          Positions = value.Positions |> Map.toArray |> Array.map (fun (id, point) ->
              { PoolId = %id; Coordinates = Array.copy point.Coords }) }

    let toDomain (dto: sorterPoolLatticeDto) : sorterPoolLattice =
        if isNull (box dto) || isNull dto.Positions || isNull dto.Lengths || dto.Dimension <> dto.Lengths.Length then
            invalidArg "dto" "Invalid toroidal pool lattice dimensions or lengths."
        let ids = System.Collections.Generic.HashSet<Guid>()
        let positions = dto.Positions |> Array.map (fun position ->
            if isNull (box position) || isNull position.Coordinates || not (ids.Add position.PoolId) then
                invalidArg "dto" "Invalid or duplicate pool lattice identity."
            UMX.tag position.PoolId, latticePoint.create position.Coordinates) |> Map.ofArray
        { sorterPoolLattice.Lengths = Array.copy dto.Lengths; Positions = positions }
        |> SorterPoolLattice.validate (positions |> Map.keys)

    let fromSnapshot version lattice =
        if version < 4 then None
        elif version = 4 && Option.isSome lattice then
            invalidArg "dto" "Version 4 pool lattices are unbounded. Supply explicit toroidal lengths to migrate their positions."
        else lattice |> Option.map toDomain

module SorterPoolSetDto =
    let private genealogyFromDomain (roots: Guid<sorterPoolMemberId> array, births: sorterPoolBirth array) (value: sorterPoolGenealogy) : sorterPoolGenealogyDto =
        { Version = value.Version; BaseGeneration = value.BaseGeneration; BaseFingerprint = value.BaseFingerprint
          MutatorId = %value.MutatorId; MutationMod = value.MutationMod; Roots = roots |> Array.map UMX.untag
          Births = births |> Array.map (fun birth -> {
              Id = %birth.Id; ParentId = %birth.ParentId; BirthMutationIndex = birth.BirthMutationIndex; Birthday = birth.Birthday }) }

    let private genealogyToDomain (value: sorterPoolGenealogyDto) : sorterPoolGenealogy =
        if isNull (box value) || isNull value.Roots || isNull value.Births then
            invalidArg "dto" "Invalid survivor genealogy payload."
        { Version = value.Version; BaseGeneration = value.BaseGeneration; BaseFingerprint = value.BaseFingerprint
          MutatorId = UMX.tag value.MutatorId; MutationMod = value.MutationMod }

    let fromDomain (value: sorterPoolSet) : sorterPoolSetDto =
        let histories = SorterPoolSet.flatten value
        let value = SorterPoolSet.toV1 value
        { Version = 6; Generation = value.Generation; TestsId = %value.TestsId
          Lattice = value.Lattice |> Option.map SorterPoolLatticeDto.fromDomain
          MigrationLog = value.MigrationLog |> Option.map SorterPoolMigrationLogDto.fromDomain
          Pools = value.Pools |> Array.mapi (fun index pool -> {
              Id = %pool.Id; RawCeLength = pool.RawCeLength
              Genealogy = pool.Genealogy |> Option.map (fun genealogy -> genealogyFromDomain histories[index].Value genealogy)
              Members = pool.Members |> Array.map (fun m -> {
                  Id = %m.Id; Model = SorterModelDto.fromDomain m.Model; MutationIndex = m.MutationIndex
                  MutationMod = m.MutationMod; Birthday = m.Birthday; ParentId = m.ParentId |> Option.map UMX.untag; Evaluation = SorterEvalDto.fromDomain m.Evaluation }) }) }

    let toDomain (dto: sorterPoolSetDto) : sorterPoolSet =
        if isNull (box dto) || dto.Version < 2 || dto.Version > 6 || isNull dto.Pools then
            invalidArg "dto" "Unsupported or invalid SGD pool payload."
        { Generation = dto.Generation; TestsId = UMX.tag dto.TestsId
          Lattice = SorterPoolLatticeDto.fromSnapshot dto.Version dto.Lattice
          MigrationLog = if dto.Version < 6 then None else dto.MigrationLog |> Option.map SorterPoolMigrationLogDto.toDomain
          Pools = dto.Pools |> Array.map (fun pool ->
            let restored: sorterPool = {
              Id = UMX.tag pool.Id; RawCeLength = pool.RawCeLength
              Genealogy = if dto.Version = 2 then None else pool.Genealogy |> Option.map genealogyToDomain
              Members = pool.Members |> Array.map (fun m -> {
                  Id = UMX.tag m.Id; Model = SorterModelDto.toDomain m.Model; MutationIndex = m.MutationIndex
                  MutationMod = m.MutationMod; Birthday = m.Birthday; ParentId = m.ParentId |> Option.map UMX.tag; Evaluation = SorterEvalDto.toDomain m.Evaluation
                  History = SorterPoolHistory.empty }) }
            match restored.Genealogy with
            | None -> restored
            | Some _ ->
                let genealogy = pool.Genealogy.Value
                SorterPoolGenealogy.restore (genealogy.Roots |> Array.map UMX.tag)
                    (genealogy.Births |> Array.map (fun b -> { sorterPoolBirth.Id = UMX.tag b.Id; ParentId = UMX.tag b.ParentId; Birthday = b.Birthday; BirthMutationIndex = b.BirthMutationIndex })) restored) }
        |> SorterPoolSet.validate
        |> SorterPoolSet.toV1
