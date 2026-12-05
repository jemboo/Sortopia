using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Sortopia.WPF.Settings;

public sealed record SnapshotViewerLayout(double OverviewHeight, double MemberWidthFraction, double NetworkZoom = 0.75,
    int SelectedPoolIndex = 0, int SelectedTab = 0, Guid? SelectedMemberId = null, Guid? SelectedAncestorId = null,
    bool IncludeEarlierSnapshots = false, int DisplayMode = 0, int? SelectedMemberPoolIndex = null)
{
    public static SnapshotViewerLayout Default => new(280, 0.5);

    internal bool IsValid => double.IsFinite(OverviewHeight) && OverviewHeight >= 180
        && double.IsFinite(MemberWidthFraction) && MemberWidthFraction > 0 && MemberWidthFraction < 1
        && double.IsFinite(NetworkZoom) && NetworkZoom >= 0.25 && NetworkZoom <= 1.5
        && SelectedPoolIndex >= -1 && SelectedTab is 0 or 1 && DisplayMode is >= 0 and <= 3
        && (SelectedMemberPoolIndex is null or >= 0);
}

/// <summary>Machine-local snapshot viewer preferences, shared across files and viewer instances.</summary>
public sealed class SnapshotViewerSettings(string? filePath = null)
{
    private readonly string path = filePath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sortopia", "snapshot-viewer.json");

    public SnapshotViewerLayout Load()
    {
        try
        {
            var layout = JsonSerializer.Deserialize<SnapshotViewerLayout>(File.ReadAllText(path));
            return layout is { IsValid: true } ? layout : SnapshotViewerLayout.Default;
        }
        catch (FileNotFoundException) { return SnapshotViewerLayout.Default; }
        catch (DirectoryNotFoundException) { return SnapshotViewerLayout.Default; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning($"Could not load snapshot viewer layout: {error.Message}");
            return SnapshotViewerLayout.Default;
        }
    }

    public void Save(SnapshotViewerLayout layout)
    {
        if (!layout.IsValid) throw new ArgumentOutOfRangeException(nameof(layout));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(staging, JsonSerializer.Serialize(layout));
            File.Move(staging, path, overwrite: true);
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
    }
}
