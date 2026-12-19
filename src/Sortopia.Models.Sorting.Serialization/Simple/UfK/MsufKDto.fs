namespace Sortopia.Models.Sorting.Serialization.Simple.UfK

open System
open FSharp.UMX
open Sortopia.Core.Serialization
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Serialization
open Sortopia.Models.Sorting.Simple.UfK
open Sortopia.Permutations.Serialization
open Sortopia.Permutations.Serialization.RatesAndOps
open Sortopia.Permutations.Serialization.TwoOrbitUnfolder

type msufKStageDto = { Seed: permRsDto; Steps: twoOrbitUfStepDto array }
type msufKDto = { Id: Guid; Width: int; Prefix: int array; Stages: msufKStageDto array }
type packedMsufK20Dto = { Id: Guid; Prefix: int[]; StageCodes: byte[] }

module MsufKDto =
    let tryPack (model: msuf_k) =
        match model.TryGetPacked20() with
        | ValueSome bytes -> ValueSome { Id = %model.Id; Prefix = PrefixDto.encode model.Prefix; StageCodes = bytes }
        | ValueNone -> ValueNone

    let unpack (dto: packedMsufK20Dto) =
        msuf_k.fromPacked20 (UMX.tag dto.Id) (PrefixDto.decode dto.Prefix) dto.StageCodes

    let fromDomain (model: msuf_k) =
        { Id = %model.Id; Width = int model.ChannelCount; Prefix = PrefixDto.encode model.Prefix
          Stages = model.Stages |> Array.map (fun stage ->
              { Seed = PermRsDto.toPerm_RsDto stage.Seed
                Steps = Array.map TwoOrbitUnfolderStepDto.fromDomain stage.Steps }) }

    let toDomain (dto: msufKDto) =
        let stages = dto.Stages |> Array.map (fun stage ->
            msufKStage.create (PermRsDto.toPerm_Rs stage.Seed) (Array.map TwoOrbitUnfolderStepDto.toDomain stage.Steps))
        msuf_k.create (UMX.tag dto.Id) (UMX.tag dto.Width) (PrefixDto.decode dto.Prefix) stages

type msufKRandGenDto =
    { Rng: rngFactoryDto; Width: int; Prefix: int array; Length: int
      Seed: opsGenRatesDto; Unfolding: opsGenRatesDto }

module MsufKRandGenDto =
    let fromDomain (g: msufKRandGen) =
        { Rng = RngFactoryDto.fromDomain g.RngFactory; Width = int g.ChannelCount
          Prefix = PrefixDto.encode g.Prefix; Length = int g.StageLength
          Seed = OpsGenRatesDto.fromDomain g.SeedRates; Unfolding = OpsGenRatesDto.fromDomain g.UnfoldingRates }

    let toDomain (dto: msufKRandGenDto) =
        MsufKRandGen.create (RngFactoryDto.toDomain dto.Rng) (UMX.tag dto.Width)
            (PrefixDto.decode dto.Prefix) (UMX.tag dto.Length)
            (OpsGenRatesDto.toDomain dto.Seed) (OpsGenRatesDto.toDomain dto.Unfolding)

type msufKRandMutateDto =
    { Rng: rngFactoryDto; SeedRate: float; Rate: float; Ortho: float; Para: float
      SelfSym: float; Variant: string; SeedWeights: (float * float * float) option }

module MsufKRandMutateDto =
    let fromDomain (m: msufKRandMutate) =
        { Rng = RngFactoryDto.fromDomain m.RngFactory; SeedRate = m.SeedModificationRate
          Rate = m.ModificationRate; Ortho = m.OrthoRate; Para = m.ParaRate; SelfSym = m.SelfSymRate
          Variant = MutatorVariant.toString m.MutatorVariant
          SeedWeights = Some (m.SeedOrthoRate, m.SeedParaRate, m.SeedSelfSymRate) }

    let toDomain (dto: msufKRandMutateDto) =
        let unfolding = dto.Ortho, dto.Para, dto.SelfSym
        msufKRandMutate.createWithWeights (RngFactoryDto.toDomain dto.Rng) dto.SeedRate dto.Rate
            (defaultArg dto.SeedWeights unfolding) unfolding (MutatorVariant.fromString dto.Variant)
