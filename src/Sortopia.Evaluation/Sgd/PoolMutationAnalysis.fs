namespace Sortopia.Evaluation.Sgd

open System
open System.Collections.Generic
open System.Threading
open System.Threading.Tasks
open FSharp.UMX
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Inputs
open Sortopia.Sorting.Networks
open Sortopia.Evaluation

[<RequireQualifiedAccess>]
type mutationEvaluationLength =
    | SgdCutoff
    | FullLength
    /// Exact mutable suffix length, without SGD's allowance. The prefix is always retained.
    | CustomCeLimit of int<ceLength>

/// The original identity of a parent, before regrouping by cutoff or assigning
/// local IDs to migrant copies in the merged pool.
[<Struct>]
type mutationParentOrigin = {
    PoolIndex: int
    Position: latticePoint option
    MemberId: Guid<sorterPoolMemberId>
}

/// The merged pool retains every occurrence. Ranges preserve the original evaluation
/// cutoff for each parent without keeping the rest of the snapshot alive.
type mergedSorterPool internal (pool: sorterPool, testsId, ranges: (int * int * int<ceIndex>) array,
                                origins: mutationParentOrigin array, maxChildren: int, gridWidth: int) =
    member _.Pool = pool
    member _.TestsId: Guid<sortableTestsId> = testsId
    member _.MaxSgdCeLimit = StandardSgd.paddedCeLength pool.RawCeLength
    member _.MaxChildrenPerParent = maxChildren
    member internal _.Ranges = ranges
    member internal _.Origins = origins
    member internal _.GridWidth = gridWidth

type mutationProfile = {
    SuccessfulParents: int
    DistinctParents: int
    Mutants: int64
    Successful: int64
    DistinctHashes: int
    SharedHashes: int
    OwnParentMatches: int64
    OtherParentMatches: int64
}
with
    member this.Duplicates = this.Mutants - int64 this.DistinctHashes
    member this.ParentMatches = this.OwnParentMatches + this.OtherParentMatches
    member this.NovelMutants = this.Mutants - this.ParentMatches
    member this.NovelHashes = this.DistinctHashes - this.SharedHashes

[<Struct>]
type parentMutationCounts = {
    Mutants: int
    DistinctHashes: int
    NovelHashes: int
    OwnParentMatches: int
    OtherParentMatches: int
}
with
    member this.Duplicates = this.Mutants - this.DistinctHashes
    member this.NovelMutants = this.Mutants - this.OwnParentMatches - this.OtherParentMatches

/// One occupied bin for a single parent's evaluated offspring. Repeated hashes count separately.
[<Struct>]
type mutantLengthBin = {
    CeLength: int<ceLength>
    StageLength: int<stageLength>
    Mutants: int
    Successful: int
}

type parentMutationProfile = {
    Origin: mutationParentOrigin
    ParentSuccessful: bool
    /// The comparison score at the selected evaluation length, when a measure is available.
    ParentScore: float<sorterEvalScore> option
    /// Minimum score among all passing mutants, including hashes already seen in the parent pool.
    BestSuccessfulScore: float<sorterEvalScore> option
    /// The exact sequence used for the winning mutant's hash, including the fixed prefix.
    BestMutant: stageSequence option
    All: parentMutationCounts
    SuccessfulOnly: parentMutationCounts
    /// Distinct new passing hashes that beat this parent's score, if a measure is available.
    ImprovedSuccessful: int option
    LengthHistogram: mutantLengthBin array
}

type mutationProfiles = {
    All: mutationProfile
    SuccessfulOnly: mutationProfile
    ByParent: parentMutationProfile array
}

module PoolMutationAnalysis =
    let merge (snapshot: sorterPoolSet) (ids: IReadOnlySet<Guid<sorterPoolId>>) (token: CancellationToken) =
        token.ThrowIfCancellationRequested()
        let pools =
            [| for index = 0 to snapshot.Pools.Length - 1 do
                   let pool = snapshot.Pools[index]
                   if ids.Contains pool.Id then yield struct (index, pool) |]
        if pools.Length <> ids.Count then invalidOp "The selected pools do not match the saved snapshot."
        let members = Array.zeroCreate<sorterPoolMember> (pools |> Array.sumBy (fun struct (_, pool) -> pool.Members.Length))
        if members.Length = 0 then invalidOp "The selected region has no members at this generation."
        let origins = Array.zeroCreate<mutationParentOrigin> members.Length
        let memberIds = HashSet<Guid<sorterPoolMemberId>>()
        let mutable offset, maxIndex = 0, 0
        let ranges =
            pools |> Array.filter (fun struct (_, pool) -> pool.Members.Length > 0)
            |> Array.groupBy (fun struct (_, pool) -> pool.RawCeLength)
            |> Array.map (fun (cutoff, group) ->
                let start = offset
                for struct (poolIndex, pool) in group do
                    token.ThrowIfCancellationRequested()
                    let position = SorterPoolSet.tryGetPosition pool.Id snapshot
                    // History belongs to the original pool's genealogy. Migrant copies
                    // need distinct local IDs but keep their original model and cursor.
                    for parent in (SorterPoolGenealogy.clear pool).Members do
                        origins[offset] <- { PoolIndex = poolIndex; Position = position; MemberId = parent.Id }
                        members[offset] <-
                            if memberIds.Add parent.Id then parent
                            else
                                let id = UMX.tag<sorterPoolMemberId> (Guid.NewGuid())
                                memberIds.Add id |> ignore
                                { parent with Id = id }
                        maxIndex <- max maxIndex (int parent.MutationIndex)
                        offset <- offset + 1
                start, offset - start, cutoff)
        let merged = { Id = UMX.tag (Guid.NewGuid()); Members = members; Genealogy = None
                       RawCeLength = ranges |> Array.map (fun (_, _, cutoff) -> cutoff) |> Array.max }
        let capacity = if maxIndex = 0 then Int32.MaxValue else Int32.MaxValue - maxIndex + 1
        let width = snapshot.Lattice |> Option.map (fun lattice -> int lattice.Lengths[0]) |> Option.defaultValue 0
        mergedSorterPool(merged, snapshot.TestsId, ranges, origins, capacity, width)

    // Children arrive in parent order, even when a batch splits a family. Reuse
    // one set per filter and discard its hashes when the last sibling arrives.
    type private ParentCounter(parentHashes: HashSet<int<sequenceHash>>) =
        let seen = HashSet<int<sequenceHash>>()
        let mutable total, novel, own, other = 0, 0, 0, 0

        member _.Add(hash, ownMatch) =
            total <- total + 1
            let first = seen.Add hash
            if ownMatch then own <- own + 1
            elif parentHashes.Contains hash then other <- other + 1
            elif first then novel <- novel + 1

        member _.Finish() =
            let result =
                { Mutants = total; DistinctHashes = seen.Count; NovelHashes = novel
                  OwnParentMatches = own; OtherParentMatches = other }
            seen.Clear()
            total <- 0
            novel <- 0
            own <- 0
            other <- 0
            result

    let private evaluationRanges (source: mergedSorterPool) length =
        let common limit = [| 0, source.Pool.Members.Length, limit |]
        match length with
        | mutationEvaluationLength.SgdCutoff ->
            source.Ranges |> Array.map (fun (start, count, raw) -> start, count, Some (StandardSgd.paddedCeLength raw))
        | mutationEvaluationLength.FullLength -> common None
        | mutationEvaluationLength.CustomCeLimit limit ->
            if int limit <= 0 then invalidArg "length" "Enter a positive CE limit."
            common (Some limit)

    /// Count both populations in the same evaluation pass. Keep two counts per
    /// hash so filtering never assumes that a hash uniquely determines success.
    let evaluateProfilesWithMeasures (options: ParallelOptions) tests mutator (source: mergedSorterPool)
                                     evaluationLength measures (childrenPerParent: int) (progress: IProgress<int64>) =
        let token = options.CancellationToken
        token.ThrowIfCancellationRequested()
        if SortableTests.getId tests <> source.TestsId then invalidArg "tests" "The snapshot requires its original SortableTests."
        if childrenPerParent < 1 || childrenPerParent > source.MaxChildrenPerParent then
            invalidArg "childrenPerParent" "Enter a positive count that fits every parent's remaining mutation indices."
        let parents = source.Pool.Members
        let ranges = evaluationRanges source evaluationLength
        let timer = Diagnostics.Stopwatch.StartNew()
        let report completed =
            if timer.ElapsedMilliseconds >= 100L then
                progress.Report completed
                timer.Restart()

        // A saved evaluation can predate the pool's current cutoff. Evaluate all
        // parents first so even the first child can match a parent in a later batch.
        let parentHashes = HashSet<int<sequenceHash>>()
        let successfulParentHashes = HashSet<int<sequenceHash>>()
        let ownHashes = Array.zeroCreate<struct (int<sequenceHash> * bool)> parents.Length
        let scoring =
            measures |> Option.map (fun pair ->
                let score = PoolSelectionMeasures.byPosition pair SorterEvalFunctions.getFunctionForMeasure source.GridWidth
                (fun index -> score source.Origins[index].Position), Array.zeroCreate<float<sorterEvalScore>> parents.Length)
        let mutable successfulParents = 0
        for start, length, limit in ranges do
            for offset in 0 .. StandardSgd.evaluationBatchSize .. length - 1 do
                token.ThrowIfCancellationRequested()
                let count = min StandardSgd.evaluationBatchSize (length - offset)
                let models = Array.init count (fun i -> parents[start + offset + i].Model)
                let evaluations = StandardSgd.evaluateBatch options tests limit models
                for i = 0 to count - 1 do
                    let hash = SorterEval.getSequenceHash evaluations[i]
                    let passed = SorterEval.getIsSorted evaluations[i]
                    ownHashes[start + offset + i] <- struct (hash, passed)
                    match scoring with
                    | Some (score, parentScores) -> parentScores[start + offset + i] <- score (start + offset + i) evaluations[i]
                    | None -> ()
                    parentHashes.Add hash |> ignore
                    if passed then
                        successfulParents <- successfulParents + 1
                        successfulParentHashes.Add hash |> ignore
                report (int64 (start + offset + count))

        let counts = Dictionary<int<sequenceHash>, struct (int64 * int64)>()
        let byParent = Array.zeroCreate<parentMutationProfile> parents.Length
        let allChildren = ParentCounter(parentHashes)
        let successfulChildren = ParentCounter(successfulParentHashes)
        let improvedHashes = HashSet<int<sequenceHash>>()
        // Siblings stay contiguous across batch boundaries. Keep just one working histogram.
        let bins = Dictionary<struct (int<ceLength> * int<stageLength>), struct (int * int)>()
        let finishHistogram () =
            let histogram =
                [| for KeyValue(struct (ces, stages), struct (total, passed)) in bins ->
                       { CeLength = ces; StageLength = stages; Mutants = total; Successful = passed } |]
            bins.Clear()
            histogram
        let mutable bestMutant = None
        let mutable completed, successful, own, successfulOwn = 0L, 0L, 0L, 0L
        let n = int64 childrenPerParent
        for start, length, limit in ranges do
            let total = int64 length * n
            let mutable offset = 0L
            while offset < total do
                token.ThrowIfCancellationRequested()
                let count = min (int64 StandardSgd.evaluationBatchSize) (total - offset) |> int
                let parentIndex index = start + int ((offset + int64 index) / n)
                let children =
                    Array.init count id
                    |> EvaluationParallel.map options (fun index ->
                        StandardSgd.mutateChild mutator parents[parentIndex index] (int ((offset + int64 index) % n)))
                let evaluations = SorterSetEval.evaluateBatchWithStages options children limit tests
                for i = 0 to count - 1 do
                    let struct (evaluation, stages) = evaluations[i]
                    let hash = SorterEval.getSequenceHash evaluation
                    let passed = SorterEval.getIsSorted evaluation
                    let bin = struct (SorterEval.getCeLength evaluation, SorterEval.getStageLength evaluation)
                    let struct (attempts, passes) = bins.GetValueOrDefault(bin)
                    bins[bin] <- struct (attempts + 1, if passed then passes + 1 else passes)
                    let struct (all, successes) = counts.GetValueOrDefault(hash)
                    counts[hash] <- struct (all + 1L, if passed then successes + 1L else successes)
                    if passed then successful <- successful + 1L
                    let index = parentIndex i
                    let struct (parentHash, parentPassed) = ownHashes[index]
                    let matchesParent = hash = parentHash
                    allChildren.Add(hash, matchesParent)
                    if passed then
                        successfulChildren.Add(hash, parentPassed && matchesParent)
                        // Score every passing occurrence before applying novelty and deduplication.
                        match scoring with
                        | Some (score, parentScores) ->
                            let childScore = score index evaluation
                            // Keep the first minimum in mutation order, even across batch boundaries.
                            match bestMutant with
                            | Some (best, _) when best <= childScore -> ()
                            | _ -> bestMutant <- Some (childScore, stages)
                            if childScore < parentScores[index] && not (successfulParentHashes.Contains hash) then
                                improvedHashes.Add hash |> ignore
                        | None -> ()
                    if (offset + int64 i + 1L) % n = 0L then
                        let all = allChildren.Finish()
                        let successes = successfulChildren.Finish()
                        own <- own + int64 all.OwnParentMatches
                        successfulOwn <- successfulOwn + int64 successes.OwnParentMatches
                        byParent[index] <-
                            { Origin = source.Origins[index]; ParentSuccessful = parentPassed
                              ParentScore = scoring |> Option.map (fun (_, parentScores) -> parentScores[index])
                              BestSuccessfulScore = bestMutant |> Option.map fst
                              BestMutant = bestMutant |> Option.map snd
                              All = all; SuccessfulOnly = successes
                              LengthHistogram = finishHistogram ()
                              ImprovedSuccessful = if scoring.IsSome then Some improvedHashes.Count else None }
                        improvedHashes.Clear()
                        bestMutant <- None
                offset <- offset + int64 count
                completed <- completed + int64 count
                report (int64 parents.Length + completed)

        let profile (includedParents: HashSet<int<sequenceHash>>) total ownMatches onlySuccessful =
            let mutable distinct, shared, matches = 0, 0, 0L
            for KeyValue(hash, struct (all, successes)) in counts do
                token.ThrowIfCancellationRequested()
                let copies = if onlySuccessful then successes else all
                if copies > 0L then
                    distinct <- distinct + 1
                    if includedParents.Contains hash then
                        shared <- shared + 1
                        matches <- matches + copies
            { SuccessfulParents = successfulParents; DistinctParents = includedParents.Count
              Mutants = total; Successful = successful; DistinctHashes = distinct; SharedHashes = shared
              OwnParentMatches = ownMatches; OtherParentMatches = matches - ownMatches }
        { All = profile parentHashes completed own false
          SuccessfulOnly = profile successfulParentHashes successful successfulOwn true
          ByParent = byParent }

    let evaluateProfilesWithMeasure options tests mutator source evaluationLength measure childrenPerParent progress =
        evaluateProfilesWithMeasures options tests mutator source evaluationLength
            (Option.map PoolSelectionMeasures.uniform measure) childrenPerParent progress

    let evaluateProfiles options tests mutator source evaluationLength childrenPerParent progress =
        evaluateProfilesWithMeasure options tests mutator source evaluationLength None childrenPerParent progress

    let evaluate options tests mutator source evaluationLength childrenPerParent progress =
        (evaluateProfiles options tests mutator source evaluationLength childrenPerParent progress).All
