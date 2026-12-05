namespace Sortopia.Evaluation.Serialization

open System
open System.Buffers
open FSharp.UMX
open MessagePack
open MessagePack.Formatters
open MessagePack.Resolvers
open Sortopia.Core.Serialization
open Sortopia.Evaluation.Sgd

/// Histogram bins occupy three integer slots: CE length, stage length, count.
type private SorterLengthHistogramBinFormatter() =
    interface IMessagePackFormatter<sorterLengthHistogramBin> with
        member _.Serialize(writer: byref<MessagePackWriter>, value, _) =
            writer.WriteArrayHeader 3
            writer.Write (int value.CeLength)
            writer.Write (int value.StageLength)
            writer.Write (int value.Count)

        member _.Deserialize(reader: byref<MessagePackReader>, options) =
            options.Security.DepthStep(&reader)
            try
                if reader.ReadArrayHeader() <> 3 then
                    raise (MessagePackSerializationException "A histogram bin must contain CE length, stage length and count.")
                { CeLength = UMX.tag (reader.ReadInt32()); StageLength = UMX.tag (reader.ReadInt32()); Count = UMX.tag (reader.ReadInt32()) }
            finally
                reader.Depth <- reader.Depth - 1

/// Store only lengths and positions, using the same validated layout as snapshots.
type private SummaryLatticeFormatter() =
    interface IMessagePackFormatter<sorterPoolLattice> with
        member _.Serialize(writer: byref<MessagePackWriter>, value, options) =
            MessagePackSerializer.Serialize(&writer, SorterPoolLatticeDto.fromDomain value, options)
        member _.Deserialize(reader: byref<MessagePackReader>, options) =
            MessagePackSerializer.Deserialize<sorterPoolLatticeDto>(&reader, options) |> SorterPoolLatticeDto.toDomain

module SorterPoolSummarySetCodec =
    let private options =
        let resolver = CompositeResolver.Create(
            [| SorterLengthHistogramBinFormatter() :> IMessagePackFormatter
               SummaryLatticeFormatter() :> IMessagePackFormatter |],
            [| MessagePackSetup.options.Resolver |])
        MessagePackSetup.options.WithResolver resolver

    let encode value =
        let value = SorterPoolSummarySet.validate value
        MessagePackSerializer.Serialize(value, options)

    let decode (bytes: byte array) =
        MessagePackSerializer.Deserialize<sorterPoolSummarySet>(ReadOnlyMemory<byte>(bytes), options)
        |> SorterPoolSummarySet.validate

    let encodeTo (writer: IBufferWriter<byte>) value =
        MessagePackSerializer.Serialize(writer, SorterPoolSummarySet.validate value, options)

    let decodeSequence (bytes: ReadOnlySequence<byte>) =
        MessagePackSerializer.Deserialize<sorterPoolSummarySet>(&bytes, options)
        |> SorterPoolSummarySet.validate
