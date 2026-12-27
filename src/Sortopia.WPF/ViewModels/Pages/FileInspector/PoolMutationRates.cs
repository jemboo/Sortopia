using System.Globalization;
using Sortopia.Models.Sorting;
using Sortopia.Runs;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

public sealed class PoolMutationRate(paramKey<double> key, double source, Action changed) : ViewModelBase
{
    private string text = source.ToString("R", CultureInfo.InvariantCulture);
    internal paramKey<double> Key => key;
    public string Name => key.Name;
    public string Text
    {
        get => text;
        set { if (SetProperty(ref text, value)) changed(); }
    }
    internal void Restore() => Text = source.ToString("R", CultureInfo.InvariantCulture);
    internal double Read(bool probability)
    {
        if (!double.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            !double.IsFinite(value) || value < 0 || probability && value > 1)
            throw new ArgumentException(probability ? $"Enter a probability from 0 to 1 for {Name}." :
                $"Enter a finite, nonnegative weight for {Name}.");
        return value;
    }
}

public sealed record PoolMutationRateGroup(string Label, PoolMutationRate[] Fields)
{
    internal static PoolMutationRateGroup[] Create(sorterModel model, parameterSet settings, Action changed)
    {
        var family = model.Kind.Encoding;
        PoolMutationRate Rate(paramKey<double> key, paramKey<double>? legacy = null)
        {
            var saved = settings.TryFind(key) ?? (legacy is null ? null : settings.TryFind(legacy));
            return new(key, saved?.Value ?? throw new ArgumentException($"The snapshot is missing {key.Name}."), changed);
        }

        PoolMutationRateGroup[] EncodingRates()
        {
            var modification = Rate(ParamKeys.modificationRateKey);
            if (family.IsMsce) return [new("CE sequence", [modification, Rate(ParamKeys.mutationRateKey),
                Rate(ParamKeys.insertionRateKey), Rate(ParamKeys.deletionRateKey)])];
            if (family.IsMssi) return [new("Permutation", [modification, Rate(ParamKeys.orthoRateKey), Rate(ParamKeys.paraRateKey)])];
            var actions = new PoolMutationRateGroup(family.IsMsrs ? "MSRS" : "Unfolding", [
                modification, Rate(ParamKeys.orthoRateKey), Rate(ParamKeys.paraRateKey), Rate(ParamKeys.selfSymRateKey)]);
            if (family.IsMsrs) return [actions];
            var seed = Rate(ParamKeys.seedModificationRateKey);
            if (family.IsMsuf4 || family.IsMsuf6) return [new(family.IsMsuf4 ? "4-channel seed" : "6-channel seed", [seed]), actions];
            // Early MSUF_K snapshots used one set of weights for both levels.
            return [new("MSRS seed", [seed, Rate(ParamKeys.seedOrthoRateKey, ParamKeys.orthoRateKey),
                Rate(ParamKeys.seedParaRateKey, ParamKeys.paraRateKey),
                Rate(ParamKeys.seedSelfSymRateKey, ParamKeys.selfSymRateKey)]), actions];
        }

        var rates = EncodingRates();
        if (model.Kind.Activation.IsIndependentBoolean || model.Kind.Activation.IsBoundedInteger)
            rates = [.. rates, new("Activation", [Rate(ParamKeys.activatorMutationRateKey)])];
        if (model.Kind.IsRanked) rates = [.. rates, new("Ranker", [Rate(ParamKeys.rankerMutationRateKey)])];
        return rates;
    }

    internal parameterSet Apply(parameterSet settings)
    {
        double sum = 0;
        foreach (var field in Fields)
        {
            var probability = field == Fields[0];
            var value = field.Read(probability);
            settings = settings.WithBinding(ParameterBinding.create(field.Key, value));
            if (!probability) sum += value;
        }
        if (Fields.Length > 1 && (sum <= 0 || !double.IsFinite(sum)))
            throw new ArgumentException($"{Label} weights must have a positive, finite sum.");
        return settings;
    }
}
