namespace Sortopia.Evaluation.Sgd

open System
open System.Threading.Tasks
open System.Runtime.Intrinsics
open FSharp.UMX
open Sortopia.Core
open Sortopia.Sorting
open Sortopia.Sorting.Inputs
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Evaluation

type standardSgdSettings = {
    PoolCount: int
    SortersPerPool: int
    InitialSorterModelCount: int
    ParentSorterFraction: float
    ChildrenPerParent: int
    InitialSorterSelection: initialSorterSelection
    Generations: int
    MutationMod: int
    AdjustCeLengthFrequency: int
    SortedFractionForSizeCutoff: float
    PrioritizeNewMutants: bool
    DistinctSorterHashes: bool
    SelectionMeasure: sorterEvalMeasure
    TrackGenealogy: bool
}

/// Read-only seed models and evaluations, reusable across mutation combinations.
/// Only the selected models are retained; the full source can be released.
type preparedSgdPopulation = private {
    Configuration: Guid
    SourceId: Guid
    TestsId: Guid
    RawCeLength: int
    Seeds: (sorterModel * sorterEval) array array
}

// Adapted from GeneSort.Eval.V1/Sgd/SgdStandard/{SpMember,SorterPool,Pipeline}_Standard.
// Copyright (c) 2025 Tom Patterson. See GENESORT-LICENSE.txt.
// This is the fixed-pool Standard pipeline; scheduling, storage and UI stay outside it.
module StandardSgd =
    let validateSettings settings =
        if settings.PoolCount < 1 || settings.SortersPerPool < 1 || settings.ChildrenPerParent < 1 then
            invalidArg "settings" "Pool count, sorters per pool, and children per parent must be positive."
        if settings.InitialSorterModelCount < settings.PoolCount
           || int64 settings.InitialSorterModelCount > int64 settings.PoolCount * int64 settings.SortersPerPool then
            invalidArg "settings" "InitialSorterModelCount must be at least SorterPoolCount and at most SorterPoolCount * SorterCountPerPool."
        if not (Double.IsFinite settings.ParentSorterFraction) || settings.ParentSorterFraction < 0.0 || settings.ParentSorterFraction > 1.0 then
            invalidArg "settings" "ParentSorterFraction must be finite and between zero and one."
        if settings.Generations < 0 || settings.AdjustCeLengthFrequency < 1 then
            invalidArg "settings" "GenerationCount must be nonnegative and AdjustCeLengthFrequency positive."
        InitialSorterSelection.validate settings.InitialSorterSelection
        if not (Double.IsFinite settings.SortedFractionForSizeCutoff) || settings.SortedFractionForSizeCutoff <= 0.0 || settings.SortedFractionForSizeCutoff > 1.0 then
            invalidArg "settings" "SortedFractionForSizeCutoff must be finite, greater than zero, and at most one."
        if int64 settings.PoolCount * int64 settings.SortersPerPool > int64 Int32.MaxValue
           || int64 settings.ChildrenPerParent * int64 settings.SortersPerPool + int64 settings.SortersPerPool > int64 Int32.MaxValue
           || int64 settings.Generations * int64 settings.ChildrenPerParent > int64 Int32.MaxValue then
            invalidArg "settings" "The requested population or mutation cursor exceeds the supported size."

    let private identity values = GuidUtils.guidFromObjs values
    let private score settings (memberValue: sorterPoolMember) =
        SorterEvalFunctions.getFunctionForMeasure settings.SelectionMeasure memberValue.Evaluation |> float

    /// GeneSort retains the oldest representative of a duplicate network before ranking survivors.
    let prune settings (pool: sorterPool) =
        let eligible =
            if %(SorterEvalFunctions.getFilterUnsortedFlag settings.SelectionMeasure) then
                // Adaptive RawCeLength is an inclusive last-CE index. The general
                // getIsShortEnough helper instead expects an exclusive length bound.
                pool.Members |> Array.filter (fun m ->
                    SorterEval.getIsSorted m.Evaluation
                    && int (SorterEval.getLastCeIndex m.Evaluation) <= pool.RawCeLength)
            else pool.Members
        let recovering = Array.isEmpty eligible
        let candidates = (if recovering then pool.Members else eligible) |> Array.sortBy (fun m -> m.Birthday, m.Id)
        let candidates = if settings.DistinctSorterHashes then candidates |> Array.distinctBy (fun m -> SorterEval.getSequenceHash m.Evaluation) else candidates
        let members = candidates |> Array.sortBy (fun m ->
            let recoveryRank = if recovering then int (SorterEval.getUnsortedCount m.Evaluation) else 0
            let cursor = if settings.PrioritizeNewMutants then m.MutationIndex else -m.MutationIndex
            recoveryRank, score settings m, cursor, m.Id) |> Array.truncate settings.SortersPerPool
        if Array.isEmpty members then invalidOp "SGD cannot continue with an empty pool."
        { pool with Members = members }

    let adjustCeLength sortedFractionForSizeCutoff (pool: sorterPool) =
        let sorted = pool.Members |> Array.filter (fun m -> SorterEval.getIsSorted m.Evaluation)
                                |> Array.sortBy (fun m -> SorterEval.getLastCeIndex m.Evaluation)
        if Array.isEmpty sorted then pool
        else
            let index = max 0 (min (sorted.Length - 1) (int (Math.Ceiling(float sorted.Length * sortedFractionForSizeCutoff)) - 1))
            // Preserve GeneSort's raw cutoff convention (last CE index, not used CE count).
            let cutoff = int (SorterEval.getLastCeIndex sorted[index].Evaluation) |> max 0
            { pool with RawCeLength = cutoff
                        Members = pool.Members |> Array.filter (fun m -> int (SorterEval.getLastCeIndex m.Evaluation) <= cutoff) }

    // Bound materialized networks, CE blocks and evaluation scratch independently
    // of population size. Keep all candidate results for the existing selection rules.
    let private evaluationBatchSize = 128

    let private evaluationLimit rawCeLength =
        min (float Int32.MaxValue) (float rawCeLength * 1.1) |> int |> UMX.tag<ceLength> |> Some

    let evaluateModels (options: ParallelOptions) tests rawCeLength (models: sorterModel array) =
        options.CancellationToken.ThrowIfCancellationRequested()
        let padded = evaluationLimit rawCeLength
        let evaluateBatch batch =
            SorterSetEval.makeSorterModelEvalsWithOptions options batch padded tests sorterEvalType.V1 (UMX.tag false)
        if models.Length <= evaluationBatchSize then evaluateBatch models
        else
            let results = Array.zeroCreate models.Length
            for offset in 0 .. evaluationBatchSize .. models.Length - 1 do
                options.CancellationToken.ThrowIfCancellationRequested()
                let count = min evaluationBatchSize (models.Length - offset)
                let evaluated = Array.sub models offset count |> evaluateBatch
                Array.blit evaluated 0 results offset count
            results

    let private reevaluateRetained (options: ParallelOptions) tests rawCeLength (members: sorterPoolMember array) =
        let results = Array.copy members
        let pending = ResizeArray<int>()
        for index = 0 to members.Length - 1 do
            options.CancellationToken.ThrowIfCancellationRequested()
            let memberValue = members[index]
            let materialized = SorterModel.makeSorter memberValue.Model (evaluationLimit rawCeLength)
            let saved = memberValue.Evaluation
            // The materialized ID includes the model, prefix and ordered suffix.
            // A changed cutoff may still produce exactly the same network.
            // Reevaluate any changed sequence or named test-subset evaluation.
            if materialized.SorterId <> SorterEval.getSorterId saved
               || SorterEval.getSortableTestsSubsetId saved <> SortableTestsSubsetId.Default then
                pending.Add index
        if pending.Count > 0 then
            let evaluations = pending |> Seq.map (fun index -> members[index].Model) |> Seq.toArray
                              |> evaluateModels options tests rawCeLength
            for index = 0 to pending.Count - 1 do
                let slot = pending[index]
                results[slot] <- { members[slot] with Evaluation = evaluations[index] }
        results

    let private initialConfiguration settings =
        identity [box (InitialSorterSelection.toString settings.InitialSorterSelection); box settings.PoolCount; box settings.SortersPerPool
                  box settings.InitialSorterModelCount]

    /// Prepare one immutable evaluation view; callers may share it across runs.
    let prepareTests (token: System.Threading.CancellationToken) tests =
        token.ThrowIfCancellationRequested()
        match tests with
        | sortableTests.Bools values when int values.SortableCount >= 512 && Vector256.IsHardwareAccelerated ->
            values.EnumerateArrays()
            |> Seq.mapi (fun index value ->
                if (index &&& 511) = 0 then token.ThrowIfCancellationRequested()
                value)
            |> SortableBitv512Tests.fromBoolSequence values.Id values.ChannelCount
            |> sortableTests.Bitv512
        | _ -> tests

    let prepareInitialPopulation (options: ParallelOptions) settings (models: sorterModelSet) tests =
        validateSettings settings
        options.CancellationToken.ThrowIfCancellationRequested()
        let channels = SortableTests.getChannelCount tests
        // Prepare once for the repeated count-only evaluations. Keep the source ID,
        // input order and duplicate lanes; saved setup data and cache keys stay unchanged.
        let evaluationTests = prepareTests options.CancellationToken tests
        options.CancellationToken.ThrowIfCancellationRequested()
        let allModels = models.SorterModels
        for model in allModels do
            if SorterModel.getChannelCount model <> channels then invalidArg "models" "The models and tests must have the same channel count."
        let required = settings.InitialSorterModelCount
        let evaluate = evaluateModels options evaluationTests (int models.RawCeLength)
        let selected, evaluations = InitialSorterSelection.select settings.InitialSorterSelection required models evaluate
        let selected = Array.zip selected (evaluations |> Option.defaultWith (fun () -> evaluate selected))
        let seeds =
            if required = settings.PoolCount * settings.SortersPerPool then
                selected |> Array.chunkBySize settings.SortersPerPool
            else
                Array.init settings.PoolCount (fun poolIndex ->
                    [| for index in poolIndex .. settings.PoolCount .. required - 1 -> selected[index] |])
        options.CancellationToken.ThrowIfCancellationRequested()
        { Configuration = initialConfiguration settings; SourceId = %models.Id; TestsId = %(SortableTests.getId tests)
          RawCeLength = int models.RawCeLength; Seeds = seeds }

    let private evolve (migration: toroidalMigrationSettings option) (snapshotGenerations: Set<int>) (observe: sorterPoolSet -> unit) (options: ParallelOptions) settings mutator (snapshot: sorterPoolSet) tests =
        validateSettings settings
        migration |> Option.iter ToroidalMigration.validate
        options.CancellationToken.ThrowIfCancellationRequested()
        SorterPoolSet.validate snapshot |> ignore
        let neighbors = migration |> Option.map (fun _ ->
            ToroidalMigration.validateCopies snapshot.Pools
            ToroidalMigration.neighborIndices snapshot)
        if snapshot.Generation > settings.Generations || snapshot.TestsId <> SortableTests.getId tests
           || snapshot.Pools.Length <> settings.PoolCount
           || (snapshot.Generation = 0 && (snapshot.Pools |> Array.sumBy (fun pool -> pool.Members.Length)) <> settings.InitialSorterModelCount)
           || snapshot.Pools |> Array.exists (fun pool -> pool.Members.Length > settings.SortersPerPool
                                                         || pool.Members |> Array.exists (fun memberValue -> memberValue.MutationMod <> settings.MutationMod)) then
            invalidArg "snapshot" "The checkpoint does not match this run's target, tests or pool settings."
        for pool in snapshot.Pools do
            if pool.Members |> Array.exists (fun memberValue ->
                int64 memberValue.MutationIndex + int64 (settings.Generations - snapshot.Generation) * int64 settings.ChildrenPerParent > int64 Int32.MaxValue) then
                invalidArg "settings" "The saved mutation cursor and remaining generations exceed the supported size."
            match pool.Genealogy with
            | Some genealogy when settings.TrackGenealogy && genealogy.Version <> (if migration.IsSome then 2 else 1) ->
                invalidArg "snapshot" "The checkpoint's genealogy scope does not match this evolution function."
            | Some genealogy when settings.TrackGenealogy && genealogy.MutatorId <> SorterModelMutator.getId mutator ->
                invalidArg "mutator" "The checkpoint genealogy requires its original mutator configuration."
            | _ -> ()
        let testsId = snapshot.TestsId
        let lattice = snapshot.Lattice
        let startGeneration = snapshot.Generation
        let evaluationTests = prepareTests options.CancellationToken tests
        let startTracking generation pools =
            if migration.IsSome then
                ({ Generation = generation; TestsId = testsId; Pools = pools; Lattice = lattice; MigrationLog = None }
                 |> SorterPoolGenealogy.startPopulation mutator settings.MutationMod).Pools
            else pools |> Array.map (SorterPoolGenealogy.start generation testsId mutator settings.MutationMod)
        let mutable pools = (SorterPoolSet.toV1 snapshot).Pools
        if not settings.TrackGenealogy then pools <- pools |> Array.map SorterPoolGenealogy.clear
        elif startGeneration < settings.Generations then
            if migration.IsSome then
                if pools |> Array.exists (fun pool -> pool.Genealogy.IsNone) then
                    if pools |> Array.exists (fun pool -> pool.Genealogy.IsSome) then
                        invalidArg "snapshot" "Migrating pools must share one genealogy anchor."
                    pools <- startTracking startGeneration pools
                elif (pools |> Array.map _.Genealogy |> Array.distinct).Length <> 1 then
                    invalidArg "snapshot" "Migrating pools must share one genealogy anchor."
            else
                pools <- pools |> Array.map (fun pool ->
                    if pool.Genealogy.IsSome then pool else SorterPoolGenealogy.start startGeneration testsId mutator settings.MutationMod pool)
        let mutable reported = snapshot
        let mutable migrationLog = migration |> Option.map (fun _ ->
            snapshot.MigrationLog |> Option.defaultValue { BaseGeneration = startGeneration; Events = [] })
        let report generation =
            options.CancellationToken.ThrowIfCancellationRequested()
            reported <- { Generation = generation; TestsId = testsId; Pools = pools; Lattice = lattice; MigrationLog = migrationLog }
            observe reported
            // The saved snapshot describes the interval just completed. Only the
            // subsequent evolving state starts a new interval at this boundary.
            if settings.TrackGenealogy && snapshotGenerations.Contains generation && generation < settings.Generations then
                pools <- startTracking generation pools
            if snapshotGenerations.Contains generation && generation < settings.Generations then
                migrationLog <- migrationLog |> Option.map (fun _ -> { BaseGeneration = generation; Events = [] })
        report startGeneration
        for generation in startGeneration .. settings.Generations - 1 do
            options.CancellationToken.ThrowIfCancellationRequested()
            let adjust = generation % settings.AdjustCeLengthFrequency = 0
            pools <- pools |> Array.map (fun pool ->
                let parents = pool.Members |> Array.sortBy _.Id
                let childMembers = Array.zeroCreate (parents.Length * settings.ChildrenPerParent)
                for offset in 0 .. evaluationBatchSize .. childMembers.Length - 1 do
                    options.CancellationToken.ThrowIfCancellationRequested()
                    let count = min evaluationBatchSize (childMembers.Length - offset)
                    let childModels =
                        Array.init count (fun index -> offset + index)
                        |> EvaluationParallel.map options (fun index ->
                            let parent = parents[index / settings.ChildrenPerParent]
                            let cursor = parent.MutationIndex + index % settings.ChildrenPerParent
                            SorterModelMutator.makeMutantSorterModelFromIndexAndMod mutator parent.Model (UMX.tag cursor) (UMX.tag parent.MutationMod))
                    let evaluations = evaluateModels options evaluationTests pool.RawCeLength childModels
                    for index in 0 .. count - 1 do
                        let childIndex = offset + index
                        let parent = parents[childIndex / settings.ChildrenPerParent]
                        let cursor = parent.MutationIndex + childIndex % settings.ChildrenPerParent
                        childMembers[childIndex] <- {
                            Id = SorterPoolGenealogy.makeMemberId parent.Id cursor (SorterModelMutator.getId mutator)
                            Model = childModels[index]; MutationIndex = 0; MutationMod = parent.MutationMod; Birthday = generation
                            ParentId = Some parent.Id; Evaluation = evaluations[index]; History = SorterPoolHistory.empty }
                // Base the limit on pool capacity, including when the population is smaller.
                let parentCandidateCount = int (Math.Floor(settings.ParentSorterFraction * float settings.SortersPerPool))
                let parentCandidates = parents |> Array.sortBy (fun m -> score settings m, m.Id) |> Array.truncate parentCandidateCount
                                               |> Array.map (fun m -> { m with MutationIndex = m.MutationIndex + settings.ChildrenPerParent })
                let parentCandidates =
                    if adjust then
                        reevaluateRetained options evaluationTests pool.RawCeLength parentCandidates
                    else parentCandidates
                let selected =
                    { pool with Members = Array.append parentCandidates childMembers }
                    |> (if adjust then adjustCeLength settings.SortedFractionForSizeCutoff else id)
                    |> prune settings
                if settings.TrackGenealogy then
                    let survivors = System.Collections.Generic.Dictionary<_, int>()
                    selected.Members |> Array.iteri (fun index memberValue -> survivors.Add(memberValue.Id, index))
                    for index = 0 to childMembers.Length - 1 do
                        let child = childMembers[index]
                        match survivors.TryGetValue child.Id with
                        | true, slot ->
                            let parent = parents[index / settings.ChildrenPerParent]
                            // Only winners allocate a node. Use the selected member,
                            // whose evaluation may have changed during cutoff adjustment.
                            selected.Members[slot] <-
                                { selected.Members[slot] with
                                    History = SorterPoolHistory.extend (parent.MutationIndex + index % settings.ChildrenPerParent) child.Birthday parent.History }
                        | _ -> ()
                selected)
            match migration, neighbors with
            | Some migration, Some neighbors when migration.Count > 0 && (generation + 1) % migration.Interval = 0 ->
                // All exports come from the same completed local generation. No
                // migrant can travel more than one edge during this exchange.
                let exports = pools |> Array.map (fun pool ->
                    pool.Members |> Array.sortBy (fun m -> score settings m, m.Id) |> Array.truncate migration.Count)
                pools <- pools |> Array.mapi (fun destination pool ->
                    options.CancellationToken.ThrowIfCancellationRequested()
                    if neighbors[destination].Length = 0 then pool else
                    let incoming = neighbors[destination] |> Array.collect (fun source -> exports[source])
                    let candidates = Array.append pool.Members incoming |> Array.distinctBy _.Id
                    // The receiving pool owns the CE limit. Refresh evaluations
                    // where necessary before comparing local and incoming models.
                    let selected =
                        { pool with Members = reevaluateRetained options evaluationTests pool.RawCeLength candidates }
                        |> prune settings
                    let residents = pool.Members |> Seq.map _.Id |> System.Collections.Generic.HashSet
                    let retained = selected.Members |> Seq.map _.Id |> System.Collections.Generic.HashSet
                    for source in neighbors[destination] do
                        for memberValue in exports[source] do
                            let event = {
                                Generation = generation + 1; SourcePoolId = pools[source].Id; DestinationPoolId = pool.Id
                                MemberId = memberValue.Id; AlreadyPresent = residents.Contains memberValue.Id; Retained = retained.Contains memberValue.Id }
                            migrationLog <- migrationLog |> Option.map (fun log -> { log with Events = event :: log.Events })
                    selected)
            | _ -> ()
            report (generation + 1)
        options.CancellationToken.ThrowIfCancellationRequested()
        if migration.IsSome then ToroidalMigration.validateCopies reported.Pools
        SorterPoolSet.validate reported

    /// Continue from a complete population checkpoint without selecting or evaluating new seeds.
    let resumeObserved observe options settings mutator snapshot tests =
        evolve None Set.empty observe options settings mutator snapshot tests

    /// Permanent snapshot boundaries rebase history; temporary checkpoints do not.
    let resumeObservedWithSnapshots snapshotGenerations observe options settings mutator snapshot tests =
        evolve None snapshotGenerations observe options settings mutator snapshot tests

    let resumeObservedMigratingWithSnapshots migration snapshotGenerations observe options settings mutator snapshot tests =
        evolve (Some migration) snapshotGenerations observe options settings mutator snapshot tests

    /// Explicitly reconstruct detail for one selected member against the original
    /// inputs. This never changes or retains detail in the evolving population.
    let evaluateMemberDetails (options: ParallelOptions) tests (snapshot: sorterPoolSet) poolIndex memberId =
        SorterPoolSet.validate snapshot |> ignore
        options.CancellationToken.ThrowIfCancellationRequested()
        if SortableTests.getId tests <> snapshot.TestsId then
            invalidArg "tests" "Comparator detail requires the checkpoint's original test inputs."
        if poolIndex < 0 || poolIndex >= snapshot.Pools.Length then invalidArg "poolIndex" "Unknown pool."
        let memberValue = snapshot.Pools[poolIndex].Members |> Array.tryFind (fun m -> m.Id = memberId)
                          |> Option.defaultWith (fun () -> invalidArg "memberId" "Unknown pool member.")
        let saved = memberValue.Evaluation
        let prefixLength = (SorterModel.getPrefix memberValue.Model).Length
        // Trailing unused CEs never changed any input. Replaying through the last
        // used index reproduces every retained count even after the pool cutoff changes.
        let suffixLength = max 0L (int64 (SorterEval.getLastCeIndex saved) + 1L - int64 prefixLength) |> int |> UMX.tag<ceLength>
        let detail =
            SorterSetEval.makeSorterModelEvalsWithOptions options [|memberValue.Model|] (Some suffixLength)
                (prepareTests options.CancellationToken tests) sorterEvalType.V2 (UMX.tag false)
            |> Array.exactlyOne
            |> SorterEval.withSorterId (SorterEval.getSorterId saved)
            |> SorterEval.withSortableTestsSubsetId (SorterEval.getSortableTestsSubsetId saved)
        if SorterEval.toV1 detail <> SorterEval.toV1 saved then
            invalidOp "Reconstructed comparator detail does not match the saved evaluation."
        detail

    let runObservedPreparedWithSnapshots snapshotGenerations observe (options: ParallelOptions) settings mutator (initial: preparedSgdPopulation) tests =
        validateSettings settings
        options.CancellationToken.ThrowIfCancellationRequested()
        if initial.Configuration <> initialConfiguration settings || initial.TestsId <> %(SortableTests.getId tests) then
            invalidArg "initial" "Prepared starting pools do not match the selection settings or tests."
        let pools = initial.Seeds |> Array.mapi (fun poolIndex seeds ->
            let poolId : Guid<sorterPoolId> =
                match settings.InitialSorterSelection with
                | initialSorterSelection.Random (rngType.Smx, seed) -> identity [box "Sortopia.StandardSgd/pool/v2"; box initial.SourceId; box seed; box poolIndex] |> UMX.tag
                | initialSorterSelection.Random _ -> identity [box "Sortopia.StandardSgd/random-pool/v3"; box initial.SourceId; box (InitialSorterSelection.toString settings.InitialSorterSelection); box poolIndex] |> UMX.tag
                | initialSorterSelection.Best _ -> identity [box "Sortopia.StandardSgd/best-pool/v1"; box initial.SourceId; box initial.TestsId; box initial.Configuration; box poolIndex] |> UMX.tag
            let members = seeds |> Array.map (fun (model, evaluation) -> {
                Id = identity [box poolId; box (SorterModel.getId model)] |> UMX.tag<sorterPoolMemberId>
                Model = model; MutationIndex = 0; MutationMod = settings.MutationMod; Birthday = 0; ParentId = None; Evaluation = evaluation; History = SorterPoolHistory.empty })
            { Id = poolId; RawCeLength = initial.RawCeLength; Members = members; Genealogy = None }
            |> (if settings.TrackGenealogy then SorterPoolGenealogy.start 0 (SortableTests.getId tests) mutator settings.MutationMod else id))
        evolve None snapshotGenerations observe options settings mutator { Generation = 0; TestsId = SortableTests.getId tests; Pools = pools; Lattice = None; MigrationLog = None } tests

    let runObservedPrepared observe options settings mutator initial tests =
        runObservedPreparedWithSnapshots Set.empty observe options settings mutator initial tests

    /// Fork selected whole pools into this run's generation zero. Source identities
    /// are retained as provenance; ancestry and birthdays belong to the new run.
    let private runPools migration snapshotGenerations observe (options: ParallelOptions) settings mutator (source: sorterPoolSet) tests =
        SorterPoolSet.validate source |> ignore
        options.CancellationToken.ThrowIfCancellationRequested()
        if source.TestsId <> SortableTests.getId tests then invalidArg "tests" "Pool-seeded evolution requires the source snapshot's exact SortableTests."
        let settings = { settings with InitialSorterModelCount = source.Pools |> Array.sumBy (fun pool -> pool.Members.Length) }
        validateSettings settings
        let pools = source.Pools |> Array.map (fun pool ->
            if pool.Members.Length > settings.SortersPerPool then invalidArg "SorterCountPerPool" "Capacity must accommodate every member of each selected source pool."
            let members = pool.Members |> Array.map (fun memberValue ->
                { memberValue with Birthday = 0; ParentId = None; History = SorterPoolHistory.empty; MutationMod = settings.MutationMod })
            { pool with Members = members; Genealogy = None }
            |> (if settings.TrackGenealogy && Option.isNone migration then SorterPoolGenealogy.start 0 source.TestsId mutator settings.MutationMod else id))
        let initial = { source with Generation = 0; Pools = pools; MigrationLog = None }
        let initial = if settings.TrackGenealogy && Option.isSome migration then
                          initial |> SorterPoolGenealogy.startPopulation mutator settings.MutationMod
                      else initial
        evolve migration snapshotGenerations observe options settings mutator initial tests

    let runObservedPoolsWithSnapshots snapshotGenerations observe options settings mutator source tests =
        runPools None snapshotGenerations observe options settings mutator source tests

    let runObservedMigratingPoolsWithSnapshots migration snapshotGenerations observe options settings mutator source tests =
        runPools (Some migration) snapshotGenerations observe options settings mutator source tests

    let runObservedWithSnapshots snapshotGenerations observe (options: ParallelOptions) settings mutator models tests =
        let evaluationTests = prepareTests options.CancellationToken tests
        let initial = prepareInitialPopulation options settings models evaluationTests
        runObservedPreparedWithSnapshots snapshotGenerations observe options settings mutator initial evaluationTests

    let runObserved observe (options: ParallelOptions) settings mutator models tests =
        runObservedWithSnapshots Set.empty observe options settings mutator models tests

    let run options settings mutator models tests = runObserved ignore options settings mutator models tests
