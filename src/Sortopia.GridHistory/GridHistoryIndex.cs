using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.FSharp.Core;
using Sortopia.Core.Serialization;
using Sortopia.Evaluation.Serialization;
using Sortopia.Evaluation.Sgd;
using Sortopia.Evaluation;

namespace Sortopia.GridHistory;

internal sealed record SummaryStamp(long Length, DateTime Modified, DateTime Created)
{
    internal static SummaryStamp Read(string path)
    {
        var file = new FileInfo(path);
        if ((file.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked summary files are not supported.");
        return new(file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc);
    }
}

internal sealed record GridIndexEntry(GridIndexBatch Batch, FSharpOption<sorterPoolLattice>? Lattice,
    IReadOnlyDictionary<Guid, int> Indices)
{
    internal static GridIndexEntry Build(sorterPoolSummarySet summary, sgdPoolStatistics[][] groups,
        CancellationToken token, FSharpOption<sorterPoolLattice>? priorLayout, IReadOnlyDictionary<Guid, int>? priorIndices)
    {
        IReadOnlyDictionary<Guid, int> indices = summary.Rows.DistinctBy(row => row.PoolId).ToDictionary(row => row.PoolId, row => row.PoolIndex);
        if (priorIndices is not null && indices.Count == priorIndices.Count &&
            indices.All(pair => priorIndices.TryGetValue(pair.Key, out var value) && pair.Value == value)) indices = priorIndices;
        var lattice = ReferenceEquals(priorLayout, summary.Lattice) || priorLayout?.Equals(summary.Lattice) == true
            ? priorLayout : summary.Lattice;
        return new(GridIndexBatch.Build(summary.TestsId, groups, token), lattice, indices);
    }
}

/// <summary>Disposable per-file metadata. Only the live run plan or summary discovery supplies source paths.</summary>
internal sealed class GridHistoryIndex(string folder, string? measure)
{
    private const string Version = "v1";
    private const int DigestSize = SHA256.HashSizeInBytes;
    private readonly string directory = Path.Combine(folder, Version);
    internal static string? DefaultFolder => AppContext.GetData("Sortopia.GridHistoryFolder") as string
        ?? (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify)
            is { Length: > 0 } root ? Path.Combine(root, "Sortopia", "GridHistory") : null);

    private sealed record Layout(byte[] Id, FSharpOption<sorterPoolLattice>? Lattice, IReadOnlyDictionary<Guid, int> Indices);
    private Layout? layout;
    internal int Hits { get; private set; }
    internal int Writes { get; private set; }

    private static byte[] Hash(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));
    private (string Path, byte[] Tag) Entry(string path, SummaryStamp stamp)
    {
        // Evaluation measure affects recovery of scores in legacy summaries.
        var id = Convert.ToHexString(Hash($"{Version}\0{Path.GetFullPath(path)}\0{measure}"));
        var tag = Hash(FormattableString.Invariant($"{id}:{stamp.Length}:{stamp.Modified.Ticks}:{stamp.Created.Ticks}"));
        return (Path.Combine(directory, id + ".idx"), tag);
    }

    private string LayoutPath(byte[] id)
    {
        if (id.Length != DigestSize) throw new InvalidDataException("Invalid layout key.");
        return Path.Combine(directory, Convert.ToHexString(id) + ".layout");
    }

    private Layout ReadLayout(byte[] id)
    {
        if (layout is not null && id.AsSpan().SequenceEqual(layout.Id)) return layout;
        var bytes = File.ReadAllBytes(LayoutPath(id));
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(id)) throw new InvalidDataException("Damaged grid layout.");
        var data = MessagePackSetup.deserialize<GridIndexLayout>(bytes);
        var lattice = data.Lattice is null ? null : FSharpOption<sorterPoolLattice>.Some(SorterPoolLatticeDto.toDomain(data.Lattice));
        return layout = new(id, lattice, data.Indices.ToDictionary());
    }

    private byte[] SaveLayout(GridIndexEntry batch, CancellationToken token)
    {
        if (layout is not null && ReferenceEquals(batch.Lattice, layout.Lattice)
            && ReferenceEquals(batch.Indices, layout.Indices)) return layout.Id;
        var bytes = MessagePackSetup.serialize(new GridIndexLayout(
            batch.Lattice is null ? null : SorterPoolLatticeDto.fromDomain(batch.Lattice.Value),
            batch.Indices.OrderBy(pair => pair.Value).ThenBy(pair => pair.Key).ToArray()));
        var id = SHA256.HashData(bytes);
        var path = LayoutPath(id);
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
            Publish(path, [], bytes, token);
        layout = new(id, batch.Lattice, batch.Indices);
        return id;
    }

    internal GridIndexEntry? TryRead(string path, SummaryStamp stamp, CancellationToken token)
    {
        try
        {
            var entry = Entry(path, stamp);
            if (!File.Exists(entry.Path)) return null;
            using var file = new FileStream(entry.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            Span<byte> header = stackalloc byte[2 * DigestSize];
            file.ReadExactly(header);
            if (!header[..DigestSize].SequenceEqual(entry.Tag)) return null;
            var bytes = new byte[checked((int)(file.Length - header.Length))];
            file.ReadExactly(bytes);
            if (!header[DigestSize..].SequenceEqual(SHA256.HashData(bytes))) return null;
            token.ThrowIfCancellationRequested();
            var batch = MessagePackSetup.deserialize<GridIndexBatch>(bytes);
            var shared = ReadLayout(batch.LayoutId);
            if (batch.Frames.Length == 0 || batch.EstimatedBytes <= 0 ||
                batch.Frames.Any(frame => frame.Ranges.Length != LatticeMetric.All.Count))
                throw new InvalidDataException("Invalid grid batch.");
            Hits++;
            return new(batch, shared.Lattice, shared.Indices);
        }
        catch (Exception error) when (Recoverable(error))
        {
            Debug.WriteLine($"Rebuilding grid index for {path}. {error.Message}");
            return null;
        }
    }

    internal void Save(string path, SummaryStamp stamp, GridIndexEntry batch, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(directory);
            var entry = Entry(path, stamp);
            var data = batch.Batch with { LayoutId = SaveLayout(batch, token) };
            var bytes = MessagePackSetup.serialize(data);
            Publish(entry.Path, [.. entry.Tag, .. SHA256.HashData(bytes)], bytes, token);
            Writes++;
        }
        catch (Exception error) when (Recoverable(error))
        {
            Debug.WriteLine($"Grid index unavailable for {path}. {error.Message}");
        }
    }

    // Called after the immutable result has been published. Never retain the
    // summary's rows, reread the result, or influence checkpoint publication.
    internal void IndexPublished(string path, sorterPoolSummarySet summary, CancellationToken token)
    {
        try
        {
            if (token.IsCancellationRequested) return;
            var stamp = SummaryStamp.Read(path);
            var scoring = measure is null ? null : SorterEvalMeasure.fromCompactStringOpt(measure)?.Value;
            var groups = GridIndexBatch.GroupRows(summary, token, scoring);
            var entry = GridIndexEntry.Build(summary, groups, token, layout?.Lattice, layout?.Indices);
            if (stamp == SummaryStamp.Read(path)) Save(path, stamp, entry, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (Recoverable(error))
        {
            Debug.WriteLine($"Skipping grid index for {path}. {error.Message}");
        }
    }

    // The cache is optional. Cancellation and resource exhaustion must still reach the caller.
    private static bool Recoverable(Exception error) => error is not (OperationCanceledException or OutOfMemoryException);

    private static void Publish(string path, byte[] header, byte[] payload, CancellationToken token)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(header);
                stream.Write(payload);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
