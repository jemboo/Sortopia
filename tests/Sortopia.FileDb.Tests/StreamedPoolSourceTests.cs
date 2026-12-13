using MessagePack;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Sortopia.Core.Serialization;
using Sortopia.Evaluation.Sgd;
using Sortopia.Evaluation.Serialization;
using Sortopia.Functions;
using Sortopia.Permutations;
using Sortopia.Runs;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed partial class PreparedExecutionTests
{
    [MessagePackObject]
    public sealed record LegacyPoolLatticeSetDto(
        [property: Key(0)] int Version, [property: Key(1)] int Generation,
        [property: Key(2)] Guid TestsId, [property: Key(3)] sorterPoolDto[] Pools);

    private static byte[] LegacyV6Payload(sorterPoolSetDto dto)
    {
        var raw = MessagePackSetup.serialize(dto);
        var reader = new MessagePackReader(raw);
        reader.ReadArrayHeader(); reader.ReadInt32();
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(buffer);
        writer.WriteArrayHeader(6); writer.Write(6);
        writer.WriteRaw(raw.AsSpan((int)reader.Consumed));
        // The obsolete field's contents are deliberately not a current domain type.
        writer.WriteArrayHeader(3); writer.Write(1); writer.Write(2); writer.Write(3);
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    private static sorterPoolSet WithLattice(sorterPoolSet value) => SorterPoolSet.withLattice([31, 7, 11],
        MapModule.OfSeq(value.Pools.Select((pool, index) => Tuple.Create(pool.Id, latticePoint.create([index * 10, -5, 8])))), value);

    private (SortopiaFileDb Store, dataKey Key, string Path, dataEnvelopeDto Header, storedPayload Payload) WritePoolSource(sorterPoolSet pools, int chunkSize)
    {
        var key = DataKey.create(Guid.NewGuid(), "Results", false, "source", "1", sortopiaDataType.NewSorterPoolSet(""), [], parameterSet.fromBindings([]), []);
        var store = new SortopiaFileDb(Path.Combine(Root, "StreamingSource"), key.Reference.ProjectId);
        var encoded = DataCodec.encodeWithChunkSize(chunkSize, sortopiaStorageData.NewSorterPoolSet(pools));
        var payload = encoded.Item1;
        var header = new dataEnvelopeDto(payload.IsChunked ? 2 : 1, key.Reference.ProjectId, key.Id, key.QueryId, false,
            "SorterPoolSet", "", key.QueryBytes, key.IdentityBytes, DataCodec.compression(payload), encoded.Item2,
            ChunkedStorage.hash(DataCodec.payloadChunks(payload)), payload.IsLegacy ? DataCodec.payloadChunks(payload)[0] : []);
        var path = store.GetPath(key.Reference);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var stream = File.Create(path)) DataEnvelope.write(stream, header, payload, Token);
        return (store, key, path, header, payload);
    }

    private (SortopiaFileDb Store, dataKey Key) PoolDestination(storedDataReference source)
    {
        var key = DataKey.create(Guid.NewGuid(), "Setup", true, SetupFunctionNames.poolSource, "1",
            sortopiaDataType.NewSorterPoolSet(""), [], parameterSet.fromBindings([]), [source]);
        return (new SortopiaFileDb(Path.Combine(Root, "StreamingDestination"), key.Reference.ProjectId), key);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Empty_pools_stream_copy_and_select_with_or_without_a_lattice(bool allEmpty, bool mapped)
    {
        var original = PoolBranch(false, "Random(rng=LCG, seed=17)").Source;
        if (mapped) original = WithLattice(original);
        var pools = new sorterPoolSet(original.Generation, original.TestsId,
            original.Pools.Select((pool, index) => index == 0 || allEmpty
                ? new sorterPool(pool.Id, pool.RawCeLength, [], pool.Genealogy) : pool).ToArray(), original.Lattice);
        var source = WritePoolSource(pools, 37);
        var target = PoolDestination(source.Key.Reference);
        Assert.True(source.Store.CheckIntegrity(source.Key, Token).IsOk);
        var copied = target.Store.CopyPoolSource(target.Key, source.Path, source.Key.Reference, pools.TestsId, 8, pools.Generation, Token);
        Assert.True(target.Store.CheckIntegrity(target.Key, Token).IsOk);
        Assert.True(target.Store.CopyPoolSource(target.Key, source.Path, source.Key.Reference, pools.TestsId, 8, pools.Generation, Token).Reused);
        var loaded = ((ISortopiaDb)target.Store).Load(copied.Reference, Token);
        Assert.True(loaded.IsOk);
        Assert.Equal(DataCodec.encode(sortopiaStorageData.NewSorterPoolSet(pools)), DataCodec.encode(loaded.ResultValue.Value));
        var selected = source.Store.SelectPoolSource(source.Key.Reference, InitialPoolSelection.defaultValue, pools.Pools.Length, Token);
        Assert.Equal(pools.Pools.Sum(pool => pool.Members.Length), selected.Pools.Sum(pool => pool.Members.Length));
        if (mapped) Assert.Equal(pools.Pools.Length, selected.Lattice.Value.Positions.Count);
        else Assert.Null(selected.Lattice);

        // Invalid lattice metadata is still rejected after streamed pool validation.
        var dto = SorterPoolSetDto.fromDomain(pools);
        var invalidLattice = FSharpOption<sorterPoolLatticeDto>.Some(new(1, [new(Guid.NewGuid(), [0])], [1]));
        var raw = MessagePackSetup.serialize(new sorterPoolSetDto(dto.Version, dto.Generation, dto.TestsId, dto.Pools, invalidLattice));
        var chunks = raw.Chunk(37).Select(chunk => MessagePackSerializer.Serialize(chunk, DataCodec.chunkOptions, Token)).ToArray();
        var payload = storedPayload.NewChunked(chunks);
        var header = new dataEnvelopeDto(2, source.Header.ProjectId, source.Header.Id, source.Header.QueryId, false, "SorterPoolSet", "",
            source.Header.QueryBytes, source.Header.IdentityBytes, DataCodec.compression(payload), raw.Length, ChunkedStorage.hash(chunks), []);
        using (var stream = File.Create(source.Path)) DataEnvelope.write(stream, header, payload, Token);
        Assert.Throws<ArgumentException>(() => source.Store.SelectPoolSource(source.Key.Reference, InitialPoolSelection.defaultValue, 1, Token));
        Assert.Throws<ArgumentException>(() => target.Store.CopyPoolSource(target.Key, source.Path, source.Key.Reference, pools.TestsId, 8, pools.Generation, Token));
    }

    [Theory]
    [InlineData("Random(rng=LCG, seed=17)", 17)]
    [InlineData("Random(rng=Net, seed=42)", 1003)]
    [InlineData("Random(rng=SplitMix64, seed=42)", 16777216)]
    [InlineData("Best(aggregation=Mean, measure=CeLen(fUnsorted=false, fRefl=false))", 31)]
    [InlineData("Best(aggregation=BestMember, measure=CeLen(fUnsorted=false, fRefl=false))", 16777216)]
    public void Streamed_pool_selection_matches_full_population_selection_and_order(string text, int chunkSize)
    {
        var pools = WithLattice(PoolBranch(false, text).Source);
        var source = WritePoolSource(pools, chunkSize);
        var selection = InitialPoolSelection.fromString(text);
        foreach (var count in new[] { 1, pools.Pools.Length })
        {
            var selected = InitialPoolSelection.selectSet(selection, count, pools);
            var expected = new sorterPoolSet(selected.Generation, selected.TestsId,
                selected.Pools.Select(SorterPoolGenealogy.clear).ToArray(), selected.Lattice);
            var actual = source.Store.SelectPoolSource(source.Key.Reference, selection, count, Token);
            Assert.Equal(DataCodec.encode(sortopiaStorageData.NewSorterPoolSet(expected)), DataCodec.encode(sortopiaStorageData.NewSorterPoolSet(actual)));
        }
        Assert.Throws<ArgumentException>(() => source.Store.SelectPoolSource(source.Key.Reference, selection, pools.Pools.Length + 1, Token));
    }

    [Theory]
    [InlineData(17)]
    [InlineData(1003)]
    [InlineData(16777216)]
    public void Streamed_pool_copy_preserves_payload_across_chunk_boundaries_and_reuses_it(int chunkSize)
    {
        var pools = WithLattice(PoolBranch(false, "Random(rng=LCG, seed=17)").Source);
        var source = WritePoolSource(pools, chunkSize);
        var target = PoolDestination(source.Key.Reference);
        var copied = target.Store.CopyPoolSource(target.Key, source.Path, source.Key.Reference, pools.TestsId, 8, pools.Generation, Token);
        Assert.False(copied.Reused);
        var targetPath = target.Store.GetPath(copied.Reference);
        var sourceHeader = DataEnvelope.readHeader(source.Path, Token);
        var targetHeader = DataEnvelope.readHeader(targetPath, Token);
        Assert.Equal(File.ReadAllBytes(source.Path).AsSpan((int)sourceHeader.PayloadOffset).ToArray(),
            File.ReadAllBytes(targetPath).AsSpan((int)targetHeader.PayloadOffset).ToArray());
        Assert.True(target.Store.CheckIntegrity(target.Key, Token).IsOk);
        var loaded = ((ISortopiaDb)target.Store).Load(copied.Reference, Token);
        Assert.True(loaded.IsOk, loaded.IsError ? loaded.ErrorValue : "");
        Assert.Equal(DataCodec.encode(sortopiaStorageData.NewSorterPoolSet(pools)), DataCodec.encode(loaded.ResultValue.Value));
        using (var setupLock = new FileStream(Path.Combine(target.Store.ProjectFolder, "data", ".write.lock"), FileMode.Open, FileAccess.Read, FileShare.None))
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            Assert.True(target.Store.CopyPoolSource(target.Key, source.Path, source.Key.Reference, pools.TestsId, 8, pools.Generation, deadline.Token).Reused);
        }
        Assert.Empty(Directory.GetFiles(target.Store.ProjectFolder, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void Streamed_pool_copy_accepts_an_equivalent_previously_serialized_setup()
    {
        var pools = WithLattice(PoolBranch(true, "Random(rng=LCG, seed=17)").Source);
        var source = WritePoolSource(pools, 31);
        var target = PoolDestination(source.Key.Reference);
        var value = sortopiaStorageData.NewSorterPoolSet(pools);
        var original = ((ISortopiaDb)target.Store).GetOrCreate(target.Key, FuncConvert.FromFunc(() => FSharpResult<sortopiaStorageData, string>.NewOk(value)), Token);
        Assert.True(original.IsOk);
        var before = File.ReadAllBytes(target.Store.GetPath(target.Key.Reference));
        Assert.True(target.Store.CopyPoolSource(target.Key, source.Path, source.Key.Reference, pools.TestsId, 8, pools.Generation, Token).Reused);
        Assert.Equal(before, File.ReadAllBytes(target.Store.GetPath(target.Key.Reference)));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void Streamed_legacy_pools_without_lattice_can_be_selected_and_reuse_current_encoding(int version)
    {
        var pools = PoolBranch(version == 3, "Random(rng=LCG, seed=17)").Source;
        if (version == 2) pools = new(pools.Generation, pools.TestsId, pools.Pools.Select(SorterPoolGenealogy.clear).ToArray(), null);
        var source = WritePoolSource(pools, 31);
        var target = PoolDestination(source.Key.Reference);
        var dto = SorterPoolSetDto.fromDomain(pools);
        var raw = version == 6
            ? LegacyV6Payload(dto)
            : version >= 4
            ? MessagePackSetup.serialize(new sorterPoolSetDto(version, dto.Generation, dto.TestsId, dto.Pools, null))
            : MessagePackSetup.serialize(new LegacyPoolLatticeSetDto(version, dto.Generation, dto.TestsId, dto.Pools));
        var chunks = raw.Chunk(31).Select(chunk => MessagePackSerializer.Serialize(chunk, DataCodec.chunkOptions, Token)).ToArray();
        var payload = storedPayload.NewChunked(chunks);
        var header = new dataEnvelopeDto(2, source.Header.ProjectId, source.Header.Id, source.Header.QueryId, false, "SorterPoolSet", "",
            source.Header.QueryBytes, source.Header.IdentityBytes, DataCodec.compression(payload), raw.Length, ChunkedStorage.hash(chunks), []);
        using (var stream = File.Create(source.Path)) DataEnvelope.write(stream, header, payload, Token);
        var selected = source.Store.SelectPoolSource(source.Key.Reference, InitialPoolSelection.defaultValue, 1, Token);
        Assert.Null(selected.Lattice);
        Assert.Equal(InitialPoolSelection.select(InitialPoolSelection.defaultValue, 1, pools)[0].Id, selected.Pools[0].Id);
        var value = sortopiaStorageData.NewSorterPoolSet(pools);
        Assert.True(((ISortopiaDb)target.Store).GetOrCreate(target.Key,
            FuncConvert.FromFunc(() => FSharpResult<sortopiaStorageData, string>.NewOk(value)), Token).IsOk);
        Assert.True(target.Store.CopyPoolSource(target.Key, source.Path, source.Key.Reference, pools.TestsId, 8, pools.Generation, Token).Reused);
    }

    [Fact]
    public void Legacy_summary_layout_comes_from_its_exact_source_and_old_extra_fields_are_ignored()
    {
        var pools = WithLattice(PoolBranch(false, "Random(rng=LCG, seed=17)").Source);
        var source = WritePoolSource(pools, 31);
        var dto = SorterPoolSetDto.fromDomain(pools);
        var raw = LegacyV6Payload(dto);
        var chunks = raw.Chunk(31).Select(chunk => MessagePackSerializer.Serialize(chunk, DataCodec.chunkOptions, Token)).ToArray();
        var payload = storedPayload.NewChunked(chunks);
        var header = new dataEnvelopeDto(2, source.Header.ProjectId, source.Header.Id, source.Header.QueryId, false, "SorterPoolSet", "",
            source.Header.QueryBytes, source.Header.IdentityBytes, DataCodec.compression(payload), raw.Length, ChunkedStorage.hash(chunks), []);
        using (var stream = File.Create(source.Path)) DataEnvelope.write(stream, header, payload, Token);
        var summary = new sorterPoolSummarySet(pools.TestsId, pools.Pools.Select((pool, index) => new sgdPoolStatistics {
            PoolId = pool.Id, PoolIndex = index, Generation = pools.Generation, MemberCount = pool.Members.Length
        }).ToArray(), null);
        var restored = source.Store.PoolSummaryLayout(summary, [source.Key.Reference], Token);
        Assert.Equal(pools.Lattice, restored.Lattice);
        Assert.Same(summary.Rows, restored.Rows);
        Assert.Null(source.Store.PoolSummaryLayout(summary, [], Token).Lattice);
        summary.TestsId = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => source.Store.PoolSummaryLayout(summary, [source.Key.Reference], Token));
        var target = PoolDestination(source.Key.Reference);
        var value = sortopiaStorageData.NewSorterPoolSet(pools);
        Assert.True(((ISortopiaDb)target.Store).GetOrCreate(target.Key,
            FuncConvert.FromFunc(() => FSharpResult<sortopiaStorageData, string>.NewOk(value)), Token).IsOk);
        Assert.True(target.Store.CopyPoolSource(target.Key, source.Path, source.Key.Reference, pools.TestsId, 8, pools.Generation, Token).Reused);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Streamed_pool_copy_rejects_a_different_lattice_without_overwriting_cached_data(bool changeLengths)
    {
        var pools = WithLattice(PoolBranch(false, "Random(rng=LCG, seed=17)").Source);
        var source = WritePoolSource(pools, 31);
        var target = PoolDestination(source.Key.Reference);
        var dto = SorterPoolSetDto.fromDomain(pools);
        if (changeLengths) dto.Lattice.Value.Lengths[0] += 1;
        else dto.Lattice.Value.Positions[0].Coordinates[0] += 1;
        var changed = sortopiaStorageData.NewSorterPoolSet(SorterPoolSetDto.toDomain(dto));
        Assert.True(((ISortopiaDb)target.Store).GetOrCreate(target.Key,
            FuncConvert.FromFunc(() => FSharpResult<sortopiaStorageData, string>.NewOk(changed)), Token).IsOk);
        var before = File.ReadAllBytes(target.Store.GetPath(target.Key.Reference));
        var error = Assert.Throws<InvalidOperationException>(() => target.Store.CopyPoolSource(target.Key, source.Path, source.Key.Reference,
            pools.TestsId, 8, pools.Generation, Token));
        Assert.Contains("differ", error.Message);
        Assert.Equal(before, File.ReadAllBytes(target.Store.GetPath(target.Key.Reference)));
    }

    [Theory]
    [InlineData("duplicate point")]
    [InlineData("unknown pool")]
    [InlineData("missing pool")]
    [InlineData("wrong dimension")]
    [InlineData("zero length")]
    [InlineData("missing lengths")]
    [InlineData("negative coordinate")]
    [InlineData("coordinate at length")]
    [InlineData("legacy unbounded")]
    public void Streamed_pool_readers_reject_invalid_lattice_even_with_valid_checksum(string failure)
    {
        var pools = WithLattice(PoolBranch(false, "Random(rng=LCG, seed=17)").Source);
        var source = WritePoolSource(pools, 37);
        var target = PoolDestination(source.Key.Reference);
        var dto = SorterPoolSetDto.fromDomain(pools);
        var lattice = dto.Lattice.Value;
        var positions = lattice.Positions.ToArray();
        if (failure == "duplicate point") positions[^1] = new(positions[^1].PoolId, positions[0].Coordinates);
        if (failure == "unknown pool") positions[^1] = new(Guid.NewGuid(), positions[^1].Coordinates);
        if (failure == "missing pool") positions = positions.Skip(1).ToArray();
        if (failure == "negative coordinate") positions[^1] = new(positions[^1].PoolId, [-1, 0, 0]);
        if (failure == "coordinate at length") positions[^1] = new(positions[^1].PoolId, [31, 0, 0]);
        var lengths = failure switch { "zero length" => [31, 0, 11], "missing lengths" => null, _ => lattice.Lengths };
        var invalid = new sorterPoolSetDto(failure == "legacy unbounded" ? 4 : dto.Version, dto.Generation, dto.TestsId, dto.Pools,
            FSharpOption<sorterPoolLatticeDto>.Some(new(failure == "wrong dimension" ? 2 : 3, positions, lengths!)));
        var raw = MessagePackSetup.serialize(invalid);
        var chunks = raw.Chunk(37).Select(chunk => MessagePackSerializer.Serialize(chunk, DataCodec.chunkOptions, Token)).ToArray();
        var payload = storedPayload.NewChunked(chunks);
        var header = new dataEnvelopeDto(2, source.Header.ProjectId, source.Header.Id, source.Header.QueryId, false, "SorterPoolSet", "",
            source.Header.QueryBytes, source.Header.IdentityBytes, DataCodec.compression(payload), raw.Length, ChunkedStorage.hash(chunks), []);
        using (var stream = File.Create(source.Path)) DataEnvelope.write(stream, header, payload, Token);
        Assert.ThrowsAny<ArgumentException>(() => target.Store.CopyPoolSource(target.Key, source.Path, source.Key.Reference,
            pools.TestsId, 8, pools.Generation, Token));
        Assert.False(File.Exists(target.Store.GetPath(target.Key.Reference)));
        Assert.ThrowsAny<ArgumentException>(() => source.Store.SelectPoolSource(source.Key.Reference, InitialPoolSelection.defaultValue, 1, Token));
    }

    [Fact]
    public void Streamed_pool_copy_rejects_a_different_valid_cached_population_without_overwriting_it()
    {
        var pools = PoolBranch(false, "Random(rng=LCG, seed=17)").Source;
        var source = WritePoolSource(pools, 41);
        var target = PoolDestination(source.Key.Reference);
        var dto = SorterPoolSetDto.fromDomain(pools);
        var first = dto.Pools[0];
        dto.Pools[0] = new(first.Id, first.RawCeLength + 1, first.Members, first.Genealogy);
        var changed = sortopiaStorageData.NewSorterPoolSet(SorterPoolSetDto.toDomain(dto));
        var cached = ((ISortopiaDb)target.Store).GetOrCreate(target.Key, FuncConvert.FromFunc(() => FSharpResult<sortopiaStorageData, string>.NewOk(changed)), Token);
        Assert.True(cached.IsOk);
        var before = File.ReadAllBytes(target.Store.GetPath(target.Key.Reference));
        var error = Assert.Throws<InvalidOperationException>(() => target.Store.CopyPoolSource(target.Key, source.Path, source.Key.Reference, pools.TestsId, 8, pools.Generation, Token));
        Assert.Contains("differ", error.Message);
        Assert.Equal(before, File.ReadAllBytes(target.Store.GetPath(target.Key.Reference)));
    }

    [Theory]
    [InlineData("tests")]
    [InlineData("width")]
    [InlineData("generation")]
    [InlineData("checksum")]
    [InlineData("raw-length")]
    [InlineData("cancel")]
    public void Streamed_pool_copy_rejects_invalid_inputs_before_publishing(string failure)
    {
        var pools = PoolBranch(false, "Random(rng=LCG, seed=17)").Source;
        var source = WritePoolSource(pools, 37);
        var target = PoolDestination(source.Key.Reference);
        using var cancellation = new CancellationTokenSource();
        if (failure == "cancel") cancellation.Cancel();
        if (failure == "checksum")
        {
            var chunks = DataCodec.payloadChunks(source.Payload);
            chunks[^1][^1] ^= 1;
            using var stream = File.Create(source.Path);
            DataEnvelope.write(stream, source.Header, source.Payload, Token);
        }
        if (failure == "raw-length")
        {
            var old = source.Header;
            var header = new dataEnvelopeDto(old.Version, old.ProjectId, old.Id, old.QueryId, old.IsSetup, old.Kind, old.Label,
                old.QueryBytes, old.IdentityBytes, old.Compression, old.RawLength + 1, old.Checksum, old.Payload);
            using var stream = File.Create(source.Path);
            DataEnvelope.write(stream, header, source.Payload, Token);
        }
        var error = Assert.ThrowsAny<Exception>(() => target.Store.CopyPoolSource(target.Key, source.Path, source.Key.Reference,
            failure == "tests" ? Guid.NewGuid() : pools.TestsId, failure == "width" ? 4 : 8,
            failure == "generation" ? pools.Generation + 1 : pools.Generation, cancellation.Token));
        if (failure == "tests") Assert.Contains("exact SortableTests", error.Message);
        if (failure == "width") Assert.Contains("matching channel counts", error.Message);
        if (failure == "generation") Assert.Contains("generation", error.Message);
        if (failure == "cancel") Assert.IsAssignableFrom<OperationCanceledException>(error);
        if (failure == "raw-length") Assert.Contains("raw length", error.Message);
        Assert.False(File.Exists(target.Store.GetPath(target.Key.Reference)));
        if (Directory.Exists(target.Store.ProjectFolder)) Assert.Empty(Directory.GetFiles(target.Store.ProjectFolder, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void Streamed_pool_validation_rejects_late_invalid_members_even_with_a_valid_checksum()
    {
        var pools = PoolBranch(false, "Random(rng=LCG, seed=17)").Source;
        var source = WritePoolSource(pools, 37);
        var target = PoolDestination(source.Key.Reference);
        var dto = SorterPoolSetDto.fromDomain(pools);
        var last = dto.Pools[^1].Members[^1];
        dto.Pools[^1].Members[^1] = new(last.Id, last.Model, -1, last.MutationMod, last.Birthday, last.ParentId, last.Evaluation, last.Lifespan);
        var raw = MessagePackSetup.serialize(dto);
        var chunks = raw.Chunk(37).Select(chunk => MessagePackSerializer.Serialize(chunk, DataCodec.chunkOptions, Token)).ToArray();
        var payload = storedPayload.NewChunked(chunks);
        var header = new dataEnvelopeDto(2, source.Header.ProjectId, source.Header.Id, source.Header.QueryId, false, "SorterPoolSet", "",
            source.Header.QueryBytes, source.Header.IdentityBytes, DataCodec.compression(payload), raw.Length, ChunkedStorage.hash(chunks), []);
        using (var stream = File.Create(source.Path)) DataEnvelope.write(stream, header, payload, Token);
        Assert.True(source.Store.CheckIntegrity(source.Key, Token).IsOk);
        var error = Assert.ThrowsAny<Exception>(() => target.Store.CopyPoolSource(target.Key, source.Path, source.Key.Reference, pools.TestsId, 8, pools.Generation, Token));
        Assert.Contains("mutation cursor", error.Message);
        Assert.False(File.Exists(target.Store.GetPath(target.Key.Reference)));
        Assert.ThrowsAny<Exception>(() => source.Store.SelectPoolSource(source.Key.Reference, InitialPoolSelection.defaultValue, 1, Token));
    }
}
