namespace Sortopia.Models.Sorting.Serialization

open System
open System.Buffers
open FSharp.UMX
open MessagePack
open Sortopia.Core.Serialization
open Sortopia.Models.Sorting

[<MessagePackObject>]
type sorterModelSetDto =
    { [<Key(0)>] Id: Guid
      [<Key(1)>] Models: sorterModelDto array
      [<Key(2)>] RawCeLength: int }

module SorterModelSetDto =
    let fromDomain (models: sorterModelSet) : sorterModelSetDto =
        { Id = %models.Id
          Models = models.SorterModels |> Array.map SorterModelDto.fromDomain
          RawCeLength = %models.RawCeLength }

    let toDomain (dto: sorterModelSetDto) : sorterModelSet =
        sorterModelSet.create (UMX.tag dto.Id)
            (dto.Models |> Array.map SorterModelDto.toDomain) (UMX.tag dto.RawCeLength)

/// Same three fields as sorterModelSetDto. Convert one array element at a time
/// so repeated stages don't require a second population of live DTO objects.
module SorterModelSetCodec =
    let private options = MessagePackSetup.options
    let private modelFormatter = options.Resolver.GetFormatterWithVerify<sorterModelDto>()
    let private idFormatter = options.Resolver.GetFormatterWithVerify<Guid>()

    let encodeTo (destination: IBufferWriter<byte>) (models: sorterModelSet) =
        let mutable writer = MessagePackWriter(destination)
        writer.WriteArrayHeader 3
        idFormatter.Serialize(&writer, %models.Id, options)
        writer.WriteArrayHeader models.Count
        for model in models.SorterModels do
            modelFormatter.Serialize(&writer, SorterModelDto.fromDomain model, options)
        writer.Write(int models.RawCeLength)
        writer.Flush()

    let decodeSequence (bytes: ReadOnlySequence<byte>) =
        let mutable reader = MessagePackReader(&bytes)
        if reader.ReadArrayHeader() <> 3 then invalidOp "Invalid sorter model set."
        let id = idFormatter.Deserialize(&reader, options)
        let count = reader.ReadArrayHeader()
        let models = ResizeArray<sorterModel>(min count 4096)
        for _ in 1 .. count do
            models.Add(modelFormatter.Deserialize(&reader, options) |> SorterModelDto.toDomain)
        let rawCeLength = reader.ReadInt32()
        if not reader.End then invalidOp "Unexpected trailing sorter model data."
        sorterModelSet.create (UMX.tag id) (models.ToArray()) (UMX.tag rawCeLength)
