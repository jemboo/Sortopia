namespace Sortopia.WPF.ViewModels.Pages.Workspace;

public sealed partial class WorkspaceConfigurationViewModel
{
    public bool HasToroidalModeControls => Requirements(false)?.Any(key => key.Name == "ToroidalMode") == true;
    public string ToroidalModeControlsHint => "ToroidalMode contains the selected case and its settings. Choose Standard, Scan, or Diffuse, then edit the fields inside that value. Other case drafts are retained when switching modes.";
    public string ToroidalModeSpansHint => "Each ToroidalMode span entry is a complete configuration with its own case settings. Add entries to vary a case setting or compare modes. Other parameter spans retain their Cartesian combinations.";
    private int ParameterEditorOrder(bool setup, string key) => !setup && HasToroidalModeControls && key == "ToroidalMode" ? -1 : 0;
}
