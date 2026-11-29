namespace Sortopia.Evaluation.Serialization

open System
open MessagePack
open FSharp.UMX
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

[<MessagePackObject>]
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
type sorterPoolSetDto = {
    [<Key(0)>] Version: int
    [<Key(1)>] Generation: int
    [<Key(2)>] TestsId: Guid
    [<Key(3)>] Pools: sorterPoolDto array
}

module SorterPoolSetDto =
    let private genealogyFromDomain (value: sorterPoolGenealogy) : sorterPoolGenealogyDto =
        { Version = value.Version; BaseGeneration = value.BaseGeneration; BaseFingerprint = value.BaseFingerprint
          MutatorId = %value.MutatorId; MutationMod = value.MutationMod; Roots = value.Roots |> Array.map UMX.untag
          Births = value.Births |> Array.map (fun birth -> {
              Id = %birth.Id; ParentId = %birth.ParentId; BirthMutationIndex = birth.BirthMutationIndex; Birthday = birth.Birthday }) }

    let private genealogyToDomain (value: sorterPoolGenealogyDto) : sorterPoolGenealogy =
        if isNull (box value) || isNull value.Roots || isNull value.Births || value.Births |> Array.exists (box >> isNull) then
            invalidArg "dto" "Invalid survivor genealogy payload."
        { Version = value.Version; BaseGeneration = value.BaseGeneration; BaseFingerprint = value.BaseFingerprint
          MutatorId = UMX.tag value.MutatorId; MutationMod = value.MutationMod; Roots = value.Roots |> Array.map UMX.tag
          Births = value.Births |> Array.map (fun birth -> {
              Id = UMX.tag birth.Id; ParentId = UMX.tag birth.ParentId; BirthMutationIndex = birth.BirthMutationIndex; Birthday = birth.Birthday }) }

    let fromDomain (value: sorterPoolSet) : sorterPoolSetDto =
        let value = SorterPoolSet.validate value |> SorterPoolSet.toV1
        { Version = 3; Generation = value.Generation; TestsId = %value.TestsId
          Pools = value.Pools |> Array.map (fun pool -> {
              Id = %pool.Id; RawCeLength = pool.RawCeLength
              Genealogy = pool.Genealogy |> Option.map genealogyFromDomain
              Members = pool.Members |> Array.map (fun m -> {
                  Id = %m.Id; Model = SorterModelDto.fromDomain m.Model; MutationIndex = m.MutationIndex
                  MutationMod = m.MutationMod; Birthday = m.Birthday; ParentId = m.ParentId |> Option.map UMX.untag; Evaluation = SorterEvalDto.fromDomain m.Evaluation }) }) }

    let toDomain (dto: sorterPoolSetDto) : sorterPoolSet =
        if isNull (box dto) || (dto.Version <> 2 && dto.Version <> 3) || isNull dto.Pools then
            invalidArg "dto" "Unsupported or invalid SGD pool payload."
        { Generation = dto.Generation; TestsId = UMX.tag dto.TestsId
          Pools = dto.Pools |> Array.map (fun pool -> {
              Id = UMX.tag pool.Id; RawCeLength = pool.RawCeLength
              Genealogy = if dto.Version = 2 then None else pool.Genealogy |> Option.map genealogyToDomain
              Members = pool.Members |> Array.map (fun m -> {
                  Id = UMX.tag m.Id; Model = SorterModelDto.toDomain m.Model; MutationIndex = m.MutationIndex
                  MutationMod = m.MutationMod; Birthday = m.Birthday; ParentId = m.ParentId |> Option.map UMX.tag; Evaluation = SorterEvalDto.toDomain m.Evaluation }) }) }
        |> SorterPoolSet.validate
        |> SorterPoolSet.toV1
