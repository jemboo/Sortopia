namespace Sortopia.Models.Sorting.Simple.UfK

open System
open FSharp.UMX
open Sortopia.Core
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple

[<NoComparison>]
type msufKRandGen =
    private
        { id: Guid<sorterModelGenId>
          rng: rngFactory
          width: int<channelCount>
          prefix: ce array
          length: int<stageLength>
          k: int
          widths: int array
          seed: opsGenRates
          unfolding: opsGenRates }
    member x.Id = x.id
    member x.RngFactory = x.rng
    member x.ChannelCount = x.width
    member x.Prefix = Array.copy x.prefix
    member x.StageLength = x.length
    member x.CeLength = UMX.tag<ceLength> (int x.length * int x.width / 2)
    member x.K = x.k
    member x.SeedRates = x.seed
    member x.UnfoldingRates = x.unfolding
    member x.MakeSorterModelId index = CommonGen.makeSorterModelId x.id index

    member x.MakeSorterModelFromId (id: Guid<sorterModelId>) =
        let rng = x.rng.Create %id
        if int x.width = 20 then
            msuf_k.Generate20 id x.prefix (int x.length) rng.NextIndex rng.NextFloat x.seed x.unfolding
        else
            let stages = Array.init (int x.length) (fun _ ->
                let seed = PermRsOps.makeRandomPerm_Rs rng.NextIndex rng.NextFloat x.seed (2 * x.k)
                let steps = x.widths |> Array.map (fun width ->
                    TwoOrbitTypeOps.makeRandomTwoOrbitUnfolderStep rng.NextFloat width x.unfolding)
                msufKStage.create seed steps)
            msuf_k.create id x.width x.prefix stages

    member x.MakeSorterModelFromIndex index = x.MakeSorterModelFromId (x.MakeSorterModelId index)

module MsufKRandGen =
    let create rng width prefix length seed unfolding =
        GenerationValidation.dimensions simpleSorterModelType.MsufK width length
        let k = MsufK.seedWidth (int width) / 2
        let widths = MsufK.unfoldingWidths (int width) |> List.toArray
        let prefix = ModelPrefix.snapshot width prefix
        GenerationValidation.ops "seed" seed
        GenerationValidation.ops "unfolding" unfolding
        let id =
            [ box "Sortopia.Models.Sorting/msuf_kRandGen/v1"; box rng; box (int width)
              box (int length); box k; box seed; box unfolding ]
            @ (ModelPrefix.hashValues prefix |> Seq.toList) |> GuidUtils.guidFromObjs |> UMX.tag<sorterModelGenId>
        { id = id; rng = rng; width = width; prefix = prefix; length = length
          k = k; widths = widths; seed = seed; unfolding = unfolding }

    let createUniform rng width prefix length =
        let uniform = opsGenRates.createUniform()
        create rng width prefix length uniform uniform
