namespace Sortopia.Evaluation.Sgd

open System.Collections.Generic
open System.Threading
open Sortopia.Permutations
open Sortopia.Evaluation

module internal ToroidalGrid =
    /// Precompute both directions on every axis once per run. The private arrays
    /// are read-only to the evolution engine (four index arrays for a 2D grid).
    /// A destination receives children from the neighbor opposite the movement step.
    let prepareIncoming (token: CancellationToken) (value: sorterPoolSet) =
        let lattice = value.Lattice |> Option.defaultWith (fun () -> invalidArg "source" "Toroidal neighbor evolution requires a lattice mapping.")
        if lattice.Count <> bigint value.Pools.Length then
            invalidArg "source" "Toroidal neighbor evolution requires a pool at every lattice point."
        let occupied = Dictionary<int<latticeDistance> array, int>(HashIdentity.Structural)
        let points = value.Pools |> Array.mapi (fun index pool ->
            token.ThrowIfCancellationRequested()
            let point = lattice.Positions[pool.Id].Coords
            occupied.Add(point, index)
            point)
        let lengths = lattice.Lengths
        let build axis step =
            let last = lengths[axis] - 1<latticeDistance>
            points |> Array.map (fun point ->
                token.ThrowIfCancellationRequested()
                let incoming = Array.copy point
                incoming[axis] <-
                    if step = 1<latticeDistance> then
                        if point[axis] = 0<latticeDistance> then last else point[axis] - 1<latticeDistance>
                    else
                        if point[axis] = last then 0<latticeDistance> else point[axis] + 1<latticeDistance>
                occupied[incoming])
        let directions = lengths |> Array.mapi (fun axis _ ->
            [| build axis 1<latticeDistance>; build axis -1<latticeDistance> |])
        fun axis step ->
            if axis < 0 || axis >= directions.Length then invalidArg "axis" "Unknown lattice dimension."
            if step <> 1<latticeDistance> && step <> -1<latticeDistance> then invalidArg "step" "Movement must be one lattice step."
            token.ThrowIfCancellationRequested()
            directions[axis][if step = 1<latticeDistance> then 0 else 1]
