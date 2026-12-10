using System.Globalization;
using System.Text.Json;
using Sortopia.Core;
using Sortopia.Evaluation;
using Sortopia.Evaluation.Sgd;
using Sortopia.Runs;

namespace Sortopia.WPF.ViewModels.Pages.Workspace;

public sealed class WorkspaceInitialSorterSelection : ViewModelBase
{
    private readonly WorkspaceTypedValue owner;
    private bool refreshing;
    private string? lastText;
    private string? mode;
    private string rng = "SplitMix64";
    private string seed = "0";
    private bool distinct;
    private string aggregation = "Mean";
    private sealed record Draft(string? Mode, string? Rng, string? Seed, string? Measure, bool Distinct, string? Aggregation = null);

    internal WorkspaceInitialSorterSelection(WorkspaceTypedValue owner)
    {
        this.owner = owner;
        MeasureValue = new(SorterEvalMeasure.toCompactString(SorterEvalMeasure.stageBiasedFilterUnsorted),
            () => parameterValueType.Text, key: () => "SorterEvalMeasure", canEdit: () => owner.CanEdit);
        MeasureValue.Changed += () => { if (!refreshing) Save(); };
        Refresh();
    }

    public string[] Modes => owner.IsPoolSelection ? ["Random", "Best"] : ["Random", "Best", "InOrder"];
    public string[] RngChoices { get; } = ["SplitMix64", "LCG", "Net"];
    public bool CanEdit => owner.CanEdit;
    public string? Mode { get => mode; set { if (CanEdit && value is not null && Modes.Contains(value) && SetProperty(ref mode, value)) Save(); } }
    public string Rng { get => rng; set { if (CanEdit && RngChoices.Contains(value) && SetProperty(ref rng, value)) Save(); } }
    public string Seed { get => seed; set { if (CanEdit && SetProperty(ref seed, value)) Save(); } }
    public bool DistinctSorterHashes { get => distinct; set { if (CanEdit && SetProperty(ref distinct, value)) Save(); } }
    public bool IsRandom => Mode == "Random";
    public bool IsBest => Mode == "Best";
    public bool IsModelBest => IsBest && !owner.IsPoolSelection;
    public bool IsPoolBest => IsBest && owner.IsPoolSelection;
    public string[] Aggregations { get; } = ["Mean", "BestMember"];
    public string Aggregation { get => aggregation; set { if (CanEdit && Aggregations.Contains(value) && SetProperty(ref aggregation, value)) Save(); } }
    public WorkspaceTypedValue MeasureValue { get; }
    public bool ShowSavedText => Mode is null && owner.Text.Length > 0;
    public string SavedText { get => owner.Text; set => owner.Text = value; }
    public string Error => IsRandom
        ? !RngChoices.Contains(Rng) ? "Choose a random number generator."
            : !int.TryParse(Seed, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < 0
                ? "Seed must be a whole number from 0 to 2147483647." : ""
        : IsPoolBest && !Aggregations.Contains(Aggregation) ? "Choose Mean or BestMember aggregation."
        : IsBest ? MeasureValue.Error : Mode == "InOrder" && !owner.IsPoolSelection ? "" : $"Choose {string.Join(", ", Modes)}.";

    private void Save()
    {
        if (refreshing || !CanEdit) return;
        lastText = Error.Length == 0
            ? owner.IsPoolSelection ? InitialPoolSelection.toString(IsRandom
                ? initialPoolSelection.NewRandom(RngType.fromString(Rng), int.Parse(Seed, CultureInfo.InvariantCulture))
                : initialPoolSelection.NewBest(SorterEvalMeasure.fromCompactString(MeasureValue.Text), Aggregation == "Mean" ? poolScoreAggregation.Mean : poolScoreAggregation.BestMember))
            : InitialSorterSelection.toString(Mode == "InOrder" ? initialSorterSelection.InOrder : IsRandom
                ? initialSorterSelection.NewRandom(RngType.fromString(Rng), int.Parse(Seed, CultureInfo.InvariantCulture))
                : initialSorterSelection.NewBest(SorterEvalMeasure.fromCompactString(MeasureValue.Text), DistinctSorterHashes))
            : JsonSerializer.Serialize(new Draft(Mode, IsRandom ? Rng : null, IsRandom ? Seed : null, IsBest ? MeasureValue.Text : null, IsModelBest && DistinctSorterHashes, IsPoolBest ? Aggregation : null));
        owner.Text = lastText;
        OnPropertyChanged("");
    }

    internal void Refresh()
    {
        if (!owner.IsInitialSelection || lastText == owner.Text) return;
        refreshing = true;
        try
        {
            lastText = owner.Text;
            switch (owner.IsPoolSelection ? (object?)InitialPoolSelection.tryParse(lastText)?.Value : InitialSorterSelection.tryParse(lastText)?.Value)
            {
                case initialSorterSelection value when value.IsInOrder:
                    mode = "InOrder";
                    break;
                case initialSorterSelection.Random value:
                    mode = "Random"; rng = RngType.toString(value.RngType); seed = value.Seed.ToString(CultureInfo.InvariantCulture);
                    break;
                case initialSorterSelection.Best value:
                    mode = "Best"; distinct = value.DistinctSorterHashes; MeasureValue.LoadText(SorterEvalMeasure.toCompactString(value.EvalMeasure));
                    break;
                case initialPoolSelection.Random value:
                    mode = "Random"; rng = RngType.toString(value.RngType); seed = value.Seed.ToString(CultureInfo.InvariantCulture);
                    break;
                case initialPoolSelection.Best value:
                    mode = "Best"; aggregation = value.Aggregation.ToString(); MeasureValue.LoadText(SorterEvalMeasure.toCompactString(value.EvalMeasure));
                    break;
                default:
                    mode = null;
                    try
                    {
                        if (JsonSerializer.Deserialize<Draft>(lastText) is { } draft)
                        {
                            if (draft is { Mode: "Random", Rng: not null, Seed: not null })
                            { mode = draft.Mode; rng = draft.Rng; seed = draft.Seed; }
                            else if (draft is { Mode: "Best", Measure: not null })
                            { mode = draft.Mode; distinct = draft.Distinct; aggregation = draft.Aggregation ?? "Mean"; MeasureValue.LoadText(draft.Measure); }
                        }
                    }
                    catch (JsonException) { /* Preserve unknown saved text for explicit repair. */ }
                    break;
            }
        }
        finally { refreshing = false; }
        OnPropertyChanged("");
    }
}
