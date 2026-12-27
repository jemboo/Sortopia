namespace Sortopia.Models.Sorting


type sorterEncoding =
    | Msce
    | Mssi
    | Msrs
    | Msuf4
    | Msuf6
    | MsufK


module SorterEncoding =

    let toString (model:sorterEncoding) : string =
        match model with
        | Msce -> "Msce"
        | Mssi -> "Mssi"
        | Msrs -> "Msrs"
        | Msuf4 -> "Msuf4"
        | Msuf6 -> "Msuf6"
        | MsufK -> "MsufK"

    let fromString (s:string) : sorterEncoding =
        match s with
        | "Msce" | "msce" -> Msce
        | "Mssi" | "mssi" -> Mssi
        | "Msrs" | "msrs" -> Msrs
        | "Msuf4" | "msuf4" -> Msuf4
        | "Msuf6" | "msuf6" -> Msuf6
        | "MsufK" | "msuf_k" -> MsufK
        | _ -> invalidArg "s" $"Unknown sorter encoding {s}."

    /// Match the channel-count constraints of the uniform model generators.
    let supportsChannelCount channelCount model =
        let powerOfTwo value = value > 0 && (value &&& (value - 1)) = 0
        match model with
        | Msce -> channelCount >= 1
        | Mssi -> channelCount >= 2
        | Msrs -> channelCount >= 2 && channelCount % 2 = 0
        | Msuf4 -> channelCount >= 4 && powerOfTwo channelCount
        | Msuf6 -> channelCount >= 6 && channelCount % 6 = 0 && powerOfTwo (channelCount / 6)
        | MsufK -> channelCount >= 4 && channelCount % 2 = 0

    let channelCountRequirement = function
        | Msce -> "at least one channel"
        | Mssi -> "at least two channels"
        | Msrs -> "an even channel count of at least two"
        | Msuf4 -> "a power-of-two channel count of at least four"
        | Msuf6 -> "six times a power of two channels (6, 12, 24, 48, ...)"
        | MsufK -> "an even width of at least four channels, obtained by doubling an MSRS seed zero or more times"

    let withMsuf4 () : sorterEncoding list =
        [ Msce; Mssi; Msrs; Msuf4 ]

    let withMsuf6 () : sorterEncoding list =
        [ Msce; Mssi; Msrs; Msuf6 ]


[<RequireQualifiedAccess>]
type activationKind =
    | AllActive
    | BoundedInteger
    | IndependentBoolean
    | PathThreshold

/// A description only. The model, generator and mutator each derive this from their own state.
[<Struct>]
type sorterModelKind =
    { Encoding: sorterEncoding
      Activation: activationKind
      IsRanked: bool }

module SorterModelKind =
    let create encoding activation = { Encoding = encoding; Activation = activation; IsRanked = false }
    let ranked encoding activation = { Encoding = encoding; Activation = activation; IsRanked = true }

    let toString (kind: sorterModelKind) =
        let name = $"{SorterEncoding.toString kind.Encoding}/{kind.Activation}"
        if kind.IsRanked then name + "/Ranked" else name

    let fromString (value: string) =
        if isNull value then nullArg "value"
        match value.Split('/') with
        | [| encoding; activation; "Ranked" |]
        | [| encoding; activation |] ->
            let mode =
                match activation with
                | "AllActive" -> activationKind.AllActive
                | "BoundedInteger" -> activationKind.BoundedInteger
                | "IndependentBoolean" -> activationKind.IndependentBoolean
                | "PathThreshold" -> activationKind.PathThreshold
                | _ -> invalidArg "value" $"Unknown activation {activation}."
            let make = if value.EndsWith("/Ranked", System.StringComparison.Ordinal) then ranked else create
            make (SorterEncoding.fromString encoding) mode
        | _ -> invalidArg "value" "Expected an encoding and activation separated by '/'."
