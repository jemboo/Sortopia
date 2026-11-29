using MessagePack;
using System.Buffers;
using Microsoft.FSharp.Core;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Sorting.Inputs;
using Sortopia.Core.Serialization;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed class DataCodecTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static sortopiaStorageData Value() => sortopiaStorageData.NewSortableTests(
        sortableTests.NewBools(sortableBinaryTests.create(Guid.NewGuid(), 4, [])));

    [Fact]
    public void Limits_are_32_times_the_previous_values_and_lengths_are_64_bit()
    {
        Assert.Equal(256L * 1024 * 1024 * 32, DataCodec.maxBytes);
        Assert.Equal(1024L * 1024 * 1024 * 32, DataCodec.maxRawBytes);
        var chunks = Enumerable.Repeat(new byte[1024 * 1024], 8192).ToArray();
        Assert.Equal(3L + 8192L * (5 + 1024 * 1024), ChunkedStorage.wireLength(chunks));
        Assert.Equal(8L * 1024 * 1024 * 1024, ChunkedStorage.sequence(chunks).Length);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(17)]
    [InlineData(64)]
    public void Chunked_and_legacy_payloads_round_trip_with_bounded_buffers(int chunkSize)
    {
        var value = Value();
        var encoded = DataCodec.encodeWithChunkSize(chunkSize, value);
        var decoded = DataCodec.decodeStored("SortableTests", encoded.Item2, encoded.Item1);
        Assert.Equal(DataCodec.encode(value), DataCodec.encode(decoded));
        Assert.ThrowsAny<Exception>(() => DataCodec.decodeStored("SortableTests", encoded.Item2 + 1, encoded.Item1));
        Assert.ThrowsAny<Exception>(() => DataCodec.decodeStored("SortableTests", encoded.Item2 - 1, encoded.Item1));
        Assert.Throws<InvalidOperationException>(() => DataCodec.decodeStored("SortableTests", DataCodec.maxRawBytes + 1, encoded.Item1));
    }

    [Fact]
    public void Chunked_files_support_header_queries_loading_and_checksum_validation()
    {
        var directory = Directory.CreateTempSubdirectory("Sortopia-chunked-");
        try
        {
            var value = Value();
            var encoded = DataCodec.encodeWithChunkSize(8, value);
            Assert.True(encoded.Item1.IsChunked);
            var chunks = DataCodec.payloadChunks(encoded.Item1);
            var key = DataKey.create(Guid.NewGuid(), "Tests", false, "test", "1",
                sortopiaDataType.NewSortableTests("sample"), [], parameterSet.fromBindings([]), []);
            var store = new SortopiaFileDb(directory.FullName, key.Reference.ProjectId);
            var path = store.GetPath(key.Reference);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var envelope = new dataEnvelopeDto(2, key.Reference.ProjectId, key.Id, key.QueryId, false,
                "SortableTests", "sample", key.QueryBytes, key.IdentityBytes, DataCodec.compression(encoded.Item1),
                encoded.Item2, ChunkedStorage.hash(chunks), []);
            void Write()
            {
                using var stream = File.Create(path);
                DataEnvelope.write(stream, envelope, encoded.Item1, Token);
            }
            Write();
            Assert.Empty(store.ReadQueryParameters(key.Reference, Token));
            Assert.Equal(ChunkedStorage.wireLength(chunks), DataEnvelope.readHeader(path, Token).PayloadLength);
            var loaded = ((ISortopiaDb)store).Load(key.Reference, Token);
            Assert.True(loaded.IsOk, loaded.IsError ? loaded.ErrorValue : "");
            Assert.Equal(DataCodec.encode(value), DataCodec.encode(loaded.ResultValue.Value));
            Assert.True(store.CheckIntegrity(key, Token).IsOk);
            chunks[0][0] ^= 1;
            Write();
            var damaged = store.CheckIntegrity(key, Token);
            Assert.True(damaged.IsError);
            Assert.Contains("checksum", damaged.ErrorValue);
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData(2147483648L)]
    [InlineData(4294967296L)]
    [InlineData(8589934592L - 64)]
    public void Chunked_header_lengths_exceed_32_bit_ranges_without_allocating_the_payload(long payloadLength)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(buffer);
        writer.WriteArrayHeader(4); writer.Write(2); writer.Write(new byte[] { 1, 2 }); writer.Write(payloadLength); writer.Flush();
        var fileLength = buffer.WrittenCount + payloadLength;
        Assert.Equal(payloadLength, ChunkedStorage.readHeader(buffer.WrittenSpan.ToArray(), fileLength).Item2);
        Assert.Throws<InvalidOperationException>(() => ChunkedStorage.readHeader(buffer.WrittenSpan.ToArray(), fileLength + 1));
        Assert.Throws<InvalidOperationException>(() => ChunkedStorage.readHeader(buffer.WrittenSpan.ToArray(), DataCodec.maxBytes + 1));
    }

    [Fact]
    public void Bounded_writer_accepts_the_limit_and_rejects_one_more_byte()
    {
        List<byte[]> chunks = [];
        var writer = new ChunkWriter(8, 17, FuncConvert.FromAction<byte[]>(chunks.Add));
        var buffer = (IBufferWriter<byte>)writer;
        for (var i = 0; i < 17; i++) { buffer.GetSpan(1)[0] = (byte)i; buffer.Advance(1); }
        writer.Complete();
        Assert.Equal(17, writer.Length);
        Assert.Equal(Enumerable.Range(0, 17).Select(i => (byte)i), chunks.SelectMany(chunk => chunk));
        buffer.GetSpan(1)[0] = 17;
        Assert.Throws<InvalidOperationException>(() => buffer.Advance(1));
    }

    [Theory]
    [InlineData(2147483648L)]
    [InlineData(4294967296L)]
    [InlineData(34359738368L)]
    [InlineData(34359738369L)]
    public void Inspection_preserves_64_bit_raw_lengths_and_enforces_the_new_limit(long rawLength)
    {
        var directory = Directory.CreateTempSubdirectory("Sortopia-long-header-");
        try
        {
            var key = DataKey.create(Guid.NewGuid(), "Tests", false, "test", "1",
                sortopiaDataType.NewSortableTests("sample"), [], parameterSet.fromBindings([]), []);
            var store = new SortopiaFileDb(directory.FullName, key.Reference.ProjectId);
            var path = store.GetPath(key.Reference);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var payload = storedPayload.NewChunked([[1, 2, 3]]);
            var envelope = new dataEnvelopeDto(2, key.Reference.ProjectId, key.Id, key.QueryId, false,
                "SortableTests", "sample", key.QueryBytes, key.IdentityBytes, DataCodec.compression(payload),
                rawLength, ChunkedStorage.hash(DataCodec.payloadChunks(payload)), []);
            using (var stream = File.Create(path)) DataEnvelope.write(stream, envelope, payload, Token);
            if (rawLength > DataCodec.maxRawBytes)
            {
                Assert.Throws<InvalidOperationException>(() => DataEnvelope.readHeader(path, Token));
                Assert.True(store.CheckIntegrity(key, Token).IsError);
            }
            else
            {
                Assert.Equal(rawLength, DataEnvelope.readHeader(path, Token).Envelope.RawLength);
                Assert.True(store.CheckIntegrity(key, Token).IsOk);
            }
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(65535)]
    [InlineData(65536)]
    [InlineData(1048576)]
    public void Length_without_payload_copy_matches_actual_wire_bytes_at_binary_header_boundaries(int length)
    {
        foreach (var kind in new[] { "SorterPoolSet", new string('x', 32), "Résumé" })
        {
            var dto = new sortopiaStorageDataDto(2, kind, new byte[length]);
            Assert.Equal(MessagePackSetup.serialize(dto).LongLength, DataCodec.payloadLength(dto));
        }
    }

    [Fact]
    public void Decode_still_rejects_incorrect_declared_length_before_reading_inner_data()
    {
        var dto = new sortopiaStorageDataDto(2, "SorterPoolSet", [1, 2, 3]);
        var bytes = MessagePackSerializer.Serialize(dto, DataCodec.compressedOptions, TestContext.Current.CancellationToken);
        var error = Assert.Throws<InvalidOperationException>(() =>
            DataCodec.decode(dto.Kind, (int)DataCodec.payloadLength(dto) + 1, bytes));
        Assert.Contains("length does not match", error.Message);
    }
}
