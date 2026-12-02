namespace Sortopia.Runs

/// Expanded inputs for a run. Root runs have no setup array.
type runParameterSets = {
    Results: parameterSet array
    Setup: parameterSet array option
}

module RunParameterSets =
    let resultsForSetup (value: run) (setup: parameterSet) (results: parameterSet array) =
        if List.isEmpty value.LinkedParameterKeys then results
        else results |> Array.filter (fun result -> value.LinkedParameterKeys |> List.forall (fun key ->
                setup.ParamMap[key].Value = result.ParamMap[key].Value))

    let resultCount (value: run) (sets: runParameterSets) =
        match sets.Setup with
        | None -> int64 sets.Results.Length
        | Some setup when List.isEmpty value.LinkedParameterKeys -> int64 setup.Length * int64 sets.Results.Length
        | Some setup -> setup |> Array.sumBy (fun parameters -> int64 (resultsForSetup value parameters sets.Results).Length)

    /// Expand each function's defaults and spans independently, preserving typed bindings.
    /// Defaults and spans have disjoint keys; defaults appear in every combination.
    /// No spans produces one set containing the defaults, even when that set is empty.
    let create (value: run) : runParameterSets =
        if isNull (box value) then nullArg "value"
        { Results = Run.makeResultsParameterSets value
          Setup = value.Setup |> Option.map (fun _ -> Run.makeSetupParameterSets value) }
