namespace Sortopia.Evaluation.Sgd

open System.Collections.Generic
open System.Threading
open FSharp.UMX
open Sortopia.Permutations
open Sortopia.Evaluation

type toroidalScanSettings = { DwellTime: int<generation> }

module ToroidalScan =
    let validate settings =
        if settings.DwellTime < 1<generation> then
            invalidArg "scan" "DwellTime must be positive."

    /// Generation is the number of completed generations before this step.
    /// Divide before taking the remainder to avoid overflowing d * dwellTime.
    let activeDimension settings (dimension: int<latticeDimension>) (generation: int<generation>) =
        validate settings
        if dimension < 1<latticeDimension> then invalidArg "dimension" "A scan requires at least one dimension."
        if generation < 0<generation> then invalidArg "generation" "Generation must be nonnegative."
        int (generation / settings.DwellTime) % int dimension

    /// Index occupied sites once. Build only the active axis's incoming edges;
    /// neither grid volume nor dimension count multiplies the retained population.
    /// A destination receives mutants from its -1 neighbor, hence sources send +1.
    let prepareIncoming (token: CancellationToken) (value: sorterPoolSet) =
        let lattice = value.Lattice |> Option.defaultWith (fun () -> invalidArg "source" "Toroidal scan requires a lattice mapping.")
        if lattice.Count <> bigint value.Pools.Length then
            invalidArg "source" "Toroidal scan requires a pool at every lattice point."
        let occupied = Dictionary<int<latticeDistance> array, int>(HashIdentity.Structural)
        let points = value.Pools |> Array.mapi (fun index pool ->
            token.ThrowIfCancellationRequested()
            let point = lattice.Positions[pool.Id].Coords
            occupied.Add(point, index)
            point)
        fun axis ->
            if axis < 0 || axis >= int lattice.Dimension then invalidArg "axis" "Unknown lattice dimension."
            let length = lattice.Lengths[axis]
            points |> Array.map (fun point ->
                token.ThrowIfCancellationRequested()
                let incoming = Array.copy point
                incoming[axis] <- if point[axis] = 0<latticeDistance> then length - 1<latticeDistance> else point[axis] - 1<latticeDistance>
                occupied[incoming])
