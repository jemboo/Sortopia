module Sortopia.MeasureMsufKPacked20

open System.IO
open System.Threading
open FSharp.UMX
open Sortopia.Core
open Sortopia.Sorting
open Sortopia.Sorting.Inputs
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd
open Sortopia.Runs
open Sortopia.Functions
open Sortopia.FileDb

[<EntryPoint>]
let main args =
    if args.Length < 2 then invalidArg "args" "Supply a run parameter file followed by a benchmark command."
    let file = Path.GetFullPath args[0]
    let project = FileInfo(file).Directory.Parent.FullName
    let item = RunParameterFiles.loadFile file
    if string item.Results.FunctionName <> "sorter-sgd.toroidal.msuf_k.simple" then invalidArg "file" "Expected MSUF_K."
    let database = SortopiaFileDb(project, item.ProjectId) :> ISortopiaDb
    let load kind =
        let reference = item.SetupInputs |> List.find (fun r -> r.DataType = kind)
        match database.Load(reference, CancellationToken.None) with
        | Ok value -> value.Value
        | Error error -> invalidOp error
    let tests =
        match load (sortopiaDataType.SortableTests "") with
        | sortopiaStorageData.SortableTests t -> StandardSgd.prepareTests CancellationToken.None t
        | _ -> failwith "Expected tests"
    let makeSource () =
        match load (sortopiaDataType.SorterPoolSet "") with
        | sortopiaStorageData.SorterPoolSet source ->
            let members = source.Pools |> Array.collect _.Members
            match SorterModel.requireAllActive members[0].Model with
            | sorterEncodingModel.MsufK m when int m.ChannelCount = 20 ->
                printfn "%d pools, %d members, %d stages, %d tests" source.Pools.Length members.Length
                    (int m.StageLength) (int (SortableTests.getSortableCount tests))
            | _ -> failwith "Expected a 20-channel MSUF_K population"
            source
        | _ -> failwith "Expected a SorterPoolSet"
    let required key = FunctionParameters.required key item.Parameters
    let settings: standardSgdSettings =
        { PoolCount = required ParamKeys.sorterPoolCountKey |> UMX.tag
          SortersPerPool = required ParamKeys.sorterCountPerPoolKey |> UMX.tag
          InitialSorterModelCount = required ParamKeys.sorterPoolCountKey |> UMX.tag
          InitialSorterSelection = InitialSorterSelection.defaultValue
          ParentSorterFraction = required ParamKeys.parentSorterFractionKey
          Lifespan = required ParamKeys.lifespanKey |> UMX.tag
          ChildrenPerParent = required ParamKeys.sorterChildCountKey |> UMX.tag
          Generations = 6<generation>
          MutationMod = required ParamKeys.mutationModKey |> UMX.tag
          AdjustCeLengthFrequency = required ParamKeys.adjustCeLengthFrequencyKey |> UMX.tag
          SortedFractionForSizeCutoff = required ParamKeys.sortedFractionForSizeCutoffKey
          PrioritizeNewMutants = required ParamKeys.prioritizeNewMutantsKey |> UMX.tag
          DistinctSorterHashes = required ParamKeys.distinctSorterHashesKey
          TrackGenealogy = required ParamKeys.trackGenealogyKey
          SelectionMeasure = required ParamKeys.sorterEvalMeasureKey |> SorterEvalFunctions.fromCompactString }
    let rng = required ParamKeys.rngTypeKey |> RngType.fromString
    let diffuse =
        match ToroidalModeParameters.read item.Parameters with
        | toroidalMode.Diffuse seed -> { RngType = rng; GridDiffusionSeed = seed }
        | _ -> failwith "Expected the Ls_cc-20 Diffuse source"
    let mutator =
        SorterEncodingMutator.getMsufKModelMutator (RngFactory.create rng)
            (required ParamKeys.seedModificationRateKey |> UMX.tag) (required ParamKeys.modificationRateKey |> UMX.tag)
            (required ParamKeys.seedOrthoRateKey |> UMX.tag) (required ParamKeys.seedParaRateKey |> UMX.tag)
            (required ParamKeys.seedSelfSymRateKey |> UMX.tag) (required ParamKeys.orthoRateKey |> UMX.tag)
            (required ParamKeys.paraRateKey |> UMX.tag) (required ParamKeys.selfSymRateKey |> UMX.tag)
            (required ParamKeys.mutatorVariantKey |> MutatorVariant.fromString)
        |> sorterModelMutator.allActive
    ToroidalPacking.exercise "msufk20" settings mutator tests diffuse makeSource args[1..]
    0
