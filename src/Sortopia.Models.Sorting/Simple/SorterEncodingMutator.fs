namespace Sortopia.Models.Sorting.Simple

open FSharp.UMX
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
open Sortopia.Models.Sorting.Simple.UfK


type sorterEncodingMutator =
     | SmmMsceRandMutate of msceRandMutate
     | SmmMssiRandMutate of mssiRandMutate
     | SmmMsrsRandMutate of msrsRandMutate
     | SmmMsuf4RandMutate of msuf4RandMutate
     | SmmMsuf6RandMutate of msuf6RandMutate
     | SmmMsufKRandMutate of msufKRandMutate

/// A relative modification rate and a matrix of destination weights, one row per source mode.
type unfoldingMutationStep =
    { Rate: float
      TransitionWeights: float[,] }


module SorterEncodingMutator =

    let getKind (encoding: sorterEncodingMutator) =
        match encoding with
        | SmmMsceRandMutate _ -> sorterEncoding.Msce
        | SmmMssiRandMutate _ -> sorterEncoding.Mssi
        | SmmMsrsRandMutate _ -> sorterEncoding.Msrs
        | SmmMsuf4RandMutate _ -> sorterEncoding.Msuf4
        | SmmMsuf6RandMutate _ -> sorterEncoding.Msuf6
        | SmmMsufKRandMutate _ -> sorterEncoding.MsufK

    let internal rngFactory (encoding: sorterEncodingMutator) =
        match encoding with
        | SmmMsceRandMutate value -> value.RngFactory
        | SmmMssiRandMutate value -> value.RngFactory
        | SmmMsrsRandMutate value -> value.RngFactory
        | SmmMsuf4RandMutate value -> value.RngFactory
        | SmmMsuf6RandMutate value -> value.RngFactory
        | SmmMsufKRandMutate value -> value.RngFactory

    let getId (model:sorterEncodingMutator) : Guid<sorterModelMutatorId> =
        match model with
        | SmmMsceRandMutate msce -> msce.Id
        | SmmMssiRandMutate mssi -> mssi.Id
        | SmmMsrsRandMutate msrs -> msrs.Id
        | SmmMsuf4RandMutate msuf4 -> msuf4.Id
        | SmmMsuf6RandMutate msuf6 -> msuf6.Id
        | SmmMsufKRandMutate msufK -> msufK.Id


    let getMsceModelMutator
                (rngFactory: rngFactory)
                (excludeSelfCe: bool<excludeSelfCe>)
                (modificationRate: float<modificationRate>)
                (mutationRate: float<mutationRate>)
                (insertionRate: float<insertionRate>)
                (deletionRate: float<deletionRate>)
                (mutVariant : mutatorVariant) : sorterEncodingMutator =
            msceRandMutate.create rngFactory
                    (indelRates.createMod
                            (%modificationRate, %mutationRate, %insertionRate, %deletionRate)
                    )
                    (%excludeSelfCe)
                    mutVariant
            |> sorterEncodingMutator.SmmMsceRandMutate


    let getMssiModelMutator
                (rngFactory: rngFactory)
                (excludeSelfCe: bool<excludeSelfCe>)
                (modificationRate: float<modificationRate>)
                (orthoRate: float<orthoRate>)
                (paraRate: float<paraRate>)
                (mutVariant : mutatorVariant) : sorterEncodingMutator =

            mssiRandMutate.create rngFactory
                    (opActionRates.createMod (%modificationRate, %orthoRate, %paraRate))
                    mutVariant
            |> sorterEncodingMutator.SmmMssiRandMutate


    let getMsrsModelMutator
                (rngFactory: rngFactory)
                (excludeSelfCe: bool<excludeSelfCe>)
                (modificationRate: float<modificationRate>)
                (orthoRate: float<orthoRate>)
                (paraRate: float<paraRate>)
                (selfSymRate: float<selfSymRate>)
                (mutVariant : mutatorVariant) : sorterEncodingMutator =
            msrsRandMutate.create rngFactory
                    (opsActionRates.createMod %modificationRate %orthoRate %paraRate %selfSymRate)
                    mutVariant
            |> sorterEncodingMutator.SmmMsrsRandMutate


    let getMsuf4ModelMutator
                (channelCount: int<channelCount>)
                (rngFactory: rngFactory)
                (excludeSelfCe: bool<excludeSelfCe>)
                (seedModificationRate: float<seedModificationRate>)
                (modificationRate: float<modificationRate>)
                (orthoRate: float<orthoRate>)
                (paraRate: float<paraRate>)
                (selfSymRate: float<selfSymRate>)
                (mutVariant : mutatorVariant) : sorterEncodingMutator =

            let opsSeedActionRates =
                opsActionRates.createMod %seedModificationRate %orthoRate %paraRate %selfSymRate
            let opsActionRates =
                opsActionRates.createMod %modificationRate %orthoRate %paraRate %selfSymRate
            let opsSeedTransitionRates =
                opsTransitionRates.createUniformFromRates opsSeedActionRates
            let opsTransitionRates =
                opsTransitionRates.createUniformFromRates opsActionRates

            let uf4MutRates =
                match mutVariant with
                | mutatorVariant.V1 ->
                        Uf4MutationRates.makeV1
                            %channelCount
                            %seedModificationRate
                            %modificationRate
                            %orthoRate
                            %paraRate
                            %selfSymRate
                | mutatorVariant.V2 ->
                        Uf4MutationRates.makeV2
                            %channelCount
                            %seedModificationRate
                            %modificationRate
                            %orthoRate
                            %paraRate
                            %selfSymRate

                | mutatorVariant.V3 ->
                        failwith "V3 mutator variant is not yet implemented for Msuf4RandMutate"


            msuf4RandMutate.create rngFactory uf4MutRates mutVariant
            |> sorterEncodingMutator.SmmMsuf4RandMutate


    let getMsuf6ModelMutator
                (channelCount: int<channelCount>)
                (rngFactory: rngFactory)
                (excludeSelfCe: bool<excludeSelfCe>)
                (seedModificationRate: float<seedModificationRate>)
                (modificationRate: float<modificationRate>)
                (orthoRate: float<orthoRate>)
                (paraRate: float<paraRate>)
                (selfSymRate: float<selfSymRate>)
                (mutVariant : mutatorVariant) : sorterEncodingMutator =

            let seed6ActionRates =
                seed6ActionRates.createUniform (%seedModificationRate)

            let seed6TransitionRates =
                    seed6TransitionRates.create
                        seed6ActionRates seed6ActionRates seed6ActionRates
                        seed6ActionRates seed6ActionRates seed6ActionRates
                        seed6ActionRates

            let opsActionRates =
                opsActionRates.createMod %modificationRate %orthoRate %paraRate %selfSymRate
            let opsTransitionRates =
                opsTransitionRates.createUniformFromRates opsActionRates

            msuf6RandMutate.create
                   rngFactory
                    (Uf6MutationRates.makeUniformFromRates
                                    (%channelCount)
                                    seed6TransitionRates
                                    opsTransitionRates)
                  mutVariant
            |> sorterEncodingMutator.SmmMsuf6RandMutate

    let getMsufKModelMutator rngFactory
            (seedModificationRate: float<seedModificationRate>) (modificationRate: float<modificationRate>)
            (seedOrtho: float<orthoRate>) (seedPara: float<paraRate>) (seedSelfSym: float<selfSymRate>)
            (orthoRate: float<orthoRate>) (paraRate: float<paraRate>) (selfSymRate: float<selfSymRate>) variant =
        msufKRandMutate.createWithWeights rngFactory %seedModificationRate %modificationRate
            (%seedOrtho, %seedPara, %seedSelfSym) (%orthoRate, %paraRate, %selfSymRate) variant
        |> SmmMsufKRandMutate


    let private checkProbability name value =
        if not (System.Double.IsFinite value) || value < 0.0 || value > 1.0 then
            invalidArg name "Expected a finite value from 0 to 1."

    let private transitionRows modeCount overall (step: unfoldingMutationStep) =
        checkProbability "step.Rate" step.Rate
        let weights = step.TransitionWeights
        if isNull weights || Array2D.length1 weights <> modeCount || Array2D.length2 weights <> modeCount then
            invalidArg "step.TransitionWeights" $"Expected a {modeCount} by {modeCount} transition matrix."
        let effectiveRate = overall * step.Rate
        Array.init modeCount (fun source ->
            let row = Array.init modeCount (fun target ->
                let weight = weights[source, target]
                checkProbability "step.TransitionWeights" weight
                weight)
            let total = Array.sum row
            // A zero row leaves this source mode unchanged.
            if total = 0.0 then row
            else row |> Array.map (fun weight -> effectiveRate * (weight / total)))

    let private opsTransitions overall step =
        let rows = transitionRows 3 overall step |> Array.map (fun r -> opsActionRates.create r[0] r[1] r[2])
        opsTransitionRates.create rows[0] rows[1] rows[2]

    let private unfoldingTransitions seedWidth width overall (steps: unfoldingMutationStep[]) =
        checkProbability "modificationRate" overall
        if width < seedWidth || width % seedWidth <> 0 then
            invalidArg "channelCount" $"Expected {seedWidth} channels or a repeated doubling of that width."
        let count = MathUtils.exactLog2 (width / seedWidth)
        if isNull steps || steps.Length <> count then
            invalidArg "steps" $"Expected {count} unfolding steps for {width} channels."
        steps |> Array.map (opsTransitions overall) |> opsTransitionRatesArray.create

    /// Rows and columns are Ortho, Para, Self reflection. Steps run from seed width to parent width.
    let getMsuf4ModelMutatorByStep (channelCount: int<channelCount>) rngFactory
                                   (modificationRate: float<modificationRate>) seed steps mutVariant =
        if mutVariant = mutatorVariant.V3 then invalidArg "mutVariant" "UF4 supports V1 and V2."
        let unfolding = unfoldingTransitions 4 %channelCount %modificationRate steps
        let rates = uf4MutationRates.create %channelCount (opsTransitions %modificationRate seed) unfolding
        SmmMsuf4RandMutate (msuf4RandMutate.create rngFactory rates mutVariant)

    /// The seed matrix uses Ortho 1–2, Para 1–4, Self reflection. Each unfolding uses the three OPS modes.
    let getMsuf6ModelMutatorByStep (channelCount: int<channelCount>) rngFactory
                                   (modificationRate: float<modificationRate>) seed steps mutVariant =
        if mutVariant <> mutatorVariant.V1 then invalidArg "mutVariant" "UF6 supports V1."
        let unfolding = unfoldingTransitions 6 %channelCount %modificationRate steps
        let rows = transitionRows 7 %modificationRate seed
                   |> Array.map (fun r -> seed6ActionRates.create r[0] r[1] r[2] r[3] r[4] r[5] r[6])
        let seedRates = seed6TransitionRates.create rows[0] rows[1] rows[2] rows[3] rows[4] rows[5] rows[6]
        let rates = uf6MutationRates.create %channelCount seedRates unfolding
        SmmMsuf6RandMutate (msuf6RandMutate.create rngFactory rates mutVariant)


    let makeMutantSorterModelIdFromIndexAndMod
                (mutatorModel: sorterEncodingMutator)
                (parentModel: sorterEncodingModel)
                (index: int<mutationIndex>)
                (modd: int<mutationMod>) : Guid<sorterModelId> =
        match (mutatorModel, parentModel) with
        | (SmmMsceRandMutate msce, Msce parent) -> msce.MakeSorterModelId parent index modd
        | (SmmMssiRandMutate mssi, Mssi parent) -> mssi.MakeSorterModelId parent index modd
        | (SmmMsrsRandMutate msrs, Msrs parent) -> msrs.MakeSorterModelId parent index modd
        | (SmmMsuf4RandMutate msuf4, Msuf4 parent) -> msuf4.MakeSorterModelId parent index modd
        | (SmmMsuf6RandMutate msuf6, Msuf6 parent) -> msuf6.MakeSorterModelId parent index modd
        | (SmmMsufKRandMutate msufK, MsufK parent) -> msufK.MakeSorterModelId parent index modd
        | _ -> failwith "Mutator and parent model types do not match."


    let makeMutantSorterModelFromIndexAndMod
                (mutatorModel: sorterEncodingMutator)
                (parentModel: sorterEncodingModel)
                (index: int<mutationIndex>)
                (modd: int<mutationMod>): sorterEncodingModel =
        match (mutatorModel, parentModel) with
        | (SmmMsceRandMutate msce, Msce parent) -> msce.MakeSorterModelFromIndexAndMod parent index modd |> sorterEncodingModel.Msce
        | (SmmMssiRandMutate mssi, Mssi parent) -> mssi.MakeSorterModelFromIndexAndMod parent index modd |> sorterEncodingModel.Mssi
        | (SmmMsrsRandMutate msrs, Msrs parent) -> msrs.MakeSorterModelFromIndexAndMod parent index modd |> sorterEncodingModel.Msrs
        | (SmmMsuf4RandMutate msuf4, Msuf4 parent) -> msuf4.MakeSorterModelFromIndexAndMod parent index modd |> sorterEncodingModel.Msuf4
        | (SmmMsuf6RandMutate msuf6, Msuf6 parent) -> msuf6.MakeSorterModelFromIndexAndMod parent index modd |> sorterEncodingModel.Msuf6
        | (SmmMsufKRandMutate msufK, MsufK parent) -> msufK.MakeSorterModelFromIndexAndMod parent index modd |> sorterEncodingModel.MsufK
        | _ -> failwith "Mutator and parent model types do not match."


    let makeMutantSorterModelFromId
                (mutatorModel: sorterEncodingMutator)
                (parentModel: sorterEncodingModel)
                (sorterModelId: Guid<sorterModelId>) : sorterEncodingModel =

        match (mutatorModel, parentModel) with
        | (SmmMsceRandMutate msce, Msce parent) -> msce.MakeSorterModelFromId parent sorterModelId |> sorterEncodingModel.Msce
        | (SmmMssiRandMutate mssi, Mssi parent) -> mssi.MakeSorterModelFromId parent sorterModelId |> sorterEncodingModel.Mssi
        | (SmmMsrsRandMutate msrs, Msrs parent) -> msrs.MakeSorterModelFromId parent sorterModelId |> sorterEncodingModel.Msrs
        | (SmmMsuf4RandMutate msuf4, Msuf4 parent) -> msuf4.MakeSorterModelFromId parent sorterModelId |> sorterEncodingModel.Msuf4
        | (SmmMsuf6RandMutate msuf6, Msuf6 parent) -> msuf6.MakeSorterModelFromId parent sorterModelId |> sorterEncodingModel.Msuf6
        | (SmmMsufKRandMutate msufK, MsufK parent) -> msufK.MakeSorterModelFromId parent sorterModelId |> sorterEncodingModel.MsufK
        | _ -> failwith "Mutator and parent model types do not match."


    /// Carry caller-supplied data with each entry during mutation. Only MSCE can insert or delete entries.
    let internal mutateWithEntries encoding parent (id: Guid<sorterModelId>) initial values =
        match encoding, parent with
        | SmmMsceRandMutate mutator, sorterEncodingModel.Msce source ->
            let rng = mutator.RngFactory.Create %id
            let newCode () = Ce.generateCeCode %mutator.ExcludeSelfCe (int source.ChannelCount) rng.NextIndex
            let entries =
                Array.zip source.CeCodes values
                |> IndelRates.mutate mutator.IndelRates (fun () -> newCode (), initial)
                    (fun (_, activator) -> newCode (), activator) rng.NextFloat
            let codes, flags = Array.unzip entries
            msce.create id source.ChannelCount source.Prefix codes |> sorterEncodingModel.Msce, flags
        | _ -> makeMutantSorterModelFromId encoding parent id, values

    // creates a map from mutant sorterModeIds to their parent sorterModelIds for a given list of mutant sorterModelIds,
    // and a count of how many mutants were generated from each parent. [| 0 .. (count -1)|] are the indices used to
    // generate mutant sorterModelIds from each of the parent sorterModelIds.
    let makeMutantIdToParentIdMap
                (mutatorModel: sorterEncodingMutator)
                (parentModels: sorterEncodingModel [])
                (count: int)
                (modd: int<mutationMod>) : Map<Guid<sorterModelId>, Guid<sorterModelId>> =

        parentModels
        |> Array.collect (fun parentModel ->
            let parentId = SorterEncodingModel.getId parentModel
            Array.init count (fun index ->
                let mutantId = makeMutantSorterModelIdFromIndexAndMod
                                        mutatorModel
                                        parentModel
                                        (index |> UMX.tag<mutationIndex>)
                                        modd
                (mutantId, parentId)
            )
        )
        |> Map.ofArray
