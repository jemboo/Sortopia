namespace Sortopia.Functions

open FSharp.UMX
open Sortopia.Runs

/// Register independent results functions by their typed catalog names.
module ResultsFunctionCatalog =
    let functions : Map<string<resultsFunctionName>, functionDefinition<resultsFunction>> =
        Map.ofList [
            ResultsFunctionNames.toroidalSorterPools, ToroidalPoolFunctions.toroidal
            ResultsFunctionNames.toroidal2dSorterPools, ToroidalPoolFunctions.toroidal2d
            ResultsFunctionNames.selectedToroidal2dSorterPools, ToroidalPoolFunctions.selectedToroidal2d
            ResultsFunctionNames.mergeSortableTests, ResultsFunctions.mergeSortableTests
            ResultsFunctionNames.prefixSortableTests, ResultsFunctions.prefixSortableTests
            ResultsFunctionNames.sorterEval, ResultsFunctions.evaluateSorters
            ResultsFunctionNames.standardMsuf4SimpleSgd, SgdFunctions.standardMsuf4Simple
            ResultsFunctionNames.standardMsrsSimpleSgd, SgdFunctions.standardMsrsSimple
            ResultsFunctionNames.fromPoolsMsuf4SimpleSgd, SgdFunctions.fromPoolsMsuf4Simple
            ResultsFunctionNames.fromPoolsMsrsSimpleSgd, SgdFunctions.fromPoolsMsrsSimple
            ResultsFunctionNames.toroidalStandardMsuf4SimpleSgd, SgdFunctions.toroidalStandardMsuf4Simple
            ResultsFunctionNames.toroidalStandardMsrsSimpleSgd, SgdFunctions.toroidalStandardMsrsSimple
            ResultsFunctionNames.toroidalScanMsuf4SimpleSgd, SgdFunctions.toroidalScanMsuf4Simple
            ResultsFunctionNames.toroidalScanMsrsSimpleSgd, SgdFunctions.toroidalScanMsrsSimple
            ResultsFunctionNames.toroidalDiffuseMsuf4SimpleSgd, SgdFunctions.toroidalDiffuseMsuf4Simple
            ResultsFunctionNames.toroidalDiffuseMsrsSimpleSgd, SgdFunctions.toroidalDiffuseMsrsSimple
            ResultsFunctionNames.toroidalMsuf4SimpleSgd, SgdFunctions.toroidalMsuf4Simple
            ResultsFunctionNames.toroidalMsrsSimpleSgd, SgdFunctions.toroidalMsrsSimple
            ResultsFunctionNames.standardSortableTests, ResultsFunctions.standardSortableTests
            yield! ModelGenerationCatalog.results () |> List.map (fun (name, definition) -> UMX.tag name, definition)
            ResultsFunctionNames.mutantEval, ResultsFunctions.evaluateMutants
        ]

    let require name =
        functions |> Map.tryFind name
        |> Option.defaultWith (fun () -> invalidArg "resultsFunctionName" $"Unknown results function '{name}'. Choose a registered catalog function on the module.")

    let outputs name =
        (require name).DataTypes |> Map.toList |> List.map (fun (dataType, keys) ->
            { DataType = dataType; QueryParameterKeys = keys } : resultsDataTypeConfig)

    let requireVersion name version =
        let current = require name
        if current.Version = version then current
        else invalidOp $"Results function '{name}' requires version {version}; installed version is {current.Version}."
