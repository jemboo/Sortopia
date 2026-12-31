namespace Sortopia.Evaluation.Sgd

open System
open System.Text.Json
open FSharp.UMX
open Sortopia.Sorting
open Sortopia.Evaluation
open Sortopia.Reporting

/// One occupied bin in a joint histogram of evaluated CE length and stage length.
[<CLIMutable>]
type sorterLengthHistogramBin = { CeLength: int<ceLength>; StageLength: int<stageLength>; Count: int<sorterCount> }

[<CLIMutable>]
type successfulPoolScores = { Minimum: float<sorterEvalScore>; Mean: float<sorterEvalScore> }

/// Lightweight population statistics: one row per pool and sampled generation.
[<CLIMutable>]
type sgdPoolStatistics = {
    Generation: int<generation>; PoolIndex: int<sorterPoolIndex>; PoolId: Guid<sorterPoolId>
    MemberCount: int<sorterCount>; SuccessfulCount: int<sorterCount>; SuccessFraction: float
    RawCeLength: int<ceIndex>
    MinimumCeLength: int<ceLength>; MeanCeLength: float<ceLength>; StdDevCeLength: float<ceLength>
    MinimumStageLength: int<stageLength>; MeanStageLength: float<stageLength>; StdDevStageLength: float<stageLength>
    MeanStageCrossings: float<stageCrossings>; MeanReflectiveFraction: float option
    MeanUnsortedCount: float<sortableCount>; MeanScore: float<sorterEvalScore>; MinimumScore: float<sorterEvalScore>
    // None means the saved summary predates histograms; Some [||] means no members in this group.
    // Bins are ordered by (CeLength, StageLength) and contain positive counts only.
    SuccessfulLengthHistogram: sorterLengthHistogramBin array option
    UnsuccessfulLengthHistogram: sorterLengthHistogramBin array option
    // Only mixed pools need separate scores. Length bins alone cannot recover stage crossings.
    SuccessfulScores: successfulPoolScores option
}

/// Sampled population statistics stored as a normal typed database result.
[<CLIMutable>]
type sorterPoolSummarySet = { TestsId: Guid<sortableTestsId>; Rows: sgdPoolStatistics array; Lattice: sorterPoolLattice option }

module SorterPoolSummarySet =
    let private validateHistogram expected (bins: sorterLengthHistogramBin array) =
        if isNull bins then invalidArg "histogram" "A recorded histogram must contain a bin array."
        let mutable previous = -1<ceLength>, -1<stageLength>
        let mutable total = 0L
        for bin in bins do
            if isNull (box bin) || bin.CeLength < 0<ceLength> || bin.StageLength < 0<stageLength> || bin.Count <= 0<sorterCount>
               || (bin.CeLength, bin.StageLength) <= previous then
                invalidArg "histogram" "Histogram bins need nonnegative lengths, positive counts and unique, ordered coordinates."
            previous <- bin.CeLength, bin.StageLength
            total <- total + int64 bin.Count
        if total <> int64 expected then invalidArg "histogram" "Histogram counts do not match the pool's success or failure count."

    let validate (value: sorterPoolSummarySet) =
        if isNull (box value) || %value.TestsId = Guid.Empty || isNull value.Rows || value.Rows.Length = 0 then
            invalidArg "summary" "A pool summary set needs a test identity and sampled rows."
        let mutable previous = -1<generation>, -1<sorterPoolIndex>
        for row in value.Rows do
            if isNull (box row) || %row.PoolId = Guid.Empty || row.Generation < 0<generation> || row.PoolIndex < 0<sorterPoolIndex>
               || row.MemberCount < 0<sorterCount>
               || row.SuccessfulCount < 0<sorterCount> || row.SuccessfulCount > row.MemberCount
               || (row.Generation, row.PoolIndex) <= previous then invalidArg "summary" "Invalid or unordered pool summary."
            if [row.SuccessFraction; float row.MeanCeLength; float row.StdDevCeLength; float row.MeanStageLength; float row.StdDevStageLength;
                float row.MeanStageCrossings; float row.MeanUnsortedCount; float row.MeanScore; float row.MinimumScore]
               |> List.exists (Double.IsFinite >> not) then invalidArg "summary" "Nonfinite pool statistic."
            if row.MeanReflectiveFraction |> Option.exists (Double.IsFinite >> not) then invalidArg "summary" "Nonfinite reflective fraction."
            match row.SuccessfulScores with
            | Some scores when isNull (box scores) || not (Double.IsFinite %scores.Minimum && Double.IsFinite %scores.Mean) ->
                invalidArg "summary" "Invalid successful sorter scores."
            | _ -> ()
            match row.SuccessfulLengthHistogram, row.UnsuccessfulLengthHistogram with
            | Some successful, Some unsuccessful ->
                validateHistogram row.SuccessfulCount successful
                validateHistogram (row.MemberCount - row.SuccessfulCount) unsuccessful
            | None, None -> () // Older stored summaries have neither histogram.
            | _ -> invalidArg "summary" "Success and failure histograms must be recorded together."
            previous <- row.Generation, row.PoolIndex
        value.Lattice |> Option.iter (fun lattice ->
            SorterPoolLattice.validate (lattice.Positions |> Map.keys) lattice |> ignore
            let sampled = System.Collections.Generic.HashSet<_>()
            if value.Rows |> Array.exists (fun row -> not (sampled.Add(row.Generation, row.PoolId))) then
                invalidArg "summary" "A pool can have only one sample per generation."
            if value.Rows |> Array.exists (fun row -> not (Map.containsKey row.PoolId lattice.Positions)) then
                invalidArg "summary" "Every sampled pool must have a lattice position.")
        value

module EvolutionReports =
    /// Recover a mixed pool's missing successful scores when its saved bins contain
    /// all the inputs to the measure. Successful sorters have zero unsorted inputs.
    let recoverSuccessfulScores measure (row: sgdPoolStatistics) =
        match row.SuccessfulLengthHistogram with
        | Some bins when row.SuccessfulScores.IsNone && row.SuccessfulCount > 0<sorterCount> && row.SuccessfulCount < row.MemberCount ->
            let weighted weight (bin: sorterLengthHistogramBin) = float bin.CeLength + float bin.StageLength * weight
            let score : (sorterLengthHistogramBin -> float) option =
                match measure with
                | CeLength _ -> Some (fun bin -> float bin.CeLength)
                | StageLength _ -> Some (fun bin -> float bin.StageLength)
                | UnsortedCount _ -> Some (fun _ -> 0.0)
                | CeSt m when %m.StageCrossingWeight = 0.0 -> Some (weighted %m.StageWeight)
                | CeStUc m -> Some (weighted %m.StageWeight)
                | CeSt _ -> None
            match score with
            | None -> row
            | Some read ->
                let mutable minimum, total = Double.PositiveInfinity, 0.0
                for bin in bins do
                    let value = read bin
                    minimum <- min minimum value
                    total <- total + value * float bin.Count
                let mean = total / float row.SuccessfulCount
                if Double.IsFinite minimum && Double.IsFinite mean then
                    { row with SuccessfulScores = Some { Minimum = UMX.tag minimum; Mean = UMX.tag mean } }
                else row
        | _ -> row

    let private histogram evaluations =
        evaluations
        |> Array.countBy (fun value -> SorterEval.getCeLength value, SorterEval.getStageLength value)
        |> Array.sortBy fst
        |> Array.map (fun ((ces, stages), count) -> { CeLength = ces; StageLength = stages; Count = UMX.tag count })

    let private asFloat (value: int<'u>) : float<'u> = float value |> UMX.tag

    // Empty-pool fields use finite zero placeholders in the existing wire schema.
    // MemberCount distinguishes missing statistics from real zero-valued metrics.
    let private meanOrZero (values: float<'u> array) = Array.sum values / float (max 1 values.Length)
    let private minOrZero (values: int<'u> array) = if Array.isEmpty values then UMX.tag 0 else Array.min values

    let private stats get evaluations =
        let counts = evaluations |> Array.map get
        let values = counts |> Array.map asFloat
        let mean = meanOrZero values
        minOrZero counts, mean, sqrt (values |> Array.map (fun value -> (value - mean) * (value - mean)) |> meanOrZero)

    let summarizeByPool scoreFor (snapshot: sorterPoolSet) =
        snapshot.Pools |> Array.mapi (fun index pool ->
            let score = scoreFor index
            let evaluations = pool.Members |> Array.map _.Evaluation
            let minCe, meanCe, sdCe = stats SorterEval.getCeLength evaluations
            let minStage, meanStage, sdStage = stats SorterEval.getStageLength evaluations
            let successful, unsuccessful = evaluations |> Array.partition SorterEval.getIsSorted
            let sorted = successful.Length
            let ratios = evaluations |> Array.choose (fun value ->
                let ces = int (SorterEval.getCeLength value)
                if ces = 0 then None else Some (float (SorterEval.getReflectiveCount value) / float ces))
            let scores = evaluations |> Array.map score
            let successfulScores =
                if sorted = 0 || sorted = evaluations.Length then None
                else
                    let mutable minimum, total = UMX.tag<sorterEvalScore> Double.PositiveInfinity, 0.0<sorterEvalScore>
                    for i = 0 to evaluations.Length - 1 do
                        if SorterEval.getIsSorted evaluations[i] then
                            minimum <- min minimum scores[i]
                            total <- total + scores[i]
                    Some { Minimum = minimum; Mean = total / float sorted }
            { Generation = snapshot.Generation; PoolIndex = UMX.tag index; PoolId = pool.Id
              MemberCount = UMX.tag evaluations.Length; SuccessfulCount = UMX.tag sorted; SuccessFraction = float sorted / float (max 1 evaluations.Length)
              RawCeLength = pool.RawCeLength; MinimumCeLength = minCe; MeanCeLength = meanCe; StdDevCeLength = sdCe
              MinimumStageLength = minStage; MeanStageLength = meanStage; StdDevStageLength = sdStage
              MeanStageCrossings = evaluations |> Array.map (SorterEval.getStageCrossingsCount >> asFloat) |> meanOrZero
              MeanReflectiveFraction = if ratios.Length = 0 || ratios.Length <> evaluations.Length then None else Some (Array.average ratios)
              MeanUnsortedCount = evaluations |> Array.map (SorterEval.getUnsortedCount >> asFloat) |> meanOrZero
              MeanScore = meanOrZero scores; MinimumScore = if Array.isEmpty scores then 0.0<sorterEvalScore> else Array.min scores
              SuccessfulLengthHistogram = Some (histogram successful)
              UnsuccessfulLengthHistogram = Some (histogram unsuccessful)
              SuccessfulScores = successfulScores })

    let summarize measure snapshot =
        let score = SorterEvalFunctions.getFunctionForMeasure measure
        summarizeByPool (fun _ -> score) snapshot

    let columns = [|
        for name in ["Generation"; "PoolIndex"; "MemberCount"; "SuccessfulCount"; "RawCeLength"; "MinimumCeLength"; "MinimumStageLength"] do
            { Name = name; ValueType = reportValueType.Integer }
        { Name = "PoolId"; ValueType = reportValueType.Identifier }
        for name in ["SuccessFraction"; "MeanCeLength"; "StdDevCeLength"; "MeanStageLength"; "StdDevStageLength"; "MeanStageCrossings"; "MeanReflectiveFraction"; "MeanUnsortedCount"; "MeanScore"; "MinimumScore"] do
            { Name = name; ValueType = reportValueType.Number }
        for name in ["SuccessfulLengthHistogram"; "UnsuccessfulLengthHistogram"] do
            { Name = name; ValueType = reportValueType.Text } |]

    let private histogramValue (bins: sorterLengthHistogramBin array option) =
        bins |> Option.map (fun values ->
                 values |> Array.map (fun bin -> [|int bin.CeLength; int bin.StageLength; int bin.Count|])
                        |> JsonSerializer.Serialize |> reportValue.Text)
             |> Option.defaultValue reportValue.Missing

    let row (value: sgdPoolStatistics) = ReportRow.create [
        for name, number in ["Generation", int value.Generation; "PoolIndex", int value.PoolIndex; "MemberCount", int value.MemberCount; "SuccessfulCount", int value.SuccessfulCount
                             "RawCeLength", int value.RawCeLength; "MinimumCeLength", int value.MinimumCeLength; "MinimumStageLength", int value.MinimumStageLength] do
            yield name, if value.MemberCount = 0<sorterCount> && (name = "MinimumCeLength" || name = "MinimumStageLength") then reportValue.Missing else reportValue.Integer (int64 number)
        yield "PoolId", reportValue.Identifier %value.PoolId
        for name, number in ["SuccessFraction", value.SuccessFraction; "MeanCeLength", float value.MeanCeLength; "StdDevCeLength", float value.StdDevCeLength
                             "MeanStageLength", float value.MeanStageLength; "StdDevStageLength", float value.StdDevStageLength; "MeanStageCrossings", float value.MeanStageCrossings
                             "MeanUnsortedCount", float value.MeanUnsortedCount; "MeanScore", float value.MeanScore; "MinimumScore", float value.MinimumScore] do
            yield name, if value.MemberCount = 0<sorterCount> then reportValue.Missing else reportValue.Number number
        yield "MeanReflectiveFraction", value.MeanReflectiveFraction |> Option.map reportValue.Number |> Option.defaultValue reportValue.Missing
        yield "SuccessfulLengthHistogram", histogramValue value.SuccessfulLengthHistogram
        yield "UnsuccessfulLengthHistogram", histogramValue value.UnsuccessfulLengthHistogram ]
