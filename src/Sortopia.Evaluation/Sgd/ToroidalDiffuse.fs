namespace Sortopia.Evaluation.Sgd

open System.Threading
open FSharp.UMX
open Sortopia.Core
open Sortopia.Permutations
open Sortopia.Evaluation

[<Measure>] type gridDiffusionSeed

type toroidalDiffuseSettings = {
    RngType: rngType
    GridDiffusionSeed: int<gridDiffusionSeed>
}

module ToroidalDiffuse =
    let validate settings =
        if isNull (box settings.RngType) then invalidArg "diffuse" "RngType is required."
        if settings.GridDiffusionSeed < 0<gridDiffusionSeed> then
            invalidArg "diffuse" "GridDiffusionSeed must be nonnegative."

    /// One shared direction for this synchronous generation: +/-x or +/-y.
    /// Derive an independent RNG from the seed and completed generation count so
    /// checkpoints resume in constant time without storing or replaying RNG state.
    let direction settings (generation: int<generation>) =
        validate settings
        if generation < 0<generation> then invalidArg "generation" "Generation must be nonnegative."
        let seed = GuidUtils.guidFromObjs [box "Sortopia.ToroidalDiffuse/direction/v1"; box (int settings.GridDiffusionSeed); box (int generation)]
        let choice = (Rando.create settings.RngType seed).NextIndex 4
        choice / 2, (if choice % 2 = 0 then 1<latticeDistance> else -1<latticeDistance>)

    let prepareIncoming (token: CancellationToken) (value: sorterPoolSet) =
        match value.Lattice with
        | Some lattice when lattice.Dimension = 2<latticeDimension> ->
            let incoming = ToroidalGrid.prepareIncoming token value
            fun axis step -> incoming axis step |> Array.copy
        | _ -> invalidArg "source" "Toroidal diffusion requires a fully occupied two-dimensional lattice."
