namespace Sortopia.Evaluation.Sgd

open System
open System.Globalization
open System.Text.RegularExpressions
open FSharp.UMX
open Sortopia.Core
open Sortopia.Models.Sorting
open Sortopia.Evaluation

[<RequireQualifiedAccess>]
type initialSorterSelection =
    | Random of RngType: rngType * Seed: int
    | Best of EvalMeasure: sorterEvalMeasure * DistinctSorterHashes: bool
    | InOrder

/// Shared source selection for input generators and evolution. Random selection
/// does not evaluate candidates; Best returns evaluations for reuse by evolution.
module InitialSorterSelection =
    let defaultValue = initialSorterSelection.Random (rngType.Smx, 0)

    let validate selection =
        if isNull (box selection) then nullArg "selection"
        match selection with
        | initialSorterSelection.InOrder -> ()
        | initialSorterSelection.Random (rng, seed) ->
            if isNull (box rng) then nullArg "rng"
            if seed < 0 then invalidArg "seed" "Seed must be a nonnegative 32-bit integer."
        | initialSorterSelection.Best (measure, _) ->
            if isNull (box measure) then nullArg "measure"
            let weights =
                match measure with
                | sorterEvalMeasure.CeSt value -> [float value.StageWeight; float value.StageCrossingWeight]
                | sorterEvalMeasure.CeStUc value -> [float value.StageWeight; float value.UnsortedWeight]
                | _ -> []
            if weights |> List.exists (Double.IsFinite >> not) then invalidArg "measure" "Scoring weights must be finite."

    let toString selection =
        validate selection
        match selection with
        | initialSorterSelection.InOrder -> "InOrder"
        | initialSorterSelection.Random (rng, seed) -> $"Random(rng={RngType.toString rng}, seed={seed.ToString(CultureInfo.InvariantCulture)})"
        | initialSorterSelection.Best (measure, distinct) -> $"Best(distinct={string distinct |> _.ToLowerInvariant()}, measure={SorterEvalMeasure.toCompactString measure})"

    let fromString (text: string) =
        if isNull text then nullArg "text"
        let random = Regex.Match(text.Trim(), @"^Random\(\s*rng\s*=\s*(LCG|Net|SplitMix64)\s*,\s*seed\s*=\s*([0-9]+)\s*\)$", RegexOptions.CultureInvariant)
        let best = Regex.Match(text.Trim(), @"^Best\(\s*distinct\s*=\s*(true|false)\s*,\s*measure\s*=\s*(.+)\)$", RegexOptions.CultureInvariant)
        let parsed =
            if text.Trim() = "InOrder" then initialSorterSelection.InOrder
            elif random.Success then
                match Int32.TryParse(random.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture) with
                | true, seed -> initialSorterSelection.Random (RngType.fromString random.Groups[1].Value, seed)
                | _ -> invalidArg "selection" "Seed must be a nonnegative 32-bit integer."
            elif best.Success then
                match SorterEvalMeasure.fromCompactStringOpt (best.Groups[2].Value.Trim()) with
                | Some measure -> initialSorterSelection.Best (measure, Boolean.Parse best.Groups[1].Value)
                | None -> invalidArg "selection" "Enter a valid scoring measure for Best selection."
            else invalidArg "selection" "Choose InOrder, Random with an RNG and seed, or Best with a scoring measure and duplicate policy."
        validate parsed
        parsed

    let tryParse text =
        try Some (fromString text) with :? ArgumentException -> None

    /// Explicit conversion of old flat configurations; no settings are silently discarded.
    let fromLegacy mode seed measure distinct =
        let selection =
            match mode with
            | "Random" -> initialSorterSelection.Random (rngType.Smx, seed)
            | "Best" -> initialSorterSelection.Best (measure, distinct)
            | _ -> invalidArg "mode" "Choose Random or Best."
        validate selection
        selection

    let private selectCore upTo selection count (models: sorterModelSet) evaluate =
        validate selection
        if count < 1 then invalidArg "InitialSorterModelCount" "Must be positive."
        let allModels = models.SorterModels
        if not upTo && allModels.Length < count then
            invalidArg "models" $"Selection needs {count} starting models; the source contains {allModels.Length}."
        let count = min count allModels.Length
        match selection with
        | initialSorterSelection.InOrder -> allModels |> Array.take count, None
        | initialSorterSelection.Random (kind, seed) ->
            // Partial Fisher-Yates with unbiased bounded draws; the source returns
            // a copy in canonical order, independent of insertion order.
            let rng : IRando =
                match kind with
                | rngType.Smx -> randomSplitMix64(UMX.tag (uint64 seed))
                | rngType.Lcg -> randomLcg(UMX.tag (uint64 seed))
                | rngType.Net -> randomNet(UMX.tag seed)
            let nextIndex modulus =
                let threshold = UInt32.MaxValue - UInt32.MaxValue % uint32 modulus
                let mutable value = rng.NextUInt()
                while value >= threshold do value <- rng.NextUInt()
                int (value % uint32 modulus)
            for index in 0 .. count - 1 do
                let selected = index + nextIndex (allModels.Length - index)
                let temp = allModels[index]
                allModels[index] <- allModels[selected]
                allModels[selected] <- temp
            allModels |> Array.take count, None
        | initialSorterSelection.Best (measure, distinctHashes) ->
            let evaluations = evaluate allModels
            let eligible = SorterEvalFunctions.filterEvaluations measure evaluations |> Seq.map SorterEval.getSorterId |> Set.ofSeq
            let score = SorterEvalFunctions.getFunctionForMeasure measure
            let ranked = Array.zip allModels evaluations
                         |> Array.filter (fun (_, evaluation) -> Set.contains (SorterEval.getSorterId evaluation) eligible)
                         |> Array.sortBy (fun (model, evaluation) -> float (score evaluation), SorterModel.getId model)
            let ranked = if distinctHashes then ranked |> Array.distinctBy (snd >> SorterEval.getSequenceHash) else ranked
            if not upTo && ranked.Length < count then
                invalidArg "models" $"Best selection needs {count} eligible models; only {ranked.Length} remain after the evaluation and duplicate filters."
            let selected, evaluations = ranked |> Array.take (min count ranked.Length) |> Array.unzip
            selected, Some evaluations

    /// Select an exact population; insufficient eligible models remain an error.
    let select selection count models evaluate = selectCore false selection count models evaluate

    /// Select at most count eligible models, without repeating any model.
    let selectUpTo selection count models evaluate = selectCore true selection count models evaluate
