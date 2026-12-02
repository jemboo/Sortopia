using MessagePack;
using Microsoft.FSharp.Core;
using Sortopia.Core.Serialization;
using Sortopia.Evaluation.Sgd;
using Sortopia.Evaluation.Serialization;
using Sortopia.Functions;
using Sortopia.Runs;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed partial class PreparedExecutionTests
{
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
    [InlineData("Random(rng=LCG, seed=17)", 17)]
    [InlineData("Random(rng=Net, seed=42)", 1003)]
    [InlineData("Random(rng=SplitMix64, seed=42)", 16777216)]
    [InlineData("Best(aggregation=Mean, measure=CeLen(fUnsorted=false, fRefl=false))", 31)]
    [InlineData("Best(aggregation=BestMember, measure=CeLen(fUnsorted=false, fRefl=false))", 16777216)]
    public void Streamed_pool_selection_matches_full_population_selection_and_order(string text, int chunkSize)
    {
        var pools = PoolBranch(false, text).Source;
        var source = WritePoolSource(pools, chunkSize);
        var selection = InitialPoolSelection.fromString(text);
        foreach (var count in new[] { 1, pools.Pools.Length })
        {
            var expected = new sorterPoolSet(pools.Generation, pools.TestsId,
                InitialPoolSelection.select(selection, count, pools).Select(SorterPoolGenealogy.clear).ToArray());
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
        var pools = PoolBranch(false, "Random(rng=LCG, seed=17)").Source;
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
        var pools = PoolBranch(true, "Random(rng=LCG, seed=17)").Source;
        var source = WritePoolSource(pools, 31);
        var target = PoolDestination(source.Key.Reference);
        var value = sortopiaStorageData.NewSorterPoolSet(pools);
        var original = ((ISortopiaDb)target.Store).GetOrCreate(target.Key, FuncConvert.FromFunc(() => FSharpResult<sortopiaStorageData, string>.NewOk(value)), Token);
        Assert.True(original.IsOk);
        var before = File.ReadAllBytes(target.Store.GetPath(target.Key.Reference));
        Assert.True(target.Store.CopyPoolSource(target.Key, source.Path, source.Key.Reference, pools.TestsId, 8, pools.Generation, Token).Reused);
        Assert.Equal(before, File.ReadAllBytes(target.Store.GetPath(target.Key.Reference)));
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
        dto.Pools[^1].Members[^1] = new(last.Id, last.Model, -1, last.MutationMod, last.Birthday, last.ParentId, last.Evaluation);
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
