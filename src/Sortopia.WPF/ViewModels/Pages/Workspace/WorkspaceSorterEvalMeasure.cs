using System.Globalization;
using System.Text.Json;
using Sortopia.Evaluation;
using Tags = Sortopia.Evaluation.sorterEvalMeasure.Tags;

namespace Sortopia.WPF.ViewModels.Pages.Workspace;

public sealed record WorkspaceMeasureChoice(int Tag, string Label);

public sealed class WorkspaceSorterEvalMeasure : ViewModelBase
{
    private readonly WorkspaceTypedValue owner;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly ceStMeasure ComparatorStage = ceStMeasure.stageBiasedFilterUnsorted();
    private static readonly ceStUcMeasure WithUnsorted = ceStUcMeasure.stageBiased();
    private sealed record Fields(int? Kind, bool SortedOnly, bool SymmetricOnly, string Stage, string Crossing, string Unsorted);
    private static readonly Fields Empty = new(null, false, false, Number(ComparatorStage.StageWeight),
        Number(ComparatorStage.StageCrossingWeight), Number(WithUnsorted.UnsortedWeight));
    private Fields fields = Empty;
    private string? lastText;

    private static readonly WorkspaceMeasureChoice[] MeasureKinds =
    [
        new(Tags.CeLength, "Comparator count"),
        new(Tags.StageLength, "Stage count"),
        new(Tags.UnsortedCount, "Unsorted count"),
        new(Tags.CeSt, "Comparators + stages"),
        new(Tags.CeStUc, "Comparators + stages + unsorted count")
    ];
    public IReadOnlyList<WorkspaceMeasureChoice> Choices => MeasureKinds;

    internal WorkspaceSorterEvalMeasure(WorkspaceTypedValue owner)
    {
        this.owner = owner;
        Refresh();
    }

    public int? Kind
    {
        get => fields.Kind;
        set { if (value.HasValue && Choices.Any(choice => choice.Tag == value)) Edit(fields with { Kind = value }); }
    }
    public bool HasKind => Kind.HasValue;
    public bool CanFilterUnsorted => Kind is Tags.CeLength or Tags.StageLength or Tags.CeSt;
    public bool HasStageWeight => Kind is Tags.CeSt or Tags.CeStUc;
    public bool HasCrossingWeight => Kind == Tags.CeSt;
    public bool HasUnsortedWeight => Kind == Tags.CeStUc;
    public bool ShowSavedText => !HasKind && owner.Text.Length > 0;
    public bool SortedOnly { get => fields.SortedOnly; set => Edit(fields with { SortedOnly = value }); }
    public bool SymmetricOnly { get => fields.SymmetricOnly; set => Edit(fields with { SymmetricOnly = value }); }
    public string StageWeight { get => fields.Stage; set => Edit(fields with { Stage = value }); }
    public string CrossingWeight { get => fields.Crossing; set => Edit(fields with { Crossing = value }); }
    public string UnsortedWeight { get => fields.Unsorted; set => Edit(fields with { Unsorted = value }); }

    public string Error => !HasKind ? "Choose a scoring measure."
        : HasStageWeight && !TryWeight(StageWeight, out _) ? "Enter a finite number for the stage weight."
        : HasCrossingWeight && !TryWeight(CrossingWeight, out _) ? "Enter a finite number for the stage crossing weight."
        : HasUnsortedWeight && !TryWeight(UnsortedWeight, out _) ? "Enter a finite number for the unsorted count weight."
        : "";

    private static bool TryWeight(string text, out double number) =>
        double.TryParse(text, NumberStyles.Float, Invariant, out number) && double.IsFinite(number);
    private static string Number(double value) => value.ToString("R", Invariant);

    private void Edit(Fields updated)
    {
        if (!owner.IsMeasure || !owner.CanEdit || updated.Kind is null || updated == fields) return;
        fields = updated;
        // An unfinished numeric entry is still a workspace draft. Keep the exact
        // field text across saves without passing a stale valid score to execution.
        lastText = Error.Length == 0 ? SorterEvalMeasure.toCompactString(ToMeasure()) : JsonSerializer.Serialize(fields);
        owner.Text = lastText;
        OnPropertyChanged("");
    }

    private sorterEvalMeasure ToMeasure() => Kind switch
    {
        Tags.CeLength => sorterEvalMeasure.NewCeLength(ceLengthMeasure.create(SortedOnly, SymmetricOnly)),
        Tags.StageLength => sorterEvalMeasure.NewStageLength(stageLengthMeasure.create(SortedOnly, SymmetricOnly)),
        Tags.UnsortedCount => sorterEvalMeasure.NewUnsortedCount(unsortedCountMeasure.create(SymmetricOnly)),
        Tags.CeSt => sorterEvalMeasure.NewCeSt(ceStMeasure.create(new ceStMeasureArgs(
            double.Parse(StageWeight, Invariant), SortedOnly, SymmetricOnly, double.Parse(CrossingWeight, Invariant)))),
        Tags.CeStUc => sorterEvalMeasure.NewCeStUc(ceStUcMeasure.create(new ceStUcMeasureArgs(
            double.Parse(StageWeight, Invariant), double.Parse(UnsortedWeight, Invariant), SymmetricOnly))),
        _ => throw new InvalidOperationException("Choose a scoring measure.")
    };

    internal void Refresh()
    {
        if (!owner.IsMeasure || lastText == owner.Text) return;
        lastText = owner.Text;
        var measure = SorterEvalMeasure.fromCompactStringOpt(lastText)?.Value;
        fields = measure is null ? ReadDraft(lastText) : Empty with
        {
            Kind = measure.Tag,
            SortedOnly = SorterEvalFunctions.getFilterUnsortedFlag(measure),
            SymmetricOnly = SorterEvalFunctions.getFilterReflectionSymmetricFlag(measure)
        };
        fields = measure switch
        {
            sorterEvalMeasure.CeSt m => fields with { Stage = Number(m.Item.StageWeight), Crossing = Number(m.Item.StageCrossingWeight) },
            sorterEvalMeasure.CeStUc m => fields with { Stage = Number(m.Item.StageWeight), Unsorted = Number(m.Item.UnsortedWeight) },
            _ => fields
        };
        OnPropertyChanged("");
    }

    private static Fields ReadDraft(string text)
    {
        if (text.StartsWith('{'))
        {
            try
            {
                if (JsonSerializer.Deserialize<Fields>(text) is { Kind: Tags.CeSt or Tags.CeStUc, Stage: not null,
                    Crossing: not null, Unsorted: not null } draft &&
                    (!TryWeight(draft.Stage, out _) || !TryWeight(draft.Kind == Tags.CeSt ? draft.Crossing : draft.Unsorted, out _)))
                    return draft;
            }
            catch (JsonException) { /* Keep unrecognized saved text available for repair. */ }
        }
        return Empty;
    }
}
