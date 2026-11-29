// Run against the shared-history build with --lib:<Release assemblies>.
#r "FSharp.UMX.dll"
#r "Sortopia.Core.dll"
#r "Sortopia.Sorting.dll"
#r "Sortopia.Models.Sorting.dll"
#r "Sortopia.Evaluation.dll"
open System
open System.IO
open System.Runtime.CompilerServices
open System.Text.Json
open FSharp.UMX
open Sortopia.Evaluation.Sgd

let count = 100000
let allocated f =
    f() |> GC.KeepAlive
    let before = GC.GetAllocatedBytesForCurrentThread()
    let value = f()
    let bytes = GC.GetAllocatedBytesForCurrentThread() - before
    GC.KeepAlive value
    bytes
let root = SorterPoolHistory.root (UMX.tag (Guid.NewGuid()))
let arrayBytes = allocated (fun () -> Array.zeroCreate<sorterPoolBirth> count)
let historyBytes = allocated (fun () ->
    let mutable history = root
    for birthday in 0 .. count-1 do history <- SorterPoolHistory.extend 0 birthday history
    history)
let report =
    {| Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription
       BirthCount = count; FlatArrayAllocatedBytes = arrayBytes; SharedListAllocatedBytes = historyBytes
       FlatBirthBytes = Unsafe.SizeOf<sorterPoolBirth>(); MutationStepBytes = Unsafe.SizeOf<sorterPoolMutationStep>()
       MemberHistoryFieldBytes = Unsafe.SizeOf<sorterPoolHistory>(); ListBytesPerBirth = float historyBytes / float count |}
let json = JsonSerializer.Serialize(report, JsonSerializerOptions(WriteIndented = true))
printfn "%s" json
if fsi.CommandLineArgs.Length > 1 then File.WriteAllText(fsi.CommandLineArgs[1], json)
