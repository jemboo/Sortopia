namespace Sortopia.Evaluation.Sgd

open System
open System.Globalization
open System.Text.RegularExpressions
open FSharp.UMX
open Sortopia.Core
open Sortopia.Evaluation

[<RequireQualifiedAccess>]
type poolScoreAggregation = Mean | BestMember

[<RequireQualifiedAccess>]
type initialPoolSelection =
    | Random of RngType: rngType * Seed: int
    | Best of EvalMeasure: sorterEvalMeasure * Aggregation: poolScoreAggregation

/// Select whole pools, preserving members, cutoffs and mutation cursors.
module InitialPoolSelection =
    let defaultValue = initialPoolSelection.Random (rngType.Smx, 0)

    let validate selection =
        if isNull (box selection) then nullArg "selection"
        match selection with
        | initialPoolSelection.Random (rng, seed) -> InitialSorterSelection.validate (initialSorterSelection.Random (rng, seed))
        | initialPoolSelection.Best (measure, aggregation) ->
            InitialSorterSelection.validate (initialSorterSelection.Best (measure, false))
            if isNull (box aggregation) then nullArg "aggregation"

    let toString selection =
        validate selection
        match selection with
        | initialPoolSelection.Random (rng, seed) -> $"Random(rng={RngType.toString rng}, seed={seed.ToString(CultureInfo.InvariantCulture)})"
        | initialPoolSelection.Best (measure, aggregation) -> $"Best(aggregation={aggregation}, measure={SorterEvalMeasure.toCompactString measure})"

    let fromString (text: string) =
        if isNull text then nullArg "text"
        let best = Regex.Match(text.Trim(), @"^Best\(\s*aggregation\s*=\s*(Mean|BestMember)\s*,\s*measure\s*=\s*(.+)\)$", RegexOptions.CultureInvariant)
        let value =
            if best.Success then
                let measure = SorterEvalMeasure.fromCompactStringOpt (best.Groups[2].Value.Trim())
                              |> Option.defaultWith (fun () -> invalidArg "selection" "Enter a valid pool scoring measure.")
                initialPoolSelection.Best (measure, if best.Groups[1].Value = "Mean" then poolScoreAggregation.Mean else poolScoreAggregation.BestMember)
            else
                match InitialSorterSelection.tryParse text with
                | Some (initialSorterSelection.Random (rng, seed)) -> initialPoolSelection.Random (rng, seed)
                | _ -> invalidArg "selection" "Choose Random(rng, seed) or Best(aggregation=Mean or BestMember, measure)."
        validate value
        value

    let tryParse text = try Some (fromString text) with :? ArgumentException -> None

    /// Compact scores let file-backed callers select without retaining source models.
    let score selection (pool: sorterPool) =
        match selection with
        | initialPoolSelection.Random _ -> Some 0.0
        | initialPoolSelection.Best (measure, aggregation) ->
            let evaluate = SorterEvalFunctions.getFunctionForMeasure measure
            let scores = pool.Members |> Seq.map _.Evaluation |> SorterEvalFunctions.filterEvaluations measure
                         |> Seq.map (evaluate >> float) |> Seq.toArray
            if scores.Length = 0 then None else
            if scores |> Array.exists (Double.IsFinite >> not) then invalidArg "source" "Pool selection requires finite scores."
            Some (match aggregation with poolScoreAggregation.Mean -> Array.average scores | poolScoreAggregation.BestMember -> Array.min scores)

    let selectIds selection count (candidates: (Guid<sorterPoolId> * float option) array) =
        validate selection
        if count < 1 then invalidArg "SorterPoolCount" "Select at least one pool."
        let pools = candidates |> Array.sortBy fst
        if count > pools.Length then invalidArg "SorterPoolCount" $"Requested {count} pools; the source contains {pools.Length}."
        match selection with
        | initialPoolSelection.Random (kind, seed) ->
            let rng: IRando =
                match kind with
                | rngType.Smx -> randomSplitMix64(UMX.tag (uint64 seed))
                | rngType.Lcg -> randomLcg(UMX.tag (uint64 seed))
                | rngType.Net -> randomNet(UMX.tag seed)
            let next modulus =
                let threshold = UInt32.MaxValue - UInt32.MaxValue % uint32 modulus
                let mutable value = rng.NextUInt()
                while value >= threshold do value <- rng.NextUInt()
                int (value % uint32 modulus)
            for index in 0 .. count - 1 do
                let chosen = index + next (pools.Length - index)
                let previous = pools[index]
                pools[index] <- pools[chosen]
                pools[chosen] <- previous
            Array.take count pools |> Array.map fst
        | initialPoolSelection.Best _ ->
            let ranked = pools |> Array.choose (fun (id, value) -> value |> Option.map (fun score -> score, id)) |> Array.sort
            if ranked.Length < count then invalidArg "SorterPoolCount" $"Best selection needs {count} eligible pools; only {ranked.Length} contain members passing the measure's filters."
            ranked |> Array.take count |> Array.map snd

    let select selection count (source: sorterPoolSet) =
        validate selection
        SorterPoolSet.validate source |> ignore
        let ids = source.Pools |> Array.map (fun pool -> pool.Id, score selection pool) |> selectIds selection count
        let pools = source.Pools |> Array.map (fun pool -> pool.Id, pool) |> Map.ofArray
        ids |> Array.map (fun id -> pools[id])

    /// Select whole pools together with their optional lattice positions.
    let selectSet selection count (source: sorterPoolSet) =
        let pools = select selection count source
        { source with Pools = pools
                      Lattice = source.Lattice |> Option.map (SorterPoolLattice.restrict (pools |> Seq.map _.Id)); MigrationLog = None }
