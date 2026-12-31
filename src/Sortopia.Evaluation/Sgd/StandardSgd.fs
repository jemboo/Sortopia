namespace Sortopia.Evaluation.Sgd

open System
open System.Collections.Generic
open System.Threading.Tasks
open System.Runtime.Intrinsics
open FSharp.UMX
open Sortopia.Core
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Inputs
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Evaluation

type standardSgdSettings = {
    PoolCount: int<sorterPoolCount>
    SortersPerPool: int<sorterCount>
    InitialSorterModelCount: int<sorterCount>
    ParentSorterFraction: float
    Lifespan: int<generation>
    ChildrenPerParent: int<sorterCount>
    InitialSorterSelection: initialSorterSelection
    Generations: int<generation>
    MutationMod: int<mutationMod>
    AdjustCeLengthFrequency: int<adjustCeLengthFrequency>
    SortedFractionForSizeCutoff: float
    PrioritizeNewMutants: bool<prioritizeNewMutants>
    DistinctSorterHashes: distinctSorterHashes
    SelectionMeasure: sorterEvalMeasure
    TrackGenealogy: bool
}

/// Read-only seed models and evaluations, reusable across mutation combinations.
/// Only the selected models are retained; the full source can be released.
type preparedSgdPopulation = private {
    Configuration: Guid
    SourceId: Guid<sorterModelSetId>
    TestsId: Guid<sortableTestsId>
    RawCeLength: int<ceIndex>
    Seeds: (sorterModel * sorterEval) array array
}

// Adapted from GeneSort.Eval.V1/Sgd/SgdStandard/{SpMember,SorterPool,Pipeline}_Standard.
// Copyright (c) 2025 Tom Patterson. See GENESORT-LICENSE.txt.
// This is the fixed-pool Standard pipeline; scheduling, storage and UI stay outside it.
module StandardSgd =
    type private evolutionMode = Independent | Migrating of toroidalMigrationSettings | Scanning of toroidalScanSettings | Diffusing of toroidalDiffuseSettings

    let private validatePopulationSettings allowEmptyPools settings =
        if settings.Lifespan < 0<generation> then
            invalidArg "settings" "Lifespan must be nonnegative. Zero means unlimited."
        if isNull (box settings.DistinctSorterHashes) then invalidArg "settings" "DistinctSorterHashes must be Local, Global, or None."
        if settings.PoolCount < 1<sorterPoolCount> || settings.SortersPerPool < 1<sorterCount> || settings.ChildrenPerParent < 1<sorterCount> then
            invalidArg "settings" "Pool count, sorters per pool, and children per parent must be positive."
        if int settings.InitialSorterModelCount < (if allowEmptyPools then 0 else int settings.PoolCount)
           || int64 settings.InitialSorterModelCount > int64 settings.PoolCount * int64 settings.SortersPerPool then
            invalidArg "settings" (if allowEmptyPools then "InitialSorterModelCount must be nonnegative and at most SorterPoolCount * SorterCountPerPool."
                                   else "InitialSorterModelCount must be at least SorterPoolCount and at most SorterPoolCount * SorterCountPerPool.")
        if not (Double.IsFinite settings.ParentSorterFraction) || settings.ParentSorterFraction < 0.0 || settings.ParentSorterFraction > 1.0 then
            invalidArg "settings" "ParentSorterFraction must be finite and between zero and one."
        if settings.Generations < 0<generation> || settings.AdjustCeLengthFrequency < 1<adjustCeLengthFrequency> then
            invalidArg "settings" "GenerationCount must be nonnegative and AdjustCeLengthFrequency positive."
        InitialSorterSelection.validate settings.InitialSorterSelection
        if not (Double.IsFinite settings.SortedFractionForSizeCutoff) || settings.SortedFractionForSizeCutoff <= 0.0 || settings.SortedFractionForSizeCutoff > 1.0 then
            invalidArg "settings" "SortedFractionForSizeCutoff must be finite, greater than zero, and at most one."
        if int64 settings.PoolCount * int64 settings.SortersPerPool > int64 Int32.MaxValue
           || int64 settings.ChildrenPerParent * int64 settings.SortersPerPool + int64 settings.SortersPerPool > int64 Int32.MaxValue
           || int64 settings.Generations * int64 settings.ChildrenPerParent > int64 Int32.MaxValue then
            invalidArg "settings" "The requested population or mutation cursor exceeds the supported size."

    let validateSettings settings = validatePopulationSettings false settings

    let private identity values = GuidUtils.guidFromObjs values
    [<Struct>]
    type private rankedMember = {
        Member: sorterPoolMember
        Score: float
        Recovery: int
        Cursor: int
        Position: int
    }

    let private compareOldest (left: sorterPoolMember) (right: sorterPoolMember) =
        let birthday = compare left.Birthday right.Birthday
        if birthday <> 0 then birthday else compare left.Id right.Id

    let private survivorOrder = Comparer<rankedMember>.Create(fun left right ->
        let recovery = compare left.Recovery right.Recovery
        if recovery <> 0 then recovery else
        let score = compare left.Score right.Score
        if score <> 0 then score else
        let cursor = compare left.Cursor right.Cursor
        if cursor <> 0 then cursor else
        let id = compare left.Member.Id right.Member.Id
        if id <> 0 then id else
        // Valid pools have unique member IDs. Position also gives the scratch
        // sort a deterministic final key without depending on sort stability.
        compare left.Position right.Position)

    let private scoreOrder = Comparer<rankedMember>.Create(fun left right ->
        let score = compare left.Score right.Score
        if score <> 0 then score else
        let id = compare left.Member.Id right.Member.Id
        if id <> 0 then id else compare left.Position right.Position)

    let private memberIdOrder = Comparer<sorterPoolMember>.Create(fun left right -> compare left.Id right.Id)

    let private bestMembers count settings transform (members: sorterPoolMember array) =
        if count <= 0 || members.Length = 0 then [||] else
        let evaluate = SorterEvalFunctions.getFunctionForMeasure settings.SelectionMeasure
        let ranked = members |> Array.mapi (fun position memberValue ->
            { Member = memberValue; Score = float (evaluate memberValue.Evaluation); Recovery = 0; Cursor = 0; Position = position })
        Array.Sort(ranked, scoreOrder)
        Array.init (min count ranked.Length) (fun index -> transform ranked[index].Member)

    /// GeneSort retains the oldest representative of a duplicate network before ranking survivors.
    let private prunePool allowEmpty residentCount settings (pool: sorterPool) =
        let filter = %(SorterEvalFunctions.getFilterUnsortedFlag settings.SelectionMeasure)
        // Residents are first. A shorter population cutoff must not disqualify
        // an already successful resident, but it still competes on score.
        let eligible i =
            let evaluation = pool.Members[i].Evaluation
            not filter || (SorterEval.getIsSorted evaluation &&
                           (i < residentCount || SorterEval.getLastCeIndex evaluation <= pool.RawCeLength))
        let mutable first = 0
        while first < pool.Members.Length && not (eligible first) do first <- first + 1
        let recovering = first = pool.Members.Length
        let distinct = settings.DistinctSorterHashes <> distinctSorterHashes.None
        let evaluate = SorterEvalFunctions.getFunctionForMeasure settings.SelectionMeasure
        let candidates = Array.zeroCreate<rankedMember> pool.Members.Length
        // Tiny pools avoid allocating a hash table. Larger pools retain linear
        // expected lookup cost, with one slot per surviving hash.
        let slots = if distinct && pool.Members.Length > 16 then Dictionary<int<sequenceHash>, int>() else null
        let mutable count = 0
        for position = 0 to pool.Members.Length - 1 do
            let memberValue = pool.Members[position]
            if recovering || eligible position then
                let hash = SorterEval.getSequenceHash memberValue.Evaluation
                let mutable slot = -1
                if distinct then
                    if not (isNull slots) then
                        match slots.TryGetValue hash with true, index -> slot <- index | _ -> ()
                    else
                        let mutable index = 0
                        while index < count && slot < 0 do
                            if SorterEval.getSequenceHash candidates[index].Member.Evaluation = hash then slot <- index
                            index <- index + 1
                if slot < 0 || compareOldest memberValue candidates[slot].Member < 0 then
                    if slot < 0 then
                        slot <- count
                        count <- count + 1
                        if not (isNull slots) then slots.Add(hash, slot)
                    candidates[slot] <- {
                        Member = memberValue; Score = float (evaluate memberValue.Evaluation)
                        Recovery = if recovering then int (SorterEval.getUnsortedCount memberValue.Evaluation) else 0
                        Cursor = if %settings.PrioritizeNewMutants then int memberValue.MutationIndex else -int memberValue.MutationIndex
                        Position = position }
        Array.Sort(candidates, 0, count, survivorOrder)
        let members = Array.init (min count (int settings.SortersPerPool)) (fun index -> candidates[index].Member)
        if not allowEmpty && Array.isEmpty members then invalidOp "SGD cannot continue with an empty pool."
        { pool with Members = members }

    let prune settings pool = prunePool false 0 settings pool

    /// Extend the local oldest-representative rule across the surviving population.
    /// Pool IDs break ties between copies of the same member.
    let private globalHashFilter (token: System.Threading.CancellationToken) (capacity: int) settingsFor (reserves: sorterPoolMember array array) =
        // A run owns this scratch dictionary; parallel pool workers never use it.
        // Reuse its storage, but clear member references before returning a snapshot.
        let winners = Dictionary<int<sequenceHash>, struct (int * sorterPoolMember)>(capacity)
        let offered = HashSet<int<sequenceHash>>()
        let unclaimed (m: sorterPoolMember) = not (winners.ContainsKey (SorterEval.getSequenceHash m.Evaluation))
        let refill poolIndex (pool: sorterPool) kept =
            let residents = if reserves.Length = 0 then [||] else reserves[poolIndex]
            if residents.Length = 0 then kept
            elif pool.Members.Length = 1 && residents.Length = 1 then
                // With one vacant slot and one resident the ranking is trivial.
                if unclaimed residents[0] then residents else kept
            else
                let available = Array.filter unclaimed residents
                if Array.isEmpty available then kept
                else
                    // The winners keep their ranks. Reuse local selection so
                    // recovery applies if the last successful candidate lost.
                    let members = Array.append kept available
                    let retry = prunePool true members.Length (settingsFor poolIndex) { pool with Members = members }
                    Array.truncate pool.Members.Length retry.Members
        let rec resolve (pools: sorterPool array) =
            winners.Clear()
            offered.Clear()
            pools |> Array.iteri (fun poolIndex pool ->
                for memberValue in pool.Members do
                    token.ThrowIfCancellationRequested()
                    let hash = SorterEval.getSequenceHash memberValue.Evaluation
                    let keepPrevious =
                        match winners.TryGetValue hash with
                        | true, struct (previousPool, previous) ->
                            let order = compareOldest previous memberValue
                            order < 0 || (order = 0 && pools[previousPool].Id <= pool.Id)
                        | _ -> false
                    if not keepPrevious then winners[hash] <- struct (poolIndex, memberValue))
            let mutable conflict = false
            let selected =
                pools |> Array.mapi (fun poolIndex pool ->
                    token.ThrowIfCancellationRequested()
                    let isWinner (memberValue: sorterPoolMember) =
                        let struct (winnerPool, winner) = winners[SorterEval.getSequenceHash memberValue.Evaluation]
                        winnerPool = poolIndex && winner.Id = memberValue.Id
                    if pool.Members |> Array.forall isWinner then pool
                    else
                        let members = pool.Members |> Array.filter isWinner |> refill poolIndex pool
                        for m in members do
                            if unclaimed m && not (offered.Add(SorterEval.getSequenceHash m.Evaluation)) then conflict <- true
                        { pool with Members = members })
            // Re-evaluation or an older checkpoint can give two reserves the
            // same hash. Resolve simultaneous claims by age and ID, never pool
            // iteration order. Each retry has strictly more occupied hashes.
            if conflict then resolve selected else selected
        fun pools ->
            try resolve pools
            finally
                winners.Clear()
                Array.Fill(reserves, Array.empty)

    let private distinctSeeds token settings pools =
        match settings.DistinctSorterHashes with
        | distinctSorterHashes.None -> pools
        | distinctSorterHashes.Global -> globalHashFilter token (pools |> Array.sumBy (fun pool -> pool.Members.Length)) (fun _ -> settings) [||] pools
        // Preserve the legacy per-pool policy: initial selection owns the seeds;
        // Local hash filtering begins with the first survivor selection.
        | distinctSorterHashes.Local -> pools

    let private fullSuccess evaluation =
        SorterEval.getIsSorted evaluation &&
        SorterEval.getSortableTestsSubsetId evaluation = SortableTestsSubsetId.Default

    /// One histogram per evolution, used only between parallel pool phases.
    /// The sparse tail keeps an unusually large last index from sizing the array.
    let private cutoffHistogram (token: System.Threading.CancellationToken) fraction =
        let mutable bins = Array.empty<int>
        let tail = SortedDictionary<int, int>()
        fun (pools: sorterPool array) ->
            Array.Clear bins
            tail.Clear()
            let mutable count = 0
            for pool in pools do
                token.ThrowIfCancellationRequested()
                for m in pool.Members do
                    token.ThrowIfCancellationRequested()
                    if fullSuccess m.Evaluation then
                        let index = max 0 (int (SorterEval.getLastCeIndex m.Evaluation))
                        if index < 65536 then
                            if index >= bins.Length then
                                Array.Resize(&bins, max (index + 1) (min 65536 (max 256 (2 * bins.Length))))
                            bins[index] <- bins[index] + 1
                        else
                            match tail.TryGetValue index with
                            | true, n -> tail[index] <- n + 1
                            | _ -> tail.Add(index, 1)
                        count <- count + 1
            if count = 0 then ValueNone else
            let mutable remaining = int (Math.Ceiling(float count * fraction))
            let mutable index = -1
            while remaining > 0 && index + 1 < bins.Length do
                index <- index + 1
                remaining <- remaining - bins[index]
            if remaining > 0 then
                for KeyValue(length, frequency) in tail do
                    if remaining > 0 then
                        index <- length
                        remaining <- remaining - frequency
            ValueSome (UMX.tag<ceIndex> index)

    /// Calculate the inclusive cutoff from the current residents, before breeding.
    /// A population without successful evaluations keeps its existing limits.
    let adjustCeLength fraction (population: sorterPoolSet) =
        if not (Double.IsFinite fraction) || fraction <= 0.0 || fraction > 1.0 then
            invalidArg "fraction" "The successful fraction must be greater than zero and at most one."
        match cutoffHistogram System.Threading.CancellationToken.None fraction population.Pools with
        | ValueNone -> population
        | ValueSome cutoff ->
            { population with Pools = population.Pools |> Array.map (fun pool -> { pool with RawCeLength = cutoff }) }

    // Bound materialized networks, CE blocks and evaluation scratch independently
    // of population size. Keep all candidate results for the existing selection rules.
    let internal evaluationBatchSize = 128

    let internal mutateChild mutator (parent: sorterPoolMember) (childOffset: int) =
        let cursor = parent.MutationIndex + UMX.tag childOffset
        SorterModelMutator.makeMutantSorterModelFromIndexAndMod mutator parent.Model cursor parent.MutationMod

    let internal paddedCeLength (rawCeLength: int<ceIndex>) =
        // The raw boundary is inclusive. On short networks the usual 10%
        // allowance can round down to fewer CEs than the boundary requires.
        max (float rawCeLength + 1.0) (float rawCeLength * 1.1)
        |> min (float Int32.MaxValue) |> int |> UMX.tag<ceLength>

    let internal evaluateBatch (options: ParallelOptions) tests limit models =
        options.CancellationToken.ThrowIfCancellationRequested()
        SorterSetEval.makeSorterModelEvalsWithOptions options models limit tests sorterEvalType.V1 (UMX.tag false)

    let evaluateModels (options: ParallelOptions) tests rawCeLength (models: sorterModel array) =
        let evaluate = evaluateBatch options tests (Some (paddedCeLength rawCeLength))
        if models.Length <= evaluationBatchSize then evaluate models
        else
            let results = Array.zeroCreate models.Length
            for offset in 0 .. evaluationBatchSize .. models.Length - 1 do
                options.CancellationToken.ThrowIfCancellationRequested()
                let count = min evaluationBatchSize (models.Length - offset)
                let evaluated = Array.sub models offset count |> evaluate
                Array.blit evaluated 0 results offset count
            results

    let private reevaluateRetained (options: ParallelOptions) tests rawCeLength residentCount (members: sorterPoolMember array) =
        let results = Array.copy members
        let pending = ResizeArray<int>()
        for index = 0 to members.Length - 1 do
            options.CancellationToken.ThrowIfCancellationRequested()
            let memberValue = members[index]
            let saved = memberValue.Evaluation
            if not (index < residentCount && fullSuccess saved && SorterEval.getLastCeIndex saved > rawCeLength) then
                // The materialized ID includes the model, prefix and ordered suffix.
                // A changed cutoff may still produce exactly the same network.
                let materialized = SorterModel.makeSorter memberValue.Model (Some (paddedCeLength rawCeLength))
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
        let required = int settings.InitialSorterModelCount
        // The legacy initial cutoff uses the source's raw length value as an inclusive index.
        let rawCeLength = int models.RawCeLength |> UMX.tag<ceIndex>
        let evaluate = evaluateModels options evaluationTests rawCeLength
        let selected, evaluations = InitialSorterSelection.select settings.InitialSorterSelection required models evaluate
        let selected = Array.zip selected (evaluations |> Option.defaultWith (fun () -> evaluate selected))
        let seeds =
            if required = int settings.PoolCount * int settings.SortersPerPool then
                selected |> Array.chunkBySize (int settings.SortersPerPool)
            else
                Array.init (int settings.PoolCount) (fun poolIndex ->
                    [| for index in poolIndex .. int settings.PoolCount .. required - 1 -> selected[index] |])
        options.CancellationToken.ThrowIfCancellationRequested()
        { Configuration = initialConfiguration settings; SourceId = models.Id; TestsId = SortableTests.getId tests
          RawCeLength = rawCeLength; Seeds = seeds }

    let private evolveWithMeasures measures mode (snapshotGenerations: Set<int<generation>>) (observe: sorterPoolSet -> unit) (options: ParallelOptions) settings mutator (snapshot: sorterPoolSet) tests =
        validatePopulationSettings true settings
        let migration = match mode with Migrating value -> Some value | _ -> None
        let scan = match mode with Scanning value -> Some value | _ -> None
        let diffuse = match mode with Diffusing value -> Some value | _ -> None
        let neighborBreeding = scan.IsSome || diffuse.IsSome
        let populationGenealogy = mode <> Independent
        migration |> Option.iter ToroidalMigration.validate
        scan |> Option.iter ToroidalScan.validate
        diffuse |> Option.iter ToroidalDiffuse.validate
        options.CancellationToken.ThrowIfCancellationRequested()
        SorterPoolSet.validate snapshot |> ignore
        if populationGenealogy then ToroidalMigration.validateCopies snapshot.Pools
        let neighbors = migration |> Option.map (fun _ ->
            ToroidalMigration.neighborIndices snapshot)
        let incoming =
            match mode with
            | Scanning _ -> Some (ToroidalGrid.prepareIncoming options.CancellationToken snapshot)
            | Diffusing _ -> Some (ToroidalDiffuse.prepareIncoming options.CancellationToken snapshot)
            | _ -> None
        if snapshot.Generation > settings.Generations || snapshot.TestsId <> SortableTests.getId tests
           || snapshot.Pools.Length <> int settings.PoolCount
           || (snapshot.Generation = 0<generation> &&
               (let count = snapshot.Pools |> Array.sumBy (fun pool -> pool.Members.Length)
                count > int settings.InitialSorterModelCount
                || (settings.DistinctSorterHashes = distinctSorterHashes.None && count <> int settings.InitialSorterModelCount)))
           || snapshot.Pools |> Array.exists (fun pool -> pool.Members.Length > int settings.SortersPerPool
                                                         || pool.Members |> Array.exists (fun memberValue ->
                                                             memberValue.MutationMod <> settings.MutationMod || memberValue.Lifespan <> settings.Lifespan)) then
            invalidArg "snapshot" "The checkpoint does not match this run's target, tests or pool settings."
        for pool in snapshot.Pools do
            if pool.Members |> Array.exists (fun memberValue ->
                int64 memberValue.MutationIndex + int64 (settings.Generations - snapshot.Generation) * int64 settings.ChildrenPerParent > int64 Int32.MaxValue) then
                invalidArg "settings" "The saved mutation cursor and remaining generations exceed the supported size."
            match pool.Genealogy with
            | Some genealogy when settings.TrackGenealogy && genealogy.Version <> (if populationGenealogy then 2<genealogyVersion> else 1<genealogyVersion>) ->
                invalidArg "snapshot" "The checkpoint's genealogy scope does not match this evolution function."
            | Some genealogy when settings.TrackGenealogy && genealogy.MutatorId <> SorterModelMutator.getId mutator ->
                invalidArg "mutator" "The checkpoint genealogy requires its original mutator configuration."
            | _ -> ()
        let testsId = snapshot.TestsId
        let lattice = snapshot.Lattice
        let settingsFor = PoolSelectionMeasures.byPool measures (fun measure -> { settings with SelectionMeasure = measure }) snapshot
        // Workers write only their own destination's reserve. The global pass
        // consumes and clears it before migration or the next generation.
        let reserves =
            if settings.DistinctSorterHashes = distinctSorterHashes.Global then Array.create snapshot.Pools.Length Array.empty
            else [||]
        let populationCutoff = cutoffHistogram options.CancellationToken settings.SortedFractionForSizeCutoff
        let distinct =
            if settings.DistinctSorterHashes = distinctSorterHashes.Global then
                globalHashFilter options.CancellationToken (snapshot.Pools |> Array.sumBy (fun pool -> pool.Members.Length)) settingsFor reserves
            else id
        let mapPools transform (source: sorterPool array) =
            let maximum = if options.MaxDegreeOfParallelism > 0 then options.MaxDegreeOfParallelism else Environment.ProcessorCount
            // A few large standard pools can use more workers inside evaluation.
            // Scan/diffuse retain their existing destination-pool scheduling.
            let acrossPools = neighborBreeding || (populationGenealogy && source.Length >= maximum)
            if acrossPools && source.Length > 1 then
                // One lease for the synchronous pool phase. Inner mutation and
                // evaluation use one worker, with no nested budget acquisition.
                EvaluationScheduling.run source.Length options (fun leased ->
                    let workers = if leased.MaxDegreeOfParallelism > 0 then leased.MaxDegreeOfParallelism else Environment.ProcessorCount
                    let poolOptions = ParallelOptions(MaxDegreeOfParallelism = min source.Length workers,
                                                      CancellationToken = leased.CancellationToken, TaskScheduler = leased.TaskScheduler)
                    let sequential = ParallelOptions(MaxDegreeOfParallelism = 1,
                                                     CancellationToken = leased.CancellationToken, TaskScheduler = leased.TaskScheduler)
                    EvaluationParallel.mapIndexed poolOptions (transform sequential) source)
            else source |> Array.mapi (transform options)
        let startGeneration = snapshot.Generation
        let evaluationTests = prepareTests options.CancellationToken tests
        let startTracking generation pools =
            if populationGenealogy then
                ({ Generation = generation; TestsId = testsId; Pools = pools; Lattice = lattice }
                 |> SorterPoolGenealogy.startPopulation mutator settings.MutationMod).Pools
            else pools |> Array.map (SorterPoolGenealogy.start generation testsId mutator settings.MutationMod)
        let mutable pools = (SorterPoolSet.toV1 snapshot).Pools
        if not settings.TrackGenealogy then pools <- pools |> Array.map SorterPoolGenealogy.clear
        elif startGeneration < settings.Generations then
            if populationGenealogy then
                if pools |> Array.exists (fun pool -> pool.Genealogy.IsNone) then
                    if pools |> Array.exists (fun pool -> pool.Genealogy.IsSome) then
                        invalidArg "snapshot" "Interacting pools must share one genealogy anchor."
                    pools <- startTracking startGeneration pools
                elif (pools |> Array.map _.Genealogy |> Array.distinct).Length <> 1 then
                    invalidArg "snapshot" "Interacting pools must share one genealogy anchor."
            else
                pools <- pools |> Array.map (fun pool ->
                    if pool.Genealogy.IsSome then pool else SorterPoolGenealogy.start startGeneration testsId mutator settings.MutationMod pool)
        let mutable reported = snapshot
        let report generation =
            options.CancellationToken.ThrowIfCancellationRequested()
            reported <- { Generation = generation; TestsId = testsId; Pools = pools; Lattice = lattice }
            observe reported
            // The saved snapshot describes the interval just completed. Only the
            // subsequent evolving state starts a new interval at this boundary.
            if settings.TrackGenealogy && snapshotGenerations.Contains generation && generation < settings.Generations then
                pools <- startTracking generation pools
        report startGeneration
        let mutable previousDirection = None
        let mutable incomingIndices = Array.empty<int>
        for generation in startGeneration .. 1<generation> .. settings.Generations - 1<generation> do
            options.CancellationToken.ThrowIfCancellationRequested()
            let direction =
                match mode with
                | Scanning scan -> Some (ToroidalScan.activeDimension scan snapshot.Lattice.Value.Dimension generation, 1<latticeDistance>)
                | Diffusing diffuse -> Some (ToroidalDiffuse.direction diffuse generation)
                | _ -> None
            if direction <> previousDirection then
                let axis, step = direction.Value
                incomingIndices <- incoming.Value axis step
                previousDirection <- direction
            let adjust = int generation % int settings.AdjustCeLengthFrequency = 0
            // All destinations, including empty ones, use the same boundary
            // for this transition. Never buffer the population's children.
            let cutoff = if adjust then populationCutoff pools else ValueNone
            // Read only the previous generation while building the next. Each
            // destination owns one incoming family. Parallel neighbor workers retain
            // one pool's candidates each, never all mutants across the lattice.
            let previousPools = pools
            let evolvePool (options: ParallelOptions) destination (pool: sorterPool) =
                options.CancellationToken.ThrowIfCancellationRequested()
                let settings = settingsFor destination
                let rawCeLength = ValueOption.defaultValue pool.RawCeLength cutoff
                let breedingPool = if neighborBreeding then previousPools[incomingIndices[destination]] else pool
                let parents = Array.copy breedingPool.Members
                Array.Sort(parents, memberIdOrder)
                let childMembers = Array.zeroCreate (parents.Length * int settings.ChildrenPerParent)
                for offset in 0 .. evaluationBatchSize .. childMembers.Length - 1 do
                    options.CancellationToken.ThrowIfCancellationRequested()
                    let count = min evaluationBatchSize (childMembers.Length - offset)
                    let childModels =
                        Array.init count (fun index -> offset + index)
                        |> EvaluationParallel.map options (fun index ->
                            let parent = parents[index / int settings.ChildrenPerParent]
                            mutateChild mutator parent (index % int settings.ChildrenPerParent))
                    let evaluations = evaluateModels options evaluationTests rawCeLength childModels
                    for index in 0 .. count - 1 do
                        let childIndex = offset + index
                        let parent = parents[childIndex / int settings.ChildrenPerParent]
                        let cursor = parent.MutationIndex + UMX.tag (childIndex % int settings.ChildrenPerParent)
                        childMembers[childIndex] <- {
                            Id = SorterPoolGenealogy.makeMemberId parent.Id cursor (SorterModelMutator.getId mutator)
                            Model = childModels[index]; MutationIndex = 0<mutationIndex>; MutationMod = parent.MutationMod; Birthday = generation
                            Lifespan = settings.Lifespan; ParentId = Some parent.Id; Evaluation = evaluations[index]; History = SorterPoolHistory.empty }
                // Base the limit on pool capacity, including when the population is smaller.
                let parentCandidateCount = int (Math.Floor(settings.ParentSorterFraction * float settings.SortersPerPool))
                // Residents compete with incoming children. Every resident also
                // breeds toward the chosen neighbor, so advance its cursor even when its children
                // compete elsewhere. Child evaluations use the receiving cutoff.
                // All residents breed, including on their final turn. Expired
                // residents cannot take a parent slot or displace a younger duplicate.
                let residents =
                    if settings.Lifespan = 0<generation> || parentCandidateCount = 0 then pool.Members
                    else pool.Members |> Array.filter (fun m -> not (m.HasExpired(generation + 1<generation>)))
                let parentCandidates = residents |> bestMembers parentCandidateCount settings
                                            (fun m -> { m with MutationIndex = m.MutationIndex + UMX.tag (int settings.ChildrenPerParent) })
                let withinLimit (m: sorterPoolMember) = SorterEval.getLastCeIndex m.Evaluation <= rawCeLength
                let parentCandidates =
                    if adjust then
                        let evaluated = reevaluateRetained options evaluationTests rawCeLength parentCandidates.Length parentCandidates
                        // A shorter replay must not turn a disqualified, unsuccessful
                        // resident into a reserve with an artificially short network.
                        if cutoff.IsNone then evaluated else
                        let keep i (m: sorterPoolMember) =
                            let previous = parentCandidates[i].Evaluation
                            fullSuccess m.Evaluation ||
                            (withinLimit m && (SorterEval.getSortableTestsSubsetId previous <> SortableTestsSubsetId.Default
                                               || SorterEval.getLastCeIndex previous <= rawCeLength))
                        let mutable kept = 0
                        for i = 0 to evaluated.Length - 1 do
                            if keep i evaluated[i] then
                                evaluated[kept] <- evaluated[i]
                                kept <- kept + 1
                        if kept = evaluated.Length then evaluated else Array.take kept evaluated
                    else parentCandidates
                let children =
                    match cutoff with
                    | ValueSome _ when not (Array.forall withinLimit childMembers) -> Array.filter withinLimit childMembers
                    | _ -> childMembers
                let candidates = { pool with RawCeLength = rawCeLength; Members = Array.append parentCandidates children }
                if reserves.Length > 0 then
                    reserves[destination] <- parentCandidates
                let selected = prunePool true parentCandidates.Length settings candidates
                if settings.TrackGenealogy then
                    let survivors = System.Collections.Generic.Dictionary<_, int>()
                    selected.Members |> Array.iteri (fun index memberValue -> survivors.Add(memberValue.Id, index))
                    for index = 0 to childMembers.Length - 1 do
                        let child = childMembers[index]
                        match survivors.TryGetValue child.Id with
                        | true, slot ->
                            let parent = parents[index / int settings.ChildrenPerParent]
                            // Only winners allocate a node. Use the selected member,
                            // whose evaluation may have changed during cutoff adjustment.
                            selected.Members[slot] <-
                                { selected.Members[slot] with
                                    History = SorterPoolHistory.extend (parent.MutationIndex + UMX.tag (index % int settings.ChildrenPerParent)) child.Birthday parent.History }
                        | _ -> ()
                selected
            pools <- mapPools evolvePool previousPools
            // Join every destination before global selection or observation.
            pools <- distinct pools
            match migration, neighbors with
            | Some migration, Some neighbors
                when migration.Interval > 0<generation> && migration.Count > 0<sorterCount>
                     && (generation + 1<generation>) % migration.Interval = 0<generation> ->
                // All exports come from the same completed local generation. No
                // migrant can travel more than one edge during this exchange.
                let exports = pools |> Array.mapi (fun source pool ->
                    pool.Members |> bestMembers (int migration.Count) (settingsFor source) id)
                pools <- pools |> mapPools (fun poolOptions destination pool ->
                    poolOptions.CancellationToken.ThrowIfCancellationRequested()
                    if neighbors[destination].Length = 0 then pool else
                    let incoming = neighbors[destination] |> Array.collect (fun source -> exports[source])
                    let candidates = Array.append pool.Members incoming |> Array.distinctBy _.Id
                    // The receiving pool owns the CE limit. Refresh evaluations
                    // where necessary before comparing local and incoming models.
                    let evaluated = reevaluateRetained poolOptions evaluationTests pool.RawCeLength pool.Members.Length candidates
                    // Residents precede incoming copies and have already advanced this turn.
                    if reserves.Length > 0 then reserves[destination] <- Array.take pool.Members.Length evaluated
                    prunePool true pool.Members.Length (settingsFor destination) { pool with Members = evaluated }) |> distinct
            | _ -> ()
            report (generation + 1<generation>)
        options.CancellationToken.ThrowIfCancellationRequested()
        if populationGenealogy then ToroidalMigration.validateCopies reported.Pools
        SorterPoolSet.validate reported

    let private evolve mode generations observe options settings mutator snapshot tests =
        evolveWithMeasures (PoolSelectionMeasures.uniform settings.SelectionMeasure) mode generations observe options settings mutator snapshot tests

    /// Continue from a complete population checkpoint without selecting or evaluating new seeds.
    let resumeObserved observe options settings mutator snapshot tests =
        evolve Independent Set.empty observe options settings mutator snapshot tests

    /// Permanent snapshot boundaries rebase history; temporary checkpoints do not.
    let resumeObservedWithSnapshots snapshotGenerations observe options settings mutator snapshot tests =
        evolve Independent snapshotGenerations observe options settings mutator snapshot tests

    let resumeObservedMigratingWithSnapshots migration snapshotGenerations observe options settings mutator snapshot tests =
        evolve (Migrating migration) snapshotGenerations observe options settings mutator snapshot tests

    let resumeObservedScanningWithSnapshots scan snapshotGenerations observe options settings mutator snapshot tests =
        evolve (Scanning scan) snapshotGenerations observe options settings mutator snapshot tests

    let resumeObservedDiffusingWithSnapshots diffuse snapshotGenerations observe options settings mutator snapshot tests =
        evolve (Diffusing diffuse) snapshotGenerations observe options settings mutator snapshot tests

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
        if initial.Configuration <> initialConfiguration settings || initial.TestsId <> SortableTests.getId tests then
            invalidArg "initial" "Prepared starting pools do not match the selection settings or tests."
        let pools = initial.Seeds |> Array.mapi (fun poolIndex seeds ->
            let poolId : Guid<sorterPoolId> =
                match settings.InitialSorterSelection with
                | initialSorterSelection.Random (rngType.Smx, seed) -> identity [box "Sortopia.StandardSgd/pool/v2"; box initial.SourceId; box seed; box poolIndex] |> UMX.tag
                | initialSorterSelection.Random _ -> identity [box "Sortopia.StandardSgd/random-pool/v3"; box initial.SourceId; box (InitialSorterSelection.toString settings.InitialSorterSelection); box poolIndex] |> UMX.tag
                | initialSorterSelection.Best _ -> identity [box "Sortopia.StandardSgd/best-pool/v1"; box initial.SourceId; box initial.TestsId; box initial.Configuration; box poolIndex] |> UMX.tag
                | initialSorterSelection.InOrder -> identity [box "Sortopia.StandardSgd/ordered-pool/v1"; box initial.SourceId; box initial.TestsId; box initial.Configuration; box poolIndex] |> UMX.tag
            let members = seeds |> Array.map (fun (model, evaluation) -> {
                Id = identity [box poolId; box (SorterModel.getId model)] |> UMX.tag<sorterPoolMemberId>
                Model = model; MutationIndex = 0<mutationIndex>; MutationMod = settings.MutationMod; Birthday = 0<generation>
                Lifespan = settings.Lifespan; ParentId = None; Evaluation = evaluation; History = SorterPoolHistory.empty })
            { Id = poolId; RawCeLength = initial.RawCeLength; Members = members; Genealogy = None })
        let pools =
            pools |> distinctSeeds options.CancellationToken settings
            |> Array.map (if settings.TrackGenealogy then SorterPoolGenealogy.start 0<generation> (SortableTests.getId tests) mutator settings.MutationMod else id)
        let settings = { settings with InitialSorterModelCount = pools |> Array.sumBy (fun pool -> pool.Members.Length) |> UMX.tag }
        evolve Independent snapshotGenerations observe options settings mutator { Generation = 0<generation>; TestsId = SortableTests.getId tests; Pools = pools; Lattice = None } tests

    let runObservedPrepared observe options settings mutator initial tests =
        runObservedPreparedWithSnapshots Set.empty observe options settings mutator initial tests

    /// Fork selected whole pools into this run's generation zero. Source identities
    /// are retained as provenance; ancestry and birthdays belong to the new run.
    let private runPoolsWithMeasures measures mode snapshotGenerations observe (options: ParallelOptions) settings mutator (source: sorterPoolSet) tests =
        SorterPoolSet.validate source |> ignore
        options.CancellationToken.ThrowIfCancellationRequested()
        if source.TestsId <> SortableTests.getId tests then invalidArg "tests" "Pool-seeded evolution requires the source snapshot's exact SortableTests."
        let settings = { settings with InitialSorterModelCount = source.Pools |> Array.sumBy (fun pool -> pool.Members.Length) |> UMX.tag }
        validatePopulationSettings true settings
        let pools = source.Pools |> Array.map (fun pool ->
            if pool.Members.Length > int settings.SortersPerPool then invalidArg "SorterCountPerPool" "Capacity must accommodate every member of each selected source pool."
            let members = pool.Members |> Array.map (fun memberValue ->
                { memberValue with Birthday = 0<generation>; Lifespan = settings.Lifespan; ParentId = None
                                   History = SorterPoolHistory.empty; MutationMod = settings.MutationMod })
            { pool with Members = members; Genealogy = None })
        let pools = distinctSeeds options.CancellationToken settings pools
        let settings = { settings with InitialSorterModelCount = pools |> Array.sumBy (fun pool -> pool.Members.Length) |> UMX.tag }
        let initial = { source with Generation = 0<generation>; Pools = pools }
        // Anchor after removing duplicate seeds, so generation-zero fingerprints
        // describe exactly the population that observers and storage receive.
        let initial =
            if not settings.TrackGenealogy then initial
            elif mode <> Independent then initial |> SorterPoolGenealogy.startPopulation mutator settings.MutationMod
            else { initial with Pools = pools |> Array.map (SorterPoolGenealogy.start 0<generation> source.TestsId mutator settings.MutationMod) }
        evolveWithMeasures measures mode snapshotGenerations observe options settings mutator initial tests

    let private runPools mode generations observe options settings mutator source tests =
        runPoolsWithMeasures (PoolSelectionMeasures.uniform settings.SelectionMeasure) mode generations observe options settings mutator source tests

    /// Uniform runs and split grids share the same seed, selection and checkpoint paths.
    let runToroidalWithSnapshots measures mode rngType resume generations observe options settings mutator source tests =
        let evolution =
            match mode with
            | toroidalMode.Standard migration -> Migrating migration
            | toroidalMode.Scan scan -> Scanning scan
            | toroidalMode.Diffuse seed -> Diffusing { RngType = rngType; GridDiffusionSeed = seed }
        let run = if resume then evolveWithMeasures else runPoolsWithMeasures
        run measures evolution generations observe options settings mutator source tests

    let runObservedPoolsWithSnapshots snapshotGenerations observe options settings mutator source tests =
        runPools Independent snapshotGenerations observe options settings mutator source tests

    let runObservedMigratingPoolsWithSnapshots migration snapshotGenerations observe options settings mutator source tests =
        runPools (Migrating migration) snapshotGenerations observe options settings mutator source tests

    let runObservedScanningPoolsWithSnapshots scan snapshotGenerations observe options settings mutator source tests =
        runPools (Scanning scan) snapshotGenerations observe options settings mutator source tests

    let runObservedDiffusingPoolsWithSnapshots diffuse snapshotGenerations observe options settings mutator source tests =
        runPools (Diffusing diffuse) snapshotGenerations observe options settings mutator source tests

    let runObservedWithSnapshots snapshotGenerations observe (options: ParallelOptions) settings mutator models tests =
        let evaluationTests = prepareTests options.CancellationToken tests
        let initial = prepareInitialPopulation options settings models evaluationTests
        runObservedPreparedWithSnapshots snapshotGenerations observe options settings mutator initial evaluationTests

    let runObserved observe (options: ParallelOptions) settings mutator models tests =
        runObservedWithSnapshots Set.empty observe options settings mutator models tests

    let run options settings mutator models tests = runObserved ignore options settings mutator models tests
