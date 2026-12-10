using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Sortopia.Core;
using Sortopia.Core.Serialization;
using Sortopia.Evaluation;
using Sortopia.Evaluation.Sgd;
using Sortopia.Runs;
using Sortopia.Workspaces.Serialization;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Sortopia.WPF.Views.Pages.Workspace;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed class InitialSorterSelectionEditorTests
{
    private const string Random = "Random(rng=SplitMix64, seed=0)";
    private static WorkspaceTypedValue Value(string text = Random, bool editable = true) => new(text,
        () => parameterValueType.InitialSorterSelection, key: () => "InitialSorterSelection", canEdit: () => editable);

    [Fact]
    public void InOrder_can_be_selected_and_reopened_without_random_or_measure_fields()
    {
        var value = Value();
        value.Selection.Mode = "InOrder";
        Assert.Equal("InOrder", value.Text);
        Assert.Empty(value.Error);
        var reopened = Value(value.Text);
        Assert.Equal("InOrder", reopened.Selection.Mode);
        Assert.False(reopened.Selection.IsRandom);
        Assert.False(reopened.Selection.IsBest);
        var pools = new WorkspaceTypedValue(Random, () => parameterValueType.InitialPoolSelection, key: () => "InitialPoolSelection");
        Assert.DoesNotContain("InOrder", pools.Selection.Modes);
    }

    [Fact]
    public void Pool_selection_editor_round_trips_modes_aggregation_and_invalid_drafts()
    {
        WorkspaceTypedValue Pool(string text) => new(text, () => parameterValueType.InitialPoolSelection, key: () => "InitialPoolSelection");
        var value = Pool(Random);
        Assert.True(value.IsPoolSelection); Assert.True(value.IsInitialSelection);
        var editor = value.Selection;
        editor.Mode = "Best"; editor.Aggregation = "BestMember";
        editor.MeasureValue.Text = "CeLen(fUnsorted=false, fRefl=false)";
        Assert.True(editor.IsPoolBest); Assert.False(editor.IsModelBest); Assert.Empty(value.Error);
        var best = Assert.IsType<initialPoolSelection.Best>(InitialPoolSelection.fromString(value.Text));
        Assert.Equal(poolScoreAggregation.BestMember, best.Aggregation);
        var binding = ParameterBinding.create(ParamKeys.initialPoolSelectionKey, best);
        Assert.Equal(binding, ParameterBindingDto.toDomain(MessagePackSetup.deserialize<parameterBindingDto>(MessagePackSetup.serialize(ParameterBindingDto.fromDomain(binding)))));
        var reopened = Pool(value.Text);
        Assert.Equal("BestMember", reopened.Selection.Aggregation);
        editor.Mode = "Random"; editor.Rng = "Net"; editor.Seed = "-";
        Assert.NotEmpty(value.Error);
        var draft = Pool(value.Text);
        Assert.Equal("-", draft.Selection.Seed); Assert.NotEmpty(draft.Error);
        draft.Selection.Seed = "42";
        Assert.Equal("Random(rng=Net, seed=42)", draft.Text);
        Assert.Empty(draft.Error);
    }

    [Theory]
    [InlineData("InOrder")]
    [InlineData("Random(rng=SplitMix64, seed=2147483647)")]
    [InlineData("Random(rng=LCG, seed=42)")]
    [InlineData("Random(rng=Net, seed=7)")]
    [InlineData("Best(distinct=true, measure=CeLen(fUnsorted=true, fRefl=false))")]
    [InlineData("Best(distinct=false, measure=CeStUc(stW=-0.5, ucW=100, fRefl=true))")]
    public void Typed_values_round_trip_through_text_workspace_and_MessagePack(string text)
    {
        var oldCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var selection = InitialSorterSelection.fromString(text);
            var binding = ParameterBinding.create(ParamKeys.initialSorterSelectionKey, selection);
            Assert.Equal(parameterValueType.InitialSorterSelection, binding.ValueType);
            Assert.Equal(text, binding.FormattedValue);
            Assert.Equal(selection, parameterSet.fromBindings([binding]).TryFind(ParamKeys.initialSorterSelectionKey).Value);
            var dto = ParameterBindingDto.fromDomain(binding);
            Assert.Equal(13, dto.valueType);
            Assert.Equal(binding, ParameterBindingDto.toDomain(MessagePackSetup.deserialize<parameterBindingDto>(MessagePackSetup.serialize(dto))));
            var value = Value(text);
            Assert.True(value.IsInitialSelection); Assert.False(value.IsTextEditor); Assert.False(value.HasChoices);
            Assert.Empty(value.Error); Assert.Equal(text, value.Text);
            var span = new WorkspaceParameterSpan("InitialSorterSelection", [text], _ => { }, _ => null);
            Assert.True(span.Values.Single().IsInitialSelection); Assert.Empty(span.Error);
            Assert.Equal(text, span.ToDto().values.Single());
        }
        finally { CultureInfo.CurrentCulture = oldCulture; }
    }

    [Theory]
    [InlineData("Random")]
    [InlineData("Random(rng=unknown, seed=0)")]
    [InlineData("Random(rng=LCG, seed=-1)")]
    [InlineData("Random(rng=Net, seed=2147483648)")]
    [InlineData("Random(rng=LCG, seed=1, measure=CeLen(fUnsorted=false, fRefl=false))")]
    [InlineData("Best(distinct=false, measure=unknown)")]
    public void Incomplete_or_conflicting_runtime_values_are_rejected(string text)
    {
        Assert.Null(InitialSorterSelection.tryParse(text));
        Assert.Throws<ArgumentException>(() => ParameterBinding.fromText("InitialSorterSelection", parameterValueType.InitialSorterSelection, text));
    }

    [Fact]
    public void Mode_switches_keep_editor_drafts_but_serialize_only_active_settings()
    {
        var value = Value(); var editor = value.Selection;
        editor.Rng = "LCG"; editor.Seed = "123";
        Assert.Equal("Random(rng=LCG, seed=123)", value.Text);
        editor.Mode = "Best"; editor.DistinctSorterHashes = true;
        editor.MeasureValue.Text = "CeLen(fUnsorted=false, fRefl=true)";
        var best = value.Text;
        Assert.DoesNotContain("123", best); Assert.DoesNotContain("LCG", best);
        editor.Mode = "Random";
        Assert.Equal("Random(rng=LCG, seed=123)", value.Text);
        editor.Mode = "Best"; Assert.Equal(best, value.Text);
        var loaded = Value(best);
        Assert.True(loaded.Selection.IsBest); Assert.True(loaded.Selection.DistinctSorterHashes);
        Assert.Equal(editor.MeasureValue.Text, loaded.Selection.MeasureValue.Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("2147483648")]
    public void Unfinished_seed_survives_reopening_without_running_a_stale_value(string seed)
    {
        var value = Value(); value.Selection.Seed = seed;
        Assert.NotEmpty(value.Error); Assert.Null(InitialSorterSelection.tryParse(value.Text));
        var loaded = Value(value.Text);
        Assert.Equal(seed, loaded.Selection.Seed); Assert.True(loaded.Selection.IsRandom);
        loaded.Selection.Seed = "42";
        Assert.Empty(loaded.Error); Assert.Equal(42, Assert.IsType<initialSorterSelection.Random>(InitialSorterSelection.fromString(loaded.Text)).Seed);
    }

    [Fact]
    public void Unfinished_measure_survives_reopening_and_read_only_values_cannot_change()
    {
        var value = Value(); value.Selection.Mode = "Best";
        value.Selection.MeasureValue.Measure.StageWeight = "-";
        Assert.NotEmpty(value.Error);
        var loaded = Value(value.Text);
        Assert.True(loaded.Selection.IsBest); Assert.Equal("-", loaded.Selection.MeasureValue.Measure.StageWeight);
        loaded.Selection.MeasureValue.Measure.StageWeight = "1.5"; Assert.Empty(loaded.Error);
        var readOnly = Value(loaded.Text, false);
        Assert.Equal(loaded.Selection.MeasureValue.Text, readOnly.Selection.MeasureValue.Text);
        Assert.Equal("1.5", readOnly.Selection.MeasureValue.Measure.StageWeight);
        readOnly.Selection.Mode = "Random"; readOnly.Selection.DistinctSorterHashes = true;
        readOnly.Selection.MeasureValue.Measure.StageWeight = "2";
        Assert.Equal(loaded.Text, readOnly.Text);
        Assert.Equal("1.5", readOnly.Selection.MeasureValue.Measure.StageWeight);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Custom_control_shows_only_the_active_mode_and_edits_the_binding(bool pools)
    {
        Exception? failure = null;
        var thread = new Thread(() => {
            try
            {
                var value = pools ? new WorkspaceTypedValue(Random, () => parameterValueType.InitialPoolSelection, key: () => "InitialPoolSelection") : Value();
                var view = new WorkspaceInitialSorterSelectionEditor { DataContext = value.Selection };
                var host = new Border { Child = view, Width = 620, Padding = new Thickness(16), Background = new SolidColorBrush(Color.FromRgb(25, 31, 40)) };
                void Layout(string mode)
                {
                    host.Measure(new Size(620, double.PositiveInfinity));
                    host.Arrange(new Rect(0, 0, 620, host.DesiredSize.Height)); host.UpdateLayout();
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                    if (Environment.GetEnvironmentVariable("SORTOPIA_SELECTION_PREVIEW") is { Length: > 0 } folder)
                    {
                        System.IO.Directory.CreateDirectory(folder);
                        var bitmap = new RenderTargetBitmap(620, (int)Math.Ceiling(host.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(host);
                        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var stream = System.IO.File.Create(System.IO.Path.Combine(folder, mode + ".png")); encoder.Save(stream);
                    }
                }
                Layout("Random");
                Assert.Equal(Visibility.Collapsed, ((StackPanel)view.FindName("BestSelectionPanel")).Visibility);
                ((TextBox)view.FindName("SelectionSeedInput")).Text = "23";
                Assert.Equal("Random(rng=SplitMix64, seed=23)", value.Text);
                ((ComboBox)view.FindName("SelectionModeInput")).SelectedItem = "Best";
                Layout("Best");
                Assert.Equal(Visibility.Visible, ((StackPanel)view.FindName("BestSelectionPanel")).Visibility);
                Assert.Equal(Visibility.Collapsed, ((FrameworkElement)((TextBox)view.FindName("SelectionSeedInput")).Parent).Visibility);
                if (pools)
                {
                    ((ComboBox)view.FindName("PoolAggregationInput")).SelectedItem = "BestMember";
                    Assert.Equal(poolScoreAggregation.BestMember, Assert.IsType<initialPoolSelection.Best>(InitialPoolSelection.fromString(value.Text)).Aggregation);
                }
                else Assert.True(InitialSorterSelection.fromString(value.Text).IsBest);
            }
            catch (Exception error) { failure = error; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
