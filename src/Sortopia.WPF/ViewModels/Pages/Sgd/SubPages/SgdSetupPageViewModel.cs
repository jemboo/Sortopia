using System.Globalization;
using System.Runtime.Intrinsics.X86;
using Sortopia.Models.Sorting;
using Sortopia.Models.Sorting.Simple;
using Sortopia.Sorting.Networks;
using Sortopia.WPF.Commands;
using Sortopia.WPF.ViewModels.Shared.Controls;

namespace Sortopia.WPF.ViewModels.Pages.Sgd.SubPages;

public enum SgdActivationMode { MaxPaths, Probability }

public sealed class SgdSetupPageViewModel : ViewModelBase
{
    private readonly SgdOperation operation;
    private bool useAvx512 = Avx512F.IsSupported;
    private SgdActivationMode activationMode;
    private string minPathCountText;
    private string probabilityText = "0.5";

    internal SgdSetupPageViewModel(SgdOperation operation, Action continueToSampling, bool simpleS)
    {
        this.operation = operation;
        IsSimpleS = simpleS;
        MaxPathCount = Stage.getMaxPairPathCount(Generator.ChannelCount);
        minPathCountText = MaxPathCount.ToString(CultureInfo.InvariantCulture);
        ContinueCommand = new RelayCommand(continueToSampling, () => CanEdit && IsValid);
        operation.Changed += NotifyState;
        Generator.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(Generator.ChannelCount))
            {
                operation.Stop();
                var useMaximum = Minimum == MaxPathCount;
                MaxPathCount = Stage.getMaxPairPathCount(Generator.ChannelCount);
                OnPropertyChanged(nameof(MaxPathCount));
                if (useMaximum) MinPathCountText = MaxPathCount.ToString(CultureInfo.InvariantCulture);
                else NotifyActivation();
                Generator.SetTestWidth(Generator.ChannelCount);
            }
            if (change.PropertyName is nameof(Generator.SetupError) or nameof(Generator.TestInputError))
            {
                OnPropertyChanged(nameof(IsValid));
                OnPropertyChanged(nameof(PlannedInputs));
                OnPropertyChanged(nameof(PlannedCoverage));
                ContinueCommand.RaiseCanExecuteChanged();
            }
        };
    }

    public NetworkGeneratorSettings Generator { get; } = new(configureSimpleGenerator: true);
    public RelayCommand ContinueCommand { get; }
    public bool CanEdit => operation.IsIdle;
    public bool IsValid => Generator.SetupError.Length == 0 && Generator.TestInputError.Length == 0 && ActivationError.Length == 0;
    public bool IsSimpleS { get; }
    public SgdActivationMode[] ActivationModes { get; } = Enum.GetValues<SgdActivationMode>();
    public SgdActivationMode ActivationMode
    {
        get => activationMode;
        set
        {
            if (!SetProperty(ref activationMode, value)) return;
            OnPropertyChanged(nameof(UsesPaths));
            OnPropertyChanged(nameof(UsesProbability));
            NotifyActivation();
        }
    }
    public bool UsesPaths => IsSimpleS && ActivationMode == SgdActivationMode.MaxPaths;
    public bool UsesProbability => IsSimpleS && ActivationMode == SgdActivationMode.Probability;
    public int MaxPathCount { get; private set; }
    public string MinPathCountText
    {
        get => minPathCountText;
        set { if (SetProperty(ref minPathCountText, value)) NotifyActivation(); }
    }
    public string ActivationProbabilityText
    {
        get => probabilityText;
        set { if (SetProperty(ref probabilityText, value)) NotifyActivation(); }
    }
    private int? Minimum => int.TryParse(MinPathCountText, NumberStyles.None, CultureInfo.InvariantCulture, out var count) &&
        count <= MaxPathCount ? count : null;
    private double? Probability => double.TryParse(ActivationProbabilityText, NumberStyles.Float, CultureInfo.InvariantCulture, out var p)
        && p is >= 0 and <= 1 ? p : null;
    public string ActivationError => UsesPaths && Minimum is null ? $"Enter a whole path count from 0 to {MaxPathCount}."
        : UsesProbability && Probability is null ? "Enter an activation probability from 0 to 1." : "";
    internal sorterModelGen? ActivatedGenerator(sorterEncodingGen generator) =>
        UsesPaths ? sorterModelGen.createWithMinPathCount(generator, Minimum!.Value)
        : UsesProbability ? sorterModelGen.independent(generator, Probability!.Value) : null;
    internal bool MatchesActivation(activationGenerator? activation) => activation switch
    {
        activationGenerator.PathThreshold paths => UsesPaths && Minimum == paths.minPathCount,
        activationGenerator.IndependentBoolean chance => UsesProbability && Probability == chance.probability,
        _ => !IsSimpleS
    };

    private void NotifyActivation()
    {
        OnPropertyChanged(nameof(ActivationError));
        OnPropertyChanged(nameof(IsValid));
        ContinueCommand.RaiseCanExecuteChanged();
    }
    public int? PlannedInputs => Generator.TestInputError.Length != 0 ? null
        : Generator.SamplesFor(Generator.ChannelCount) ?? (1 << Generator.ChannelCount);
    public string PlannedCoverage => Generator.TestInputError.Length != 0 ? "—" : Generator.AllSamples ? "Exhaustive" : "Sampled";
    public bool CanChooseAvx512 => Avx512F.IsSupported && CanEdit;
    public string Avx512Hint => Avx512F.IsSupported
        ? "Use Sortopia.Evaluation to test 512 binary inputs per vector. Choose before starting a run."
        : "AVX-512 is unavailable on this machine.";
    public bool UseAvx512
    {
        get => useAvx512;
        set { if (CanChooseAvx512) SetProperty(ref useAvx512, value); }
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanChooseAvx512));
        ContinueCommand.RaiseCanExecuteChanged();
    }
}
