namespace Sortopia.Runs

/// Expanded inputs for a run. Root runs have no setup array.
type runParameterSets = {
    Results: parameterSet array
    Setup: parameterSet array option
}

module RunParameterSets =
    let private matchedResults (value: run) (setup: parameterSet) (results: parameterSet array) =
        if List.isEmpty value.LinkedParameterKeys then results
        else results |> Array.filter (fun result -> value.LinkedParameterKeys |> List.forall (fun key ->
                setup.ParamMap[key].Value = result.ParamMap[key].Value))

    /// Attach the typed setup values only after matching. They are query
    /// metadata for this batch, never independent results sweep dimensions.
    let resultsForSetup (value: run) (setup: parameterSet) (results: parameterSet array) =
        let matched = matchedResults value setup results
        let carried =
            value.ResultsQueryParameterKeys |> List.choose (fun key ->
                if value.ResultsParameterSpans |> List.exists (fun span -> span.KeyName = key) then None
                else setup.TryFind key)
        if carried.IsEmpty then matched
        else matched |> Array.map (fun result ->
            List.fold (fun (set: parameterSet) binding -> set.WithBinding binding) result carried)

    let resultCount (value: run) (sets: runParameterSets) =
        match sets.Setup with
        | None -> int64 sets.Results.Length
        | Some setup when List.isEmpty value.LinkedParameterKeys -> int64 setup.Length * int64 sets.Results.Length
        | Some setup -> setup |> Array.sumBy (fun parameters -> int64 (matchedResults value parameters sets.Results).Length)

    /// Expand each function's defaults and spans independently, preserving typed bindings.
    /// Defaults and spans have disjoint keys; defaults appear in every combination.
    /// No spans produces one set containing the defaults, even when that set is empty.
    let create (value: run) : runParameterSets =
        if isNull (box value) then nullArg "value"
        { Results = Run.makeResultsParameterSets value
          Setup = value.Setup |> Option.map (fun _ -> Run.makeSetupParameterSets value) }
