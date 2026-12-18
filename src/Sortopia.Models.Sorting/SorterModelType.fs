namespace Sortopia.Models.Sorting


type simpleSorterModelType =
    | Msce
    | Mssi
    | Msrs
    | Msuf4
    | Msuf6
    | MsufK


module SimpleSorterModelType =

    let toString (model:simpleSorterModelType) : string =
        match model with
        | Msce -> "Msce"
        | Mssi -> "Mssi"
        | Msrs -> "Msrs"
        | Msuf4 -> "Msuf4"
        | Msuf6 -> "Msuf6"
        | MsufK -> "MsufK"

    let fromString (s:string) : simpleSorterModelType =
        match s with
        | "Msce" | "msce" -> Msce
        | "Mssi" | "mssi" -> Mssi
        | "Msrs" | "msrs" -> Msrs
        | "Msuf4" | "msuf4" -> Msuf4
        | "Msuf6" | "msuf6" -> Msuf6
        | "MsufK" | "msuf_k" -> MsufK
        | _ -> failwithf "Unknown SorterModelType: %s" s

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

    let withMsuf4 () : simpleSorterModelType list =
        [ Msce; Mssi; Msrs; Msuf4 ]

    let withMsuf6 () : simpleSorterModelType list =
        [ Msce; Mssi; Msrs; Msuf6 ]


type sorterModelType =
    | Simple of simpleSorterModelType
    | SimpleR of simpleSorterModelType
    | SimpleS of simpleSorterModelType
    | Unknown


module SorterModelType =

    /// The outer model case is selected independently of the underlying algorithm.
    let caseNames = [ "Simple"; "SimpleR"; "SimpleS"; "Unknown" ]

    let fromCaseName name simpleType : sorterModelType =
        match name with
        | "Simple" -> Simple simpleType
        | "SimpleR" -> SimpleR simpleType
        | "SimpleS" -> SimpleS simpleType
        | "Unknown" -> Unknown
        | _ -> invalidArg "SorterModelType" "Choose Simple, SimpleR, SimpleS, or Unknown."

    let toString (model:sorterModelType) : string =
        match model with
        | Simple sms -> sms |> SimpleSorterModelType.toString
        | SimpleR sms -> (SimpleSorterModelType.toString sms) + "R"
        | SimpleS sms -> (SimpleSorterModelType.toString sms) + "S"
        | Unknown -> "Unknown"

    let fromString (s:string) : sorterModelType =
        match s with
        | "Unknown" -> Unknown
        | "Msce" -> Simple Msce
        | "Mssi" -> Simple Mssi
        | "Msrs" -> Simple Msrs
        | "Msuf4" -> Simple Msuf4
        | "Msuf6" -> Simple Msuf6
        | "MsceR" -> SimpleR Msce
        | "MsceS" -> SimpleS Msce
        | "MssiR" -> SimpleR Mssi
        | "MssiS" -> SimpleS Mssi
        | "MsrsR" -> SimpleR Msrs
        | "MsrsS" -> SimpleS Msrs
        | "Msuf4R" -> SimpleR Msuf4
        | "Msuf4S" -> SimpleS Msuf4
        | "Msuf6R" -> SimpleR Msuf6
        | "Msuf6S" -> SimpleS Msuf6
        | "MsufK" | "msuf_k" -> Simple MsufK
        | "MsufKR" -> SimpleR MsufK
        | "MsufKS" -> SimpleS MsufK
        | _ -> failwithf "Unknown SorterModelType: %s" s
