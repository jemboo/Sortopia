namespace Sortopia.Models.Sorting.Simple.UfK

open System
open FSharp.UMX
open Sortopia.Core
open Sortopia.Permutations
open Sortopia.Models.Sorting

/// The parent carries its seed size, including when resuming a checkpoint.
type msufKRandMutate private (rng: rngFactory, seedRate: float, rate: float,
                             seedWeights: float * float * float, unfoldingWeights: float * float * float,
                             variant: mutatorVariant) =
    let seedOrtho, seedPara, seedSelfSym = seedWeights
    let ortho, para, selfSym = unfoldingWeights
    let id =
        // Equal triples reproduce the original mutator ID and therefore the same child IDs.
        let schema, weights =
            if seedWeights = unfoldingWeights then "v1", [ortho; para; selfSym]
            else "v2", [seedOrtho; seedPara; seedSelfSym; ortho; para; selfSym]
        let rates =
            { new IStableSerializable with
                member _.WriteStableBytes writer =
                    for value in seedRate :: rate :: weights do
                        GuidUtils.writeStableFloat writer value }
        [ box ("Sortopia.Models.Sorting/msuf_kRandMutate/" + schema); box rng; box rates; box (MutatorVariant.toString variant) ]
        |> GuidUtils.guidFromObjs |> UMX.tag<sorterModelMutatorId>
    let seedActions = opsActionRates.createMod seedRate seedOrtho seedPara seedSelfSym
    let unfoldingActions amount = opsActionRates.createMod amount ortho para selfSym
    // An Int32 width permits at most 29 doublings of the smallest (4-channel) seed.
    // Only the depth used by this run is computed, once across all workers.
    let transitions =
        Array.init 30 (fun depth -> lazy (
            let rates =
                if variant = mutatorVariant.V2 && depth > 1 then MathUtils.arrayInterpolationU seedRate rate depth
                else Array.create depth rate
            rates |> Array.map (unfoldingActions >> opsTransitionRates.createUniformFromRates)))

    static member createWithWeights rng seedRate rate seedWeights unfoldingWeights variant =
        if variant <> mutatorVariant.V1 && variant <> mutatorVariant.V2 then
            invalidArg "variant" "MSUF_K supports V1 and V2."
        if [seedRate; rate] |> List.exists (fun value -> not (Double.IsFinite value) || value < 0. || value > 1.) then
            invalidArg "rate" "Modification rates must be between zero and one."
        let validate name (o, p, s) =
            if o < 0. || p < 0. || s < 0. || not (Double.IsFinite(o + p + s)) || o + p + s <= 0. then
                invalidArg name "Supply finite nonnegative weights with a positive sum."
        validate "seedWeights" seedWeights
        validate "unfoldingWeights" unfoldingWeights
        msufKRandMutate(rng, seedRate, rate, seedWeights, unfoldingWeights, variant)

    static member create rng seedRate rate ortho para selfSym variant =
        let weights = ortho, para, selfSym
        msufKRandMutate.createWithWeights rng seedRate rate weights weights variant

    member _.Id = id
    override _.Equals other =
        match other with
        | :? msufKRandMutate as m -> id = m.Id
        | _ -> false
    override _.GetHashCode() = id.GetHashCode()
    member _.RngFactory = rng
    member _.MutatorVariant = variant
    member _.SeedModificationRate = seedRate
    member _.ModificationRate = rate
    member _.SeedOrthoRate = seedOrtho
    member _.SeedParaRate = seedPara
    member _.SeedSelfSymRate = seedSelfSym
    member _.OrthoRate = ortho
    member _.ParaRate = para
    member _.SelfSymRate = selfSym
    member _.MakeSorterModelId (parent: msuf_k) index modd =
        CommonMutator.makeSorterModelId parent.Id id index modd

    member _.MakeSorterModelFromId (parent: msuf_k) (childId: Guid<sorterModelId>) =
        let random = rng.Create %childId
        let levels = transitions[parent.P].Value
        parent.MapStages(childId, fun stage ->
            let mode = seedActions.PickMode random.NextFloat
            let seed = PermRsOps.mutatePerm_Rs random.NextIndex mode stage.Seed
            stage.Mutate(seed, fun i step ->
                TwoOrbitTypeOps.mutateTwoOrbitUnfolderStep random.NextFloat levels[i] step))

    member x.MakeSorterModelFromIndexAndMod parent index modd =
        x.MakeSorterModelFromId parent (x.MakeSorterModelId parent index modd)
