using System.IO;
using Sortopia.Evaluation.Sgd;
using Sortopia.Functions;
using Sortopia.Models.Sorting;
using Sortopia.Runs;
using Sortopia.WPF.Commands;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

public sealed record MutationStatistic(string Label, long Count, long Total, string Description)
{
    public double Fraction => Total == 0 ? 0 : (double)Count / Total;
    public string Value => Total == 0 ? "—" : $"{Count:N0}   ({Fraction:P1})";
}

public sealed class PoolAnalysisPageViewModel : ViewModelBase, IDisposable
{
    private const string SgdCutoff = "SGD cutoff", FullLength = "Full length", CustomLimit = "Custom CE limit";
    private CancellationTokenSource? active;
    private RegionMutationSource? source;
    private mutationProfiles? profiles;
    private bool successfulOnly;
    private string childCount = "", error = "", status = "";
    private string evaluationLength = SgdCutoff, customCeLimit = "";
    private bool disposed;
    private double progress;
    internal Task Pending { get; private set; } = Task.CompletedTask;
    public string Region { get; }
    public string FilePath { get; }
    public string FileName => Path.GetFileName(FilePath);
    public string ParentSummary
    {
        get
        {
            if (source is null) return "";
            var count = source.Parents.Pool.Members.Length;
            if (Profile is not { } result)
                return $"{count:N0} parents  ·  Run analysis to evaluate parents and mutants at the selected length.";
            var included = SuccessfulOnly ? result.SuccessfulParents : count;
            var label = SuccessfulOnly ? $"{included:N0} of {count:N0} parents successful" : $"{count:N0} parents  ·  {result.SuccessfulParents:N0} successful";
            return $"{label}  ·  {result.DistinctParents:N0} distinct hashes  ·  {included - result.DistinctParents:N0} extra copies";
        }
    }
    public string MutationSummary { get; private set; } = "";
    public string ScoreHint => source?.Measure is null
        ? "Scores and Beat parent are unavailable because the snapshot has no usable scoring measure."
        : "Scores use the source run’s measure at the selected evaluation length.";
    public PoolMutationRateGroup[] Rates { get; private set; } = [];
    public IReadOnlyList<string> EvaluationLengths { get; } = [SgdCutoff, FullLength, CustomLimit];
    public string EvaluationLength
    {
        get => evaluationLength;
        set
        {
            if (!EvaluationLengths.Contains(value) || !SetProperty(ref evaluationLength, value)) return;
            OnPropertyChanged(nameof(UsesCustomLimit));
            OnPropertyChanged(nameof(LengthHint));
            SettingsChanged();
        }
    }
    public bool UsesCustomLimit => EvaluationLength == CustomLimit;
    public string LengthHint => EvaluationLength switch
    {
        FullLength => "Use every CE in each network.",
        CustomLimit => "CEs after the fixed prefix, with no extra allowance.",
        _ => "Use each source pool’s cutoff plus the usual 10% allowance."
    };
    public string CustomCeLimit
    {
        get => customCeLimit;
        set { if (SetProperty(ref customCeLimit, value) && UsesCustomLimit) SettingsChanged(); }
    }
    public string ChildrenPerParent
    {
        get => childCount;
        set { if (SetProperty(ref childCount, value)) SettingsChanged(); }
    }
    public bool IsBusy => active is not null;
    public bool HasSource => source is not null;
    public bool CanEdit => HasSource && !IsBusy && !disposed;
    public string Error { get => error; private set => SetProperty(ref error, value); }
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public double Progress { get => progress; private set => SetProperty(ref progress, value); }
    public bool SuccessfulOnly
    {
        get => successfulOnly;
        set { if (SetProperty(ref successfulOnly, value)) RefreshStatistics(); }
    }
    public mutationProfile? Profile => SuccessfulOnly ? profiles?.SuccessfulOnly : profiles?.All;
    public string DuplicateScope => Profile switch
    {
        null => "Applies to duplicate statistics only.",
        { Mutants: 0 } => "No mutants passed at this evaluation length.",
        { SuccessfulParents: 0 } when SuccessfulOnly => "No parents passed. All successful mutant hashes are new.",
        var result => $"Included in duplicate statistics  ·  Parents {(SuccessfulOnly ? result.SuccessfulParents : source?.Parents.Pool.Members.Length):N0}  ·  Mutants {result.Mutants:N0}"
    };
    public bool HasProfile => Profile is not null;
    public MutationStatistic[] MutantStats { get; private set; } = [];
    public MutationStatistic[] ParentStats { get; private set; } = [];
    public ParentMutationRow[] ParentRows { get; private set; } = [];
    public RelayCommand RunCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand RestoreCommand { get; }
    public RelayCommand BackCommand { get; }

    internal PoolAnalysisPageViewModel(string region, string file, Action back)
    {
        Region = region;
        FilePath = file;
        BackCommand = new RelayCommand(back, () => !disposed);
        RunCommand = new RelayCommand(() => Pending = RunAsync(), () => CanEdit && Error.Length == 0);
        CancelCommand = new RelayCommand(() =>
        {
            active?.Cancel();
            Status = "Cancelling…";
            CancelCommand!.RaiseCanExecuteChanged();
        }, () => active is { IsCancellationRequested: false });
        RestoreCommand = new RelayCommand(() =>
        {
            foreach (var field in Rates.SelectMany(row => row.Fields)) field.Restore();
        }, () => CanEdit);
    }

    internal void Load(Func<CancellationToken, Task<RegionMutationSource>> load) => Pending = LoadAsync(load);

    private async Task LoadAsync(Func<CancellationToken, Task<RegionMutationSource>> load)
    {
        using var request = new CancellationTokenSource();
        active = request;
        Status = "Loading the snapshot and its SortableTests…";
        NotifyCommands();
        try
        {
            var loaded = await load(request.Token);
            request.Token.ThrowIfCancellationRequested();
            var parents = loaded.Parents;
            var model = parents.Pool.Members[0].Model;
            var family = model.Kind.Encoding;
            var name = family.IsMsufK ? "MSUF_K" : family.ToString().ToUpperInvariant();
            if (model.Kind.IsRanked) name += " Ranked";
            if (model.Kind.Activation.IsPathThreshold) name += model.Kind.IsRanked ? " MaxPaths" : " SimpleS MaxPaths";
            else if (!model.Kind.Activation.IsAllActive) name += " " + model.Kind.Activation;
            var settings = loaded.Settings;
            Rates = PoolMutationRateGroup.Create(model, settings, SettingsChanged);
            MutationSummary = $"{name}  ·  {SorterModel.getChannelCount(model)} channels  ·  {settings.TryFind(ParamKeys.mutatorVariantKey).Value}  ·  {settings.TryFind(ParamKeys.rngTypeKey).Value}" +
                (settings.TryFind(ParamKeys.mutationModKey) is { } mod ? $"  ·  MutationMod {mod.Value}" : "") +
                (family.IsMsuf4 ? "  ·  Weights shared by both levels" : "");
            source = loaded;
            CustomCeLimit = Math.Max(1, parents.MaxSgdCeLimit).ToString();
            ChildrenPerParent = (settings.TryFind(ParamKeys.sorterChildCountKey)?.Value ?? 1).ToString();
            foreach (var property in new[] { nameof(HasSource), nameof(Rates), nameof(ParentSummary), nameof(MutationSummary), nameof(ScoreHint) })
                OnPropertyChanged(property);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { Status = "Loading cancelled. Return to the grid to try again."; }
        catch (Exception ex) { Status = ""; Error = $"Cannot load the selected region. {ex.GetBaseException().Message}"; }
        finally { active = null; NotifyCommands(); }
    }

    private (int Count, parameterSet Settings, mutationEvaluationLength Length) ReadSettings()
    {
        if (!int.TryParse(ChildrenPerParent, out var count) || count < 1 || count > source!.Parents.MaxChildrenPerParent)
            throw new ArgumentException($"Enter a whole number of mutants per parent from 1 to {source!.Parents.MaxChildrenPerParent:N0}.");
        var settings = source.Settings;
        foreach (var row in Rates) settings = row.Apply(settings);
        var length = EvaluationLength switch
        {
            SgdCutoff => mutationEvaluationLength.SgdCutoff,
            FullLength => mutationEvaluationLength.FullLength,
            _ when int.TryParse(CustomCeLimit, out var limit) && limit > 0 => mutationEvaluationLength.NewCustomCeLimit(limit),
            _ => throw new ArgumentException("Enter a positive whole number for the custom CE limit.")
        };
        return (count, settings, length);
    }

    private void SettingsChanged()
    {
        if (source is null) return;
        ShowProfiles(null);
        Progress = 0;
        try
        {
            var total = (long)ReadSettings().Count * source.Parents.Pool.Members.Length;
            Error = "";
            Status = $"{total:N0} mutants to evaluate";
        }
        catch (ArgumentException ex) { Error = ex.Message; Status = ""; }
        RunCommand.RaiseCanExecuteChanged();
    }

    private async Task RunAsync()
    {
        var input = source!;
        using var request = new CancellationTokenSource();
        active = request;
        NotifyCommands();
        ShowProfiles(null);
        Progress = 0;
        try
        {
            var (count, settings, length) = ReadSettings();
            var parentCount = input.Parents.Pool.Members.Length;
            var total = (long)count * parentCount;
            var mutator = SgdFunctions.modelMutator(settings, input.Parents.Pool.Members[0].Model);
            var options = new ParallelOptions { CancellationToken = request.Token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };
            Status = $"Evaluating {parentCount:N0} parents and {total:N0} mutants…";
            var report = new Progress<long>(done =>
            {
                if (active != request || request.IsCancellationRequested) return;
                Progress = (double)done / (total + parentCount);
                Status = done < parentCount
                    ? $"Evaluated {done:N0} of {parentCount:N0} parents"
                    : $"Evaluated {done - parentCount:N0} of {total:N0} mutants";
            });
            var result = await Task.Run(() =>
            {
                var analysis = PoolMutationAnalysis.evaluateProfilesWithMeasure(options, input.Tests, mutator, input.Parents,
                    length, input.Measure, count, report);
                request.Token.ThrowIfCancellationRequested();
                Array.Sort(analysis.ByParent, ParentMutationRow.Compare);
                return analysis;
            }, request.Token);
            request.Token.ThrowIfCancellationRequested();
            ShowProfiles(result);
            Progress = 1;
            Status = $"Evaluated {total:N0} mutants";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { Status = "Analysis cancelled."; }
        catch (Exception ex) { Status = ""; Error = $"Cannot evaluate mutations. {ex.GetBaseException().Message}"; }
        finally { active = null; NotifyCommands(); }
    }

    private void ShowProfiles(mutationProfiles? result)
    {
        if (profiles is null && result is null) return;
        profiles = result;
        RefreshStatistics();
        OnPropertyChanged(nameof(HasProfile));
    }

    private void RefreshStatistics()
    {
        var result = Profile;
        ParentRows = profiles is null ? [] : Array.ConvertAll(profiles.ByParent, parent => new ParentMutationRow(parent, SuccessfulOnly));
        MutantStats = result is null ? [] : [
            new("Distinct hashes", result.DistinctHashes, result.Mutants, "One representative per mutant sequence hash."),
            new("Duplicate mutants", result.Duplicates, result.Mutants, "All occurrences after the first of each hash across the included mutants."),
            new("Overall success", result.Successful, profiles!.All.Mutants, "Mutants that passed all tests, as a percentage of all attempts.")];
        ParentStats = result is null ? [] : [
            new("Match own parent", result.OwnParentMatches, result.Mutants, "Includes hashes also found in other parents."),
            new("Other parent only", result.OtherParentMatches, result.Mutants, "Matches a different parent. Matches to the mutant’s own parent are counted above."),
            new("Novel mutants", result.NovelMutants, result.Mutants, "No included parent has the mutant's hash.")];
        OnPropertyChanged(nameof(Profile));
        OnPropertyChanged(nameof(DuplicateScope));
        OnPropertyChanged(nameof(ParentSummary));
        OnPropertyChanged(nameof(MutantStats));
        OnPropertyChanged(nameof(ParentStats));
        OnPropertyChanged(nameof(ParentRows));
    }

    private void NotifyCommands()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanEdit));
        RunCommand.RaiseCanExecuteChanged();
        RestoreCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
    }

    public void Dispose()
    {
        disposed = true;
        active?.Cancel();
        source = null;
    }
}
