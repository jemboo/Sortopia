using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Sortopia.WPF.Settings;

// Keep a setup key distinct from a results parameter with the same name, and
// from the same key on a different input, even when the table labels change.
internal readonly record struct ExecutionColumnId(string Group, string Name, string? Input = null, string? Label = null)
{
    internal static ExecutionColumnId File(string name) => new("File", name);
    internal static ExecutionColumnId Parameter(string name) => new("Parameter", name);
}

/// Shared by the execution table and file inspector. New columns start visible.
public sealed class ExecutionColumnSettings
{
    private readonly string? path;
    private readonly HashSet<ExecutionColumnId> hidden = [];
    internal event Action? Changed;

    public ExecutionColumnSettings(string? path = null)
    {
        this.path = path;
        if (path is null || !File.Exists(path)) return;
        try
        {
            hidden.UnionWith(JsonSerializer.Deserialize<ExecutionColumnId[]>(File.ReadAllText(path)) ?? []);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning($"Cannot read execution column preferences: {e.Message}");
        }
    }

    internal static ExecutionColumnSettings Local() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sortopia", "execution-columns.json"));

    internal bool IsVisible(ExecutionColumnId column) => !hidden.Contains(column);

    internal void SetVisible(IEnumerable<ExecutionColumnId> columns, bool visible)
    {
        var changed = false;
        foreach (var column in columns)
            changed |= visible ? hidden.Remove(column) : hidden.Add(column);
        if (!changed) return;
        Changed?.Invoke();
        if (path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(pending, JsonSerializer.Serialize(hidden));
                File.Move(pending, path, overwrite: true);
            }
            finally { if (File.Exists(pending)) File.Delete(pending); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Cannot save execution column preferences: {e.Message}");
        }
    }
}
