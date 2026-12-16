namespace Sortopia.Permutations

open Sortopia.Core

open FSharp.UMX
open Combinatorics


module PermRsOps = 

    let makeRandomPerm_Rs
        (indexPicker: int -> int) 
        (floatPicker: unit -> float)
        (opsGenRates: opsGenRates) 
        (order: int) : permRs =
        if order % 2 <> 0 then
            failwith "Perm_Rs order must be even"
        
        if order < 4 then failwith "Perm_Rs order must be at least 4"

        let values = Array.zeroCreate order
        let available = Array.init (order / 2) id
        let mutable count = available.Length
        let pair i j =
            values[i] <- j
            values[j] <- i
        while count >= 2 do
            let first, second = pickAndOrderTwoDistinct indexPicker count
            let a, b = available[first], available[second]
            // Remove both entries in order. Swapping with the tail would change
            // which reflected pairs subsequent draws select for the same seed.
            System.Array.Copy(available, first + 1, available, first, second - first - 1)
            System.Array.Copy(available, second + 1, available, second - 1, count - second - 1)
            count <- count - 2
            let ra, rb = reflect order a, reflect order b
            match opsGenRates.PickMode floatPicker with
            | opsGenMode.SelfRefl -> pair a ra; pair b rb
            | opsGenMode.Ortho -> pair a b; pair ra rb
            | opsGenMode.Para -> pair a rb; pair b ra
        if count = 1 then pair available[0] (reflect order available[0])

        PermRs.fromStage values


    /// Analyzes two distinct points in a Perm_Rs permutation to determine their symmetry properties.
    /// <param name="indexPicker">Function to select a random index from 0 to n-1.</param>
    /// <param name="permRs">The Perm_Rs permutation to analyze, which must be self-inverse.</param>
    /// <returns>A TwoOrbitPair </returns>
    /// <exception cref="ArgumentException">Thrown if permRs.Order is less than 4 or not even, or if PermPair constraints are violated.</exception>
    let findRsPoints (indexPicker: int -> int) (permRs: permRs) : twoOrbitPair =
        // Validate input
        let order = %permRs.Order
        let mapped index = permRs.Permutation.permute index

        let _randomlyFindOtherReflectionSymmetricTwoOrbits (indexToExclude:int) =
            let rsTwoOrbs = permRs.PermSi 
                           |> PermSi.getTwoOrbits 
                           |> Array.filter(fun tob -> 
                            (tob |> TwoOrbit.isReflectionSymmetric %permRs.Order) && (tob.First <> indexToExclude))
            if rsTwoOrbs.Length = 0 then
               None
            else
               Some (rsTwoOrbs[indexPicker (rsTwoOrbs.Length)])

        // Select two distinct indices in ascending order
        let first, second = pickAndOrderTwoDistinct indexPicker (order / 2)
        
        // Compute reflection indices
        let firstReflect = reflect order first
        let secondReflect = reflect order second
        
        // Get mapped values from the permutation
        let firstMap = mapped first
        let secondMap = mapped second
        
        if firstReflect = firstMap then
            if secondReflect = secondMap then
                // Both points are self-symmetric
                twoOrbitPair.create order (twoOrbit.create(first, firstMap)) (twoOrbit.create(second, secondMap) |> Some)
            else
                // First point is self-symmetric, second is not
                let otherRsTwoOrbit = _randomlyFindOtherReflectionSymmetricTwoOrbits first
                match otherRsTwoOrbit with
                | Some orb -> 
                    twoOrbitPair.create order (twoOrbit.create(first, firstMap)) (orb |> Some)
                | None ->
                    let secondReflectMap = mapped secondReflect
                    twoOrbitPair.create order (twoOrbit.create(second, secondMap)) (twoOrbit.create(secondReflect, secondReflectMap) |> Some)
        else
            // Neither point is self-symmetric, use first point's reflection
            let firstReflectMap = mapped firstReflect
            twoOrbitPair.create order (twoOrbit.create(first, firstMap)) (twoOrbit.create(firstReflect, firstReflectMap) |> Some)



    // Mutates a Perm_Rs based on opsActionMode
    let mutatePerm_Rs
            (indexPicker: int -> int) 
            (opam:opsActionMode) 
            (pRs: permRs) : permRs =

        if (opam = opsActionMode.NoAction) then
            // for NoAction mode, return the permutation as is
            pRs
        else
            // Find two points in the permutation to mutate
            let twoOrbitPair = findRsPoints indexPicker pRs

            let twoOrbitTypeOpt = twoOrbitPair |> TwoOrbitPairOps.getTwoOrbitPairTypeOption
            let twoOrbitPairTypeFound = 
                match twoOrbitTypeOpt with
                | Some t -> t
                | None -> failwith "TwoOrbitPair must have a valid TwoOrbitPairType"
            let secondPair = 
                match twoOrbitPair.SecondOrbit with
                | Some sto -> sto
                | None -> failwith "TwoOrbitPair must have a SecondOrbit"

            let firstL = twoOrbitPair.FirstOrbit.First
            let firstH = twoOrbitPair.FirstOrbit.Second
            let secondL = secondPair.First
            let secondH = secondPair.Second

            // Consume the same random choices before recognizing an unchanged result.
            match opam, twoOrbitPairTypeFound with
            | opsActionMode.Ortho, twoOrbitPairType.Ortho
            | opsActionMode.Para, twoOrbitPairType.Para
            | opsActionMode.SelfRefl, twoOrbitPairType.SelfRefl -> pRs
            | _ ->
                // The public getter already returns a private copy.
                let newArray = pRs.Array
                match opam, twoOrbitPairTypeFound with
                | opsActionMode.Ortho, _
                | opsActionMode.Para, twoOrbitPairType.Ortho ->
                    newArray[firstL] <- secondL
                    newArray[secondL] <- firstL
                    newArray[firstH] <- secondH
                    newArray[secondH] <- firstH
                | opsActionMode.Para, twoOrbitPairType.SelfRefl ->
                    newArray[firstL] <- secondH
                    newArray[secondH] <- firstL
                    newArray[firstH] <- secondL
                    newArray[secondL] <- firstH
                | opsActionMode.SelfRefl, _ ->
                    newArray[firstL] <- secondH
                    newArray[secondH] <- firstL
                    newArray[secondL] <- firstH
                    newArray[firstH] <- secondL
                | _ -> failwith "Unchanged mutation should have returned the original permutation."
                permRs.createUnsafe newArray
