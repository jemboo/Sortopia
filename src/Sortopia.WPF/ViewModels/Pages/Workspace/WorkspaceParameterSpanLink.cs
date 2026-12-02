using Sortopia.WPF.Commands;

namespace Sortopia.WPF.ViewModels.Pages.Workspace;

public sealed class WorkspaceParameterSpanLink : ViewModelBase
{
    private readonly WorkspaceConfigurationViewModel owner;
    private readonly WorkspaceParameterSpan span;
    private readonly bool setup;

    internal WorkspaceParameterSpanLink(WorkspaceConfigurationViewModel owner, WorkspaceParameterSpan span, bool setup)
    {
        this.owner = owner; this.span = span; this.setup = setup;
        ToggleCommand = new(() => owner.ToggleSpanLink(setup, span), () => owner.SpanLinkUnavailableReason(setup, span).Length == 0);
    }

    public bool IsLinked => owner.LinkedParameterKeys.Contains(span.Key, StringComparer.Ordinal);
    public string OtherPhase => setup ? "Results" : "Setup";
    public string Status => IsLinked ? $"Linked to {OtherPhase}" : "Independent";
    public string ActionLabel => IsLinked ? "Unlink" : $"Link to {OtherPhase}";
    public string ActionName => $"{ActionLabel}: {span.Key}";
    public string Hint => owner.SpanLinkUnavailableReason(setup, span) is { Length: > 0 } reason ? reason
        : IsLinked ? "Edits in either phase update both spans. Unlink keeps the current values."
        : $"Linking replaces the {OtherPhase} span with these values.";
    public RelayCommand ToggleCommand { get; }

    internal void Refresh()
    {
        OnPropertyChanged("");
        ToggleCommand.RaiseCanExecuteChanged();
    }
}
