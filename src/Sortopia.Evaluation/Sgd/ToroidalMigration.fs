namespace Sortopia.Evaluation.Sgd

open System.Collections.Generic
open Sortopia.Models.Sorting

type toroidalMigrationSettings = { Interval: int; Count: int }

module ToroidalMigration =
    let validate settings =
        if settings.Interval < 1 || settings.Count < 0 then
            invalidArg "migration" "MigrationInterval must be positive and MigrationCount must be nonnegative."

    /// Copies share a logical member identity and mutation cursor. Their local
    /// evaluations may differ because pools can have different CE limits.
    let validateCopies (pools: sorterPool array) =
        let members = Dictionary<_, sorterPoolMember>()
        for pool in pools do
            for m in pool.Members do
                match members.TryGetValue m.Id with
                | true, previous when SorterModel.getId previous.Model <> SorterModel.getId m.Model
                                      || previous.MutationIndex <> m.MutationIndex || previous.MutationMod <> m.MutationMod
                                      || previous.Birthday <> m.Birthday || previous.ParentId <> m.ParentId ->
                    invalidArg "pools" "Copies of a migrating member must have the same model, birth and mutation cursor."
                | true, _ -> ()
                | _ -> members.Add(m.Id, m)

    /// Build once per run, using occupied coordinates instead of scanning all pools
    /// for every neighbor. Singleton axes and repeated directions add no duplicates.
    let neighborIndices (value: sorterPoolSet) =
        let lattice = value.Lattice |> Option.defaultWith (fun () -> invalidArg "source" "Toroidal migration requires a lattice mapping.")
        let occupied = Dictionary<int array, int>(HashIdentity.Structural)
        value.Pools |> Array.iteri (fun index pool -> occupied.Add(lattice.Positions[pool.Id].Coords, index))
        value.Pools |> Array.mapi (fun index pool ->
            let point = lattice.Positions[pool.Id].Coords
            let neighbors = HashSet<int>()
            lattice.Lengths |> Array.iteri (fun axis length ->
                if length > 1 then
                    for direction in [-1; 1] do
                        let adjacent = Array.copy point
                        adjacent[axis] <-
                            if direction < 0 then (if point[axis] = 0 then length - 1 else point[axis] - 1)
                            else (if point[axis] = length - 1 then 0 else point[axis] + 1)
                        match occupied.TryGetValue adjacent with
                        | true, other when other <> index -> neighbors.Add other |> ignore
                        | _ -> ())
            neighbors |> Seq.sortBy (fun other -> value.Pools[other].Id) |> Seq.toArray)
