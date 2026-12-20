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
internal sealed class GridHistoryIndex(string? localFolder, string? measure,
    Func<string, CancellationToken, byte[]> readChecksum, string? portableFolder = null)
{
    private const int DigestSize = SHA256.HashSizeInBytes;
    internal static string? DefaultFolder => AppContext.GetData("Sortopia.GridHistoryFolder") as string
        ?? (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify)
            is { Length: > 0 } root ? Path.Combine(root, "Sortopia", "GridHistory") : null);

    private sealed record Layout(string Directory, byte[] Id, FSharpOption<sorterPoolLattice>? Lattice, IReadOnlyDictionary<Guid, int> Indices);
    // Promotion reads from one folder and writes to another. Keep the shared
    // layout on both sides so it is only decoded and encoded once per run.
    private Layout? loadedLayout;
    private Layout? savedLayout;
    internal int Hits { get; private set; }
    internal int Writes { get; private set; }

    private static byte[] Hash(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));
    private sealed record Entry(string Directory, string Id, byte[] Tag)
    {
        internal string FileName => Path.Combine(Directory, Id + ".idx");
    }

    // Preserve the path and timestamp keys of the original per-user cache.
    private Entry LocalEntry(string path, SummaryStamp stamp)
    {
        var id = Convert.ToHexString(Hash($"v1\0{Path.GetFullPath(path)}\0{measure}"));
        var tag = Hash(FormattableString.Invariant($"{id}:{stamp.Length}:{stamp.Modified.Ticks}:{stamp.Created.Ticks}"));
        return new(Path.Combine(localFolder!, "v1"), id, tag);
    }

    // A result's GUID filename and envelope digest survive a copy to another
    // volume. The evaluation measure affects recovery of scores in older runs.
    private Entry PortableEntry(string path, SummaryStamp stamp, CancellationToken token)
    {
        var root = portableFolder ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "GridHistory");
        var directory = Path.Combine(root, "v2");
        RejectLink(root);
        RejectLink(directory);
        var id = Convert.ToHexString(Hash($"v2\0{Path.GetFileName(path).ToUpperInvariant()}\0{measure}"));
        var checksum = readChecksum(path, token);
        var tag = Hash(FormattableString.Invariant($"{id}:{stamp.Length}:{Convert.ToHexString(checksum)}"));
        return new(directory, id, tag);
    }

    private static void RejectLink(string path)
    {
        var attributes = new FileInfo(path).Attributes;
        if (attributes != (FileAttributes)(-1) && attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Linked grid index files and directories are not supported.");
    }

    private static string LayoutPath(string directory, byte[] id)
    {
        if (id.Length != DigestSize) throw new InvalidDataException("Invalid layout key.");
        return Path.Combine(directory, Convert.ToHexString(id) + ".layout");
    }

    private Layout ReadLayout(string directory, byte[] id)
    {
        if (loadedLayout?.Directory == directory && id.AsSpan().SequenceEqual(loadedLayout.Id)) return loadedLayout;
        var path = LayoutPath(directory, id);
        RejectLink(path);
        var bytes = File.ReadAllBytes(path);
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(id)) throw new InvalidDataException("Damaged grid layout.");
        var data = MessagePackSetup.deserialize<GridIndexLayout>(bytes);
        var lattice = data.Lattice is null ? null : FSharpOption<sorterPoolLattice>.Some(SorterPoolLatticeDto.toDomain(data.Lattice));
        return loadedLayout = new(directory, id, lattice, data.Indices.ToDictionary());
    }

    private byte[] SaveLayout(string directory, GridIndexEntry batch, CancellationToken token)
    {
        if (savedLayout?.Directory == directory && ReferenceEquals(batch.Lattice, savedLayout.Lattice)
            && ReferenceEquals(batch.Indices, savedLayout.Indices)) return savedLayout.Id;
        var bytes = MessagePackSetup.serialize(new GridIndexLayout(
            batch.Lattice is null ? null : SorterPoolLatticeDto.fromDomain(batch.Lattice.Value),
            batch.Indices.OrderBy(pair => pair.Value).ThenBy(pair => pair.Key).ToArray()));
        var id = SHA256.HashData(bytes);
        var path = LayoutPath(directory, id);
        RejectLink(path);
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
            Publish(path, [], bytes, token);
        savedLayout = new(directory, id, batch.Lattice, batch.Indices);
        return id;
    }

    internal GridIndexEntry? TryRead(string path, SummaryStamp stamp, CancellationToken token)
    {
        try
        {
            var entry = PortableEntry(path, stamp, token);
            // A changed digest must never fall back to stale timestamp-only data.
            if (File.Exists(entry.FileName)) return Read(entry, token);
        }
        catch (Exception error) when (Recoverable(error))
        {
            Debug.WriteLine($"Grid index unavailable for {path}. {error.Message}");
        }
        if (localFolder is null) return null;
        var local = Read(LocalEntry(path, stamp), token);
        // Promote a valid local entry on first open, without decoding its rows.
        if (local is not null) TrySave(path, stamp, local, true, token);
        return local;
    }

    private GridIndexEntry? Read(Entry entry, CancellationToken token)
    {
        try
        {
            if (!File.Exists(entry.FileName)) return null;
            RejectLink(entry.FileName);
            using var file = new FileStream(entry.FileName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            Span<byte> header = stackalloc byte[2 * DigestSize];
            file.ReadExactly(header);
            if (!header[..DigestSize].SequenceEqual(entry.Tag)) return null;
            var bytes = new byte[checked((int)(file.Length - header.Length))];
            file.ReadExactly(bytes);
            if (!header[DigestSize..].SequenceEqual(SHA256.HashData(bytes))) return null;
            token.ThrowIfCancellationRequested();
            var batch = MessagePackSetup.deserialize<GridIndexBatch>(bytes);
            var shared = ReadLayout(entry.Directory, batch.LayoutId);
            if (batch.Frames.Length == 0 || batch.EstimatedBytes <= 0 ||
                batch.Frames.Any(frame => frame.Ranges.Length != LatticeMetric.All.Count))
                throw new InvalidDataException("Invalid grid batch.");
            Hits++;
            return new(batch, shared.Lattice, shared.Indices);
        }
        catch (Exception error) when (Recoverable(error))
        {
            Debug.WriteLine($"Rebuilding grid index for {entry.FileName}. {error.Message}");
            return null;
        }
    }

    internal void Save(string path, SummaryStamp stamp, GridIndexEntry batch, CancellationToken token)
    {
        if (TrySave(path, stamp, batch, true, token)) return;
        if (localFolder is not null) TrySave(path, stamp, batch, false, token);
    }

    private bool TrySave(string path, SummaryStamp stamp, GridIndexEntry batch, bool portable, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var entry = portable ? PortableEntry(path, stamp, token) : LocalEntry(path, stamp);
            if (stamp != SummaryStamp.Read(path)) return false;
            Directory.CreateDirectory(entry.Directory);
            RejectLink(entry.FileName);
            var data = batch.Batch with { LayoutId = SaveLayout(entry.Directory, batch, token) };
            var bytes = MessagePackSetup.serialize(data);
            Publish(entry.FileName, [.. entry.Tag, .. SHA256.HashData(bytes)], bytes, token);
            Writes++;
            return true;
        }
        catch (Exception error) when (Recoverable(error))
        {
            Debug.WriteLine($"Grid index unavailable for {path}. {error.Message}");
            return false;
        }
    }

    // Called after the immutable result has been published. Never retain the
    // summary's rows, decode the payload again, or influence checkpoint publication.
    internal void IndexPublished(string path, sorterPoolSummarySet summary, CancellationToken token)
    {
        try
        {
            if (token.IsCancellationRequested) return;
            var stamp = SummaryStamp.Read(path);
            var scoring = measure is null ? null : SorterEvalMeasure.fromCompactStringOpt(measure)?.Value;
            var groups = GridIndexBatch.GroupRows(summary, token, scoring);
            var entry = GridIndexEntry.Build(summary, groups, token, savedLayout?.Lattice, savedLayout?.Indices);
            Save(path, stamp, entry, token);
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
