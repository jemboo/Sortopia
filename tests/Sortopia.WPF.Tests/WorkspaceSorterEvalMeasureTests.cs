using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Sortopia.Evaluation;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Sortopia.WPF.Views.Pages.Workspace;
using Xunit;
using Tags = Sortopia.Evaluation.sorterEvalMeasure.Tags;

namespace Sortopia.WPF.Tests;

public sealed class WorkspaceSorterEvalMeasureTests
{
    [Theory]
    [InlineData("SorterEvalMeasure", "CeLen(fUnsorted=true, fRefl=false)", Tags.CeLength)]
    [InlineData("InitialSorterEvalMeasure", "CeLen(fUnsorted=true, fRefl=false)", Tags.CeLength)]
    [InlineData("SorterEvalMeasure", "StgLen(fUnsorted=false, fRefl=true)", Tags.StageLength)]
    [InlineData("InitialSorterEvalMeasure", "StgLen(fUnsorted=false, fRefl=true)", Tags.StageLength)]
    [InlineData("SorterEvalMeasure", "UnsortedCnt(fRefl=true)", Tags.UnsortedCount)]
    [InlineData("InitialSorterEvalMeasure", "UnsortedCnt(fRefl=true)", Tags.UnsortedCount)]
    [InlineData("SorterEvalMeasure", "CeSt(stW=-0.125, fUnsorted=true, fRefl=false, stcXW=2.5)", Tags.CeSt)]
    [InlineData("InitialSorterEvalMeasure", "CeSt(stW=-0.125, fUnsorted=true, fRefl=false, stcXW=2.5)", Tags.CeSt)]
    [InlineData("SorterEvalMeasure", "CeStUc(stW=3.5, ucW=-2, fRefl=true)", Tags.CeStUc)]
    [InlineData("InitialSorterEvalMeasure", "CeStUc(stW=3.5, ucW=-2, fRefl=true)", Tags.CeStUc)]
    public void Existing_defaults_and_span_values_round_trip_through_the_domain(string key, string saved, int kind)
    {
        var support = SgdFunctions.standardMsuf4Simple.ParameterSupport;
        var row = new WorkspaceParameterBinding(key, parameterValueType.Text, saved, _ => { }, support: () => support);
        var span = new WorkspaceParameterSpan(key, [saved], _ => { }, _ => null, support: () => support);
        foreach (var value in new[] { row.Value, span.Values.Single() })
        {
            var editor = value.Measure;
            Assert.True(value.IsMeasure);
            Assert.False(value.IsTextEditor);
            Assert.Equal(kind, editor.Kind);
            Assert.Equal(saved, value.Text);
            Assert.Empty(value.Error);
            Assert.Equal(kind is Tags.CeLength or Tags.StageLength or Tags.CeSt, editor.CanFilterUnsorted);
            Assert.Equal(kind == Tags.CeSt, editor.HasCrossingWeight);
            Assert.Equal(kind == Tags.CeStUc, editor.HasUnsortedWeight);
            var symmetric = editor.SymmetricOnly;
            editor.SymmetricOnly = !symmetric;
            Assert.Equal(!symmetric, SorterEvalFunctions.getFilterReflectionSymmetricFlag(SorterEvalMeasure.fromCompactString(value.Text)));
            editor.SymmetricOnly = symmetric;
            Assert.Equal(SorterEvalMeasure.fromCompactString(saved), SorterEvalMeasure.fromCompactString(value.Text));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("1,5")]
    [InlineData("NaN")]
    [InlineData("1e999")]
    public void Incomplete_weights_survive_reopening_and_can_be_repaired(string weight)
    {
        var span = new WorkspaceParameterSpan("SorterEvalMeasure", [""], _ => { }, _ => null);
        var value = span.Values.Single();
        value.Measure.Kind = Tags.CeStUc;
        value.Measure.UnsortedWeight = weight;
        Assert.Contains("unsorted count weight", span.Error);
        Assert.Null(SorterEvalMeasure.fromCompactStringOpt(value.Text));
        var loaded = new WorkspaceParameterSpan("SorterEvalMeasure", span.ToDto().values, _ => { }, _ => null).Values.Single();
        Assert.Equal(Tags.CeStUc, loaded.Measure.Kind);
        Assert.Equal(weight, loaded.Measure.UnsortedWeight);
        loaded.Measure.UnsortedWeight = "-1.5e2";
        Assert.Empty(loaded.Error);
        Assert.Equal(-150d, Assert.IsType<sorterEvalMeasure.CeStUc>(SorterEvalMeasure.fromCompactString(loaded.Text)).Item.UnsortedWeight);
    }

    [Fact]
    public void Picker_edits_saved_and_blank_values_without_carrying_state_between_rows()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var view = new WorkspaceParameterValueEditor();
                var picker = (ComboBox)view.FindName("MeasureKindInput");
                var weight = (TextBox)view.FindName("CrossingWeightInput");
                var raw = (TextBox)view.FindName("SavedMeasureInput");
                var row = new WorkspaceParameterBinding("SorterEvalMeasureInitial", parameterValueType.Text, "legacy draft", _ => { });
                view.DataContext = row.Value;
                void Flush() => view.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                Flush();
                Assert.Null(picker.SelectedValue);
                Assert.Equal("legacy draft", raw.Text);
                Assert.True(row.Value.Measure.ShowSavedText);
                picker.SetCurrentValue(ComboBox.SelectedValueProperty, Tags.CeSt);
                Flush();
                weight.SetCurrentValue(TextBox.TextProperty, "2.25");
                Flush();
                Assert.Equal(2.25, Assert.IsType<sorterEvalMeasure.CeSt>(SorterEvalMeasure.fromCompactString(row.ToDto().value)).Item.StageCrossingWeight);

                var span = new WorkspaceParameterSpan("SorterEvalMeasure", [""], _ => { }, _ => null);
                view.DataContext = span.Values.Single();
                Flush();
                Assert.Null(picker.SelectedValue);
                Assert.Equal("", span.ToDto().values.Single());
                picker.SetCurrentValue(ComboBox.SelectedValueProperty, Tags.UnsortedCount);
                Flush();
                Assert.IsType<sorterEvalMeasure.UnsortedCount>(SorterEvalMeasure.fromCompactString(span.ToDto().values.Single()));
                Assert.False(span.Values.Single().Measure.HasStageWeight);
            }
            catch (Exception error) { failure = error; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
