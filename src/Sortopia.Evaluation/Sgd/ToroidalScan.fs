namespace Sortopia.Evaluation.Sgd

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

    /// Precompute directional edges. Public callers receive independent arrays;
    /// the evolution engine reads the private cached arrays directly.
    /// A destination receives mutants from its -1 neighbor, hence sources send +1.
    let prepareIncoming (token: CancellationToken) (value: sorterPoolSet) =
        let incoming = ToroidalGrid.prepareIncoming token value
        fun axis -> incoming axis 1<latticeDistance> |> Array.copy
