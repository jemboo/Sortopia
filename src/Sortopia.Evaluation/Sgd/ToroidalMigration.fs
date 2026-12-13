namespace Sortopia.Evaluation.Sgd

open System.Collections.Generic
open FSharp.UMX
open Sortopia.Sorting
open Sortopia.Permutations
open Sortopia.Evaluation
open Sortopia.Models.Sorting

type toroidalMigrationSettings = { Interval: int<generation>; Count: int<sorterCount> }

module ToroidalMigration =
    let validate settings =
        if settings.Interval < 0<generation> || settings.Count < 0<sorterCount> then
            invalidArg "migration" "MigrationInterval and MigrationCount must be nonnegative."

    /// Copies share a logical member identity and mutation cursor. Their local
    /// evaluations may differ because pools can have different CE limits.
    let validateCopies (pools: sorterPool array) =
        let members = Dictionary<_, sorterPoolMember>()
        for pool in pools do
            for m in pool.Members do
                match members.TryGetValue m.Id with
                | true, previous when SorterModel.getId previous.Model <> SorterModel.getId m.Model
                                      || previous.MutationIndex <> m.MutationIndex || previous.MutationMod <> m.MutationMod
                                      || previous.Birthday <> m.Birthday || previous.ParentId <> m.ParentId || previous.Lifespan <> m.Lifespan ->
                    invalidArg "pools" "Copies of a migrating member must have the same model, birth, lifespan and mutation cursor."
                | true, _ -> ()
                | _ -> members.Add(m.Id, m)

    /// Build once per run, using occupied coordinates instead of scanning all pools
    /// for every neighbor. Singleton axes and repeated directions add no duplicates.
    let neighborIndices (value: sorterPoolSet) =
        let lattice = value.Lattice |> Option.defaultWith (fun () -> invalidArg "source" "Toroidal migration requires a lattice mapping.")
        let occupied = Dictionary<int<latticeDistance> array, int>(HashIdentity.Structural)
        value.Pools |> Array.iteri (fun index pool -> occupied.Add(lattice.Positions[pool.Id].Coords, index))
        value.Pools |> Array.mapi (fun index pool ->
            let point = lattice.Positions[pool.Id].Coords
            let neighbors = HashSet<int>()
            lattice.Lengths |> Array.iteri (fun axis length ->
                if length > 1<latticeDistance> then
                    for direction in [-1; 1] do
                        let adjacent = Array.copy point
                        adjacent[axis] <-
                            if direction < 0 then (if point[axis] = 0<latticeDistance> then length - 1<latticeDistance> else point[axis] - 1<latticeDistance>)
                            else (if point[axis] = length - 1<latticeDistance> then 0<latticeDistance> else point[axis] + 1<latticeDistance>)
                        match occupied.TryGetValue adjacent with
                        | true, other when other <> index -> neighbors.Add other |> ignore
                        | _ -> ())
            neighbors |> Seq.sortBy (fun other -> value.Pools[other].Id) |> Seq.toArray)
