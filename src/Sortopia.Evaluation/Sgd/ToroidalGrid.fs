namespace Sortopia.Evaluation.Sgd

open System.Collections.Generic
open System.Threading
open Sortopia.Permutations
open Sortopia.Evaluation

module internal ToroidalGrid =
    /// Index occupied sites once; retain only the current direction's incoming edges.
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
        fun axis step ->
            if axis < 0 || axis >= int lattice.Dimension then invalidArg "axis" "Unknown lattice dimension."
            if step <> 1<latticeDistance> && step <> -1<latticeDistance> then invalidArg "step" "Movement must be one lattice step."
            let last = lattice.Lengths[axis] - 1<latticeDistance>
            points |> Array.map (fun point ->
                token.ThrowIfCancellationRequested()
                let incoming = Array.copy point
                incoming[axis] <-
                    if step = 1<latticeDistance> then
                        if point[axis] = 0<latticeDistance> then last else point[axis] - 1<latticeDistance>
                    else
                        if point[axis] = last then 0<latticeDistance> else point[axis] + 1<latticeDistance>
                occupied[incoming])
