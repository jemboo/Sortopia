// Deterministic 32-channel MSUF4 fixture. Keep verification and checkpoint I/O
// outside the timed runs. This driver also compiles against the pre-packing DLLs.
module Sortopia.MeasureMsuf4Packed32

open FSharp.UMX
open Sortopia.Core
open Sortopia.Sorting
open Sortopia.Sorting.Inputs
open Sortopia.Sorting.Catalog
open Sortopia.Models.Inputs
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Models.Sorting.Simple.Uf4
open Sortopia.Permutations
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd
open Sortopia.Runs
open Sortopia.ToroidalPacking

let side = 8
let count = side * side * 4
let width = 32<channelCount>
let prefix = PrefixLib.ids() |> Array.find (fun p -> p.ChannelCount = width && int p.StageLength = 4)
let tests =
    (msasPfx.create prefix).MakeSortableBitv512Test(UMX.tag (guid "msuf4-test32"))
    |> sortableTests.Bitv512
let settings: standardSgdSettings =
    { PoolCount = UMX.tag (side * side)
      SortersPerPool = 4<sorterCount>
      InitialSorterModelCount = UMX.tag count
      ParentSorterFraction = 1.
      ChildrenPerParent = 1<sorterCount>
      InitialSorterSelection = InitialSorterSelection.defaultValue
      Generations = 6<generation>
      MutationMod = 1<mutationMod>
      AdjustCeLengthFrequency = 3<adjustCeLengthFrequency>
      SortedFractionForSizeCutoff = 0.99
      PrioritizeNewMutants = UMX.tag true
      DistinctSorterHashes = distinctSorterHashes.Global
      TrackGenealogy = true
      Lifespan = 0<generation>
      SelectionMeasure = SorterEvalFunctions.fromCompactString "CeSt(stW=1.1000000000000001, fUnsorted=true, fRefl=false, stcXW=0)" }
let mutator =
    SimpleSorterModelMutator.getMsuf4ModelMutator width rngFactory.LcgFactory (UMX.tag true)
        (UMX.tag 0.03) (UMX.tag 0.03) (UMX.tag 2.5) (UMX.tag 1.) (UMX.tag 0.05) mutatorVariant.V2
    |> sorterModelMutator.Simple

let makeSource () =
    let rates = opsGenRates.create (2.5 / 3.55, 1. / 3.55, 0.05 / 3.55)
    let ces = SorterDataParse.getCeArrayFromPrefixLib prefix |> Option.get
    let generator =
        Msuf4RandGen.create rngFactory.LcgFactory width ces 512<stageLength> rates [rates; rates; rates]
        |> simpleSorterModelGen.SmmMsuf4RandGen
    let models = Array.init count (fun i ->
        let id = UMX.tag (guid $"msuf4-profile-32-v1-{i}")
        SimpleSorterModelGen.makeSorterModelFromId id generator |> sorterModel.Simple)
    let modelSet = sorterModelSet.create (UMX.tag (guid "sample")) models 8192<ceLength>
    ToroidalPoolSet.create options (UMX.tag side) (UMX.tag side) modelSet tests

[<EntryPoint>]
let main args =
    let diffuse = { RngType = rngType.Lcg; GridDiffusionSeed = 1770<gridDiffusionSeed> }
    exercise "msuf432" settings mutator tests diffuse makeSource args
    0
