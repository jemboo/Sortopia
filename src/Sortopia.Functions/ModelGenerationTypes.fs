namespace Sortopia.Functions

open FSharp.UMX
open Sortopia.Core
open Sortopia.Runs
open Sortopia.Sorting
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple

/// Catalog parameters for one activation policy, shared across all encodings.
type internal activationRecipe = {
    Ranked: bool
    Name: string
    Parameters: paramKeyDescriptor list
    Description: string
    Guidance: parameterBinding list -> parameterSpan list -> string
    ValidateCombinations: parameterBinding list -> parameterSpan list -> unit
    Defaults: parameterDefaultContext -> parameterBinding list
    EditorRules: Map<string<paramKeyName>, parameterEditorRule>
    Activation: parameterSet -> int<channelCount> -> activationGenerator
}

[<RequireQualifiedAccess>]
type internal modelPrefixMode = NoPrefix | CatalogPrefix

/// Executable catalog policy; shared builders do not identify algorithms by name or model type.
type internal encodingRecipe = {
    Name: string
    Parameters: paramKeyDescriptor list
    Version: string
    Description: modelPrefixMode -> activationRecipe -> string
    CombinationError: modelPrefixMode -> parameterBinding list -> parameterSpan list -> string
    ParameterSupport: bool -> modelPrefixMode -> (parameterBinding list -> parameterSpan list -> string) -> functionParameterSupport
    SuffixStages: modelPrefixMode -> parameterSet -> int<stageLength>
    Create: rngFactory -> int<channelCount> -> ce array -> int<stageLength> -> parameterSet -> sorterEncodingGen
}
