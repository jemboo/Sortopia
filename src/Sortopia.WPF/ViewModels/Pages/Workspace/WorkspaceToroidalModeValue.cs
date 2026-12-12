using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sortopia.Evaluation.Sgd;

namespace Sortopia.WPF.ViewModels.Pages.Workspace;

public sealed class WorkspaceToroidalModeValue : ViewModelBase
{
    private readonly WorkspaceTypedValue owner;
    private bool refreshing;
    private string? lastText, mode;
    private string migrationInterval = "10", migrationCount = "1", dwellTime = "10", gridDiffusionSeed = "0";
    private sealed record Fields(string? MigrationInterval = null, string? MigrationCount = null, string? DwellTime = null, string? GridDiffusionSeed = null);
    private sealed record Draft(string? Mode, Fields? Settings, Dictionary<string, Fields>? Drafts);
    private static readonly JsonSerializerOptions JsonOptions = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    internal WorkspaceToroidalModeValue(WorkspaceTypedValue owner) { this.owner = owner; Refresh(); }
    public string[] Modes { get; } = ["Standard", "Scan", "Diffuse"];
    public bool CanEdit => owner.CanEdit;
    public bool CanEditMigrationCount => CanEdit && Number(MigrationInterval, 1);
    public string? Mode { get => mode; set { if (CanEdit && value is not null && Modes.Contains(value) && SetProperty(ref mode, value)) Save(); } }
    public string MigrationInterval { get => migrationInterval; set { if (CanEdit && SetProperty(ref migrationInterval, value)) Save(); } }
    public string MigrationCount { get => migrationCount; set { if (CanEditMigrationCount && SetProperty(ref migrationCount, value)) Save(); } }
    public string DwellTime { get => dwellTime; set { if (CanEdit && SetProperty(ref dwellTime, value)) Save(); } }
    public string GridDiffusionSeed { get => gridDiffusionSeed; set { if (CanEdit && SetProperty(ref gridDiffusionSeed, value)) Save(); } }
    public bool IsStandard => Mode == "Standard";
    public bool IsScan => Mode == "Scan";
    public bool IsDiffuse => Mode == "Diffuse";
    public bool ShowSavedText => Mode is null && owner.Text.Length > 0;
    public string SavedText { get => owner.Text; set => owner.Text = value; }
    private static bool Number(string text, int minimum) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= minimum;
    public string Error => IsStandard ? !Number(MigrationInterval, 0) ? "Migration interval must be a nonnegative whole number."
            : !Number(MigrationCount, 0) ? "Migration count must be a nonnegative whole number." : ""
        : IsScan ? Number(DwellTime, 1) ? "" : "Dwell time must be a positive whole number."
        : IsDiffuse ? Number(GridDiffusionSeed, 0) ? "" : "Grid diffusion seed must be a nonnegative whole number."
        : "Choose Standard, Scan, or Diffuse.";

    private Fields FieldsFor(string kind) => kind switch {
        "Standard" => new(MigrationInterval: MigrationInterval, MigrationCount: MigrationCount),
        "Scan" => new(DwellTime: DwellTime),
        _ => new(GridDiffusionSeed: GridDiffusionSeed)
    };
    private void Save()
    {
        if (refreshing || !CanEdit || Mode is null) return;
        // Retain every case's draft inside this one parameter. Only the selected
        // Settings are parsed into the execution DU and used for run identity.
        lastText = JsonSerializer.Serialize(new Draft(Mode, FieldsFor(Mode), Modes.ToDictionary(kind => kind, FieldsFor)), JsonOptions);
        owner.Text = lastText;
        OnPropertyChanged("");
    }
    private void Apply(string kind, Fields fields)
    {
        if (kind == "Standard") { migrationInterval = fields.MigrationInterval ?? migrationInterval; migrationCount = fields.MigrationCount ?? migrationCount; }
        else if (kind == "Scan") dwellTime = fields.DwellTime ?? dwellTime;
        else if (kind == "Diffuse") gridDiffusionSeed = fields.GridDiffusionSeed ?? gridDiffusionSeed;
    }
    internal void Refresh()
    {
        if (!owner.IsToroidalMode || lastText == owner.Text) return;
        refreshing = true;
        try
        {
            lastText = owner.Text;
            mode = null;
            try
            {
                if (JsonSerializer.Deserialize<Draft>(lastText) is { Mode: not null, Settings: not null } draft && Modes.Contains(draft.Mode))
                {
                    if (draft.Drafts is not null) foreach (var saved in draft.Drafts) if (saved.Value is not null) Apply(saved.Key, saved.Value);
                    mode = draft.Mode; Apply(mode, draft.Settings);
                }
            }
            catch (JsonException) { /* Compact values and unknown drafts are handled below. */ }
            if (mode is null)
                switch (ToroidalMode.tryParse(lastText)?.Value)
                {
                    case toroidalMode.Standard value:
                        mode = "Standard"; migrationInterval = value.Item.Interval.ToString(CultureInfo.InvariantCulture); migrationCount = value.Item.Count.ToString(CultureInfo.InvariantCulture); break;
                    case toroidalMode.Scan value:
                        mode = "Scan"; dwellTime = value.Item.DwellTime.ToString(CultureInfo.InvariantCulture); break;
                    case toroidalMode.Diffuse value:
                        mode = "Diffuse"; gridDiffusionSeed = value.gridDiffusionSeed.ToString(CultureInfo.InvariantCulture); break;
                }
        }
        finally { refreshing = false; }
        OnPropertyChanged("");
    }
}
