namespace Sortopia.Models.Sorting.Simple.Uf4

open System
open System.Threading
open Sortopia.Permutations
open Sortopia.Sorting.Networks

/// A conventional 32-channel stage has 15 ternary decisions. In increasing
/// place value: seed, then the 2, 4 and 8 decisions in original draw order.
/// Each base-3 integer occupies three little-endian bytes, including inactive stages.
module internal PackedStages32 =
    [<Literal>]
    let CodeCount = 14348907 // 3^15

    let inline private read (bytes: byte[]) offset =
        int bytes[offset] ||| (int bytes[offset+1] <<< 8) ||| (int bytes[offset+2] <<< 16)

    let inline private write (bytes: byte[]) offset code =
        bytes[offset] <- byte code
        bytes[offset+1] <- byte (code >>> 8)
        bytes[offset+2] <- byte (code >>> 16)

    let private checkCount count =
        if count < 1 || count > Int32.MaxValue / 16 then
            invalidArg "count" "Invalid 32-channel MSUF4 stage count."

    let validateCopy (bytes: byte[]) =
        if isNull bytes || bytes.Length % 3 <> 0 then
            invalidArg "bytes" "Expected three bytes per 32-channel MSUF4 stage."
        checkCount (bytes.Length / 3)
        let copy = Array.copy bytes
        for offset in 0 .. 3 .. copy.Length - 1 do
            if read copy offset >= CodeCount then invalidArg "bytes" "Invalid 32-channel MSUF4 stage code."
        copy

    let private digit = function
        | opsGenMode.Ortho -> 0
        | opsGenMode.Para -> 1
        | opsGenMode.SelfRefl -> 2

    let private mode = function
        | 0 -> opsGenMode.Ortho
        | 1 -> opsGenMode.Para
        | _ -> opsGenMode.SelfRefl

    let tryPack (stages: twoOrbitUf4[]) =
        checkCount stages.Length
        let bytes = Array.zeroCreate (3 * stages.Length)
        let mutable index = 0
        let mutable conventional = true
        while conventional && index < stages.Length do
            let stage = stages[index]
            let steps = stage.TwoOrbitUnfolderSteps
            if steps.Length <> 3 || steps[0].Order <> 4 || steps[1].Order <> 8 || steps[2].Order <> 16 then
                conventional <- false
            else
                let mutable code = digit (OpsGenMode.fromTwoOrbitType stage.SeedTwoOrbitPairType)
                let mutable place = 3
                for step in steps do
                    for decision in step.TwoOrbitPairTypes do
                        code <- code + place * digit (OpsGenMode.fromTwoOrbitType decision)
                        place <- place * 3
                write bytes (index * 3) code
                index <- index + 1
        if conventional then ValueSome bytes else ValueNone

    let generate count next (rates: uf4GenRates) =
        checkCount count
        let bytes = Array.zeroCreate (3 * count)
        for offset in 0 .. 3 .. bytes.Length - 1 do
            let mutable code = digit (rates.SeedOpsGenRates.PickMode next)
            let mutable place = 3
            for level = 0 to 2 do
                let rate = rates.OpsGenRatesArray.Item(level)
                for _ = 1 to 2 <<< level do
                    code <- code + place * digit (rate.PickMode next)
                    place <- place * 3
            write bytes offset code
        bytes

    /// TransitionMode uses the old decision on NoAction. Always consume all
    /// draws, even if the transition leaves the stage unchanged.
    let mutate (parent: byte[]) next (rates: uf4MutationRates) =
        let levels = rates.TwoOrbitPairOpsTransitionRates
        if levels.Length <> 3 then invalidArg "rates" "32-channel MSUF4 requires three unfolding levels."
        let child = Array.zeroCreate parent.Length
        for offset in 0 .. 3 .. parent.Length - 1 do
            let mutable old = read parent offset
            let mutable code = digit (rates.SeedOpsTransitionRates.TransitionMode next (mode (old % 3)))
            let mutable place = 3
            for level = 0 to 2 do
                let rate = levels.Item(level)
                for _ = 1 to 2 <<< level do
                    old <- old / 3
                    code <- code + place * digit (rate.TransitionMode next (mode (old % 3)))
                    place <- place * 3
            write child offset code
        child

    // Immutable steps can be shared independently: only 9 + 81 + 6561 values.
    let private steps order count =
        Array.init count (fun index ->
            let mutable code = index
            let types = Array.init (order / 2) (fun _ ->
                let decision = mode (code % 3) |> OpsGenMode.toTwoOrbitPairType
                code <- code / 3
                decision)
            twoOrbitUfStep.create types order)

    let private earlySteps = lazy (steps 4 9, steps 8 81)
    let private finalSteps = lazy (steps 16 6561)

    let private decode code =
        let first, second = earlySteps.Value
        twoOrbitUf4.create (mode (code % 3) |> OpsGenMode.toTwoOrbitPairType)
            [| first[code / 3 % 9]; second[code / 27 % 81]; finalSteps.Value[code / 2187] |]

    let unpack (bytes: byte[]) =
        Array.init (bytes.Length / 3) (fun i -> decode (read bytes (3 * i)))

    // There are only 3^7 possible inputs to the last unfolding step. For
    // each of its eight orbits, precompute the three possible pairs of CEs.
    let private finalChoices = lazy (
        let first, second = earlySteps.Value
        let comparator (orbit: twoOrbit) = ce.create orbit.First orbit.Second
        Array.init 2187 (fun code ->
            let stage =
                twoOrbitUf4.create (mode (code % 3) |> OpsGenMode.toTwoOrbitPairType)
                    [| first[code / 3 % 9]; second[code / 27] |]
            let orbits = stage.MakeTwoOrbitPairs() |> TwoOrbitPairOps.makeTwoOrbits |> Seq.toArray
            Array.init 24 (fun i ->
                let kind = mode (i % 3) |> OpsGenMode.toTwoOrbitPairType
                let pair = TwoOrbitPairOps.unfoldTwoOrbitIntoTwoOrbitPair orbits[i / 3] 16 kind
                struct (comparator pair.FirstOrbit, comparator pair.SecondOrbit.Value))))

    let private expandUncached code =
        let choices = finalChoices.Value[code % 2187]
        let mutable last = code / 2187
        // PermSi.getTwoOrbits emits in ascending low-channel order. Zero
        // is a free sentinel because a comparator's high channel is positive.
        let targets = Array.zeroCreate<byte> 32
        for i = 0 to 7 do
            let struct (a, b) = choices[3 * i + last % 3]
            targets[int a.LowChannel] <- byte a.HighChannel
            targets[int b.LowChannel] <- byte b.HighChannel
            last <- last / 3
        let ces = Array.zeroCreate<ce> 16
        let mutable index = 0
        for low = 0 to 30 do
            if targets[low] <> 0uy then
                ces[index] <- ce.create low (int targets[low])
                index <- index + 1
        ces

    // Direct mapped, bounded to 2^18 immutable entries. A concurrent eviction
    // can cause a redundant expansion but can never replace a reader's CEs.
    type private Entry = { Code: int; Ces: ce[] }
    let private cache = lazy (Array.zeroCreate<Entry> (1 <<< 18))

    let private expand (entries: Entry[]) code =
        let slot = code &&& (entries.Length - 1)
        let entry = Volatile.Read(&entries[slot])
        if not (obj.ReferenceEquals(entry, null)) && entry.Code = code then entry.Ces
        else
            let ces = expandUncached code
            Volatile.Write(&entries[slot], { Code = code; Ces = ces })
            ces

    let stageAt bytes i = expand cache.Value (read bytes (i * 3))

    let selectedStages (bytes: byte[]) keep =
        let entries = cache.Value
        [| for i = 0 to bytes.Length / 3 - 1 do
               if keep i then yield Array.copy (expand entries (read bytes (i * 3))) |]

    let suffix (bytes: byte[]) length =
        let result = Array.zeroCreate<ce> length
        let entries = cache.Value
        for offset in 0 .. 16 .. length - 1 do
            let ces = expand entries (read bytes (offset / 16 * 3))
            Array.Copy(ces, 0, result, offset, min 16 (length - offset))
        result
