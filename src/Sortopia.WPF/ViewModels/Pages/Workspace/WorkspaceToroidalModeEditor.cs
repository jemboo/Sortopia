using Sortopia.Evaluation.Sgd;
using Sortopia.Runs;

namespace Sortopia.WPF.ViewModels.Pages.Workspace;

// These controls edit the original bindings/spans. Grouping and visibility must
// never rebuild parameter sets or discard inactive saved values.
internal static class WorkspaceToroidalModeEditor
{
    internal static string CaseLabel(string key) => ToroidalModeParameters.caseForKey(key) is { Value: var mode }
        ? $"{ToroidalModeKind.toString(mode)} settings" : "";

    internal static int Order(string key) => key == "ToroidalMode" ? 0
        : key == "MigrationInterval" ? 1 : key == "MigrationCount" ? 2
        : key == "DwellTime" ? 3 : key == "GridDiffusionSeed" ? 4 : 5;
}

public sealed partial class WorkspaceConfigurationViewModel
{
    public bool HasToroidalModeControls => Requirements(false)?.Any(key => key.Name == "ToroidalMode") == true;
    public string ToroidalModeControlsHint => "Choose ToroidalMode, then configure its case settings. Standard uses migration interval and count; Scan uses dwell time; Diffuse uses the grid diffusion seed. RngType is shared with mutation.";
    public string ToroidalModeSpansHint => "Each mode and case setting can have a span. Multiple spans keep their existing Cartesian combinations; each case uses only its own settings. Values for other cases are retained.";
    private int ParameterEditorOrder(bool setup, string key) => !setup && HasToroidalModeControls ? WorkspaceToroidalModeEditor.Order(key) : 0;
}
