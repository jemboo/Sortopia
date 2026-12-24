using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Sortopia.Core;
using Sortopia.Evaluation;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Models.Sorting;
using Sortopia.Models.Sorting.Simple;
using Sortopia.Permutations;
using Sortopia.Runs;
using Sortopia.Sorting.Inputs;
using Sortopia.Sorting.Networks;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.Views.Pages.FileInspector;
using Sortopia.WPF.Views.Shared.Controls;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed partial class ToroidalLatticeTests
{
    private sealed record GridNetworkFixture(string SummaryPath, Dictionary<int, string> Snapshots, sorterPoolSet Population);

    private GridNetworkFixture NetworkFixture(bool prefixed = false, parameterSet? mutationSettings = null)
    {
        var project = Guid.NewGuid();
        var store = new SortopiaFileDb(temporary.FullName, project);
        ce[] prefix = prefixed ? [ce.create(0, 1), ce.create(2, 3)] : [];
        var tests = sortableTests.NewBools(sortableBinaryTests.create(Guid.NewGuid(), 4,
            Enumerable.Range(0, 16).Select(mask => sortableBoolArray.create(Enumerable.Range(0, 4).Select(bit => (mask & (1 << bit)) != 0).ToArray(), 4).SortByCes(prefix)).ToArray()));
        var models = new[] { 30, 1 }.SelectMany(length => SimpleSorterModelGen.makeSorterModelsFromIndexSpan(0, 2,
            SimpleSorterModelGen.makeUniform(rngFactory.SmxFactory, 4, prefix, length, simpleSorterModelType.Msrs, true))).Select(sorterModel.NewSimple).ToArray();
        var evaluations = SorterSetEval.makeSorterModelEvalsWithOptions(new ParallelOptions { MaxDegreeOfParallelism = 1 }, models,
            FSharpOption<int>.Some(100), tests, sorterEvalType.V1, false);
        Assert.Contains(evaluations, evaluation => SorterEval.getUnsortedCount(evaluation) == 0);
        Assert.Contains(evaluations, evaluation => SorterEval.getUnsortedCount(evaluation) > 0);
        var pools = Enumerable.Range(0, 4).Select(index => new sorterPool(PoolId(index), prefixed ? 0 : 100,
            index == 3 ? [] : models.Select((model, number) => new sorterPoolMember(Guid.NewGuid(), model, 0, 17, 0, 0, null, evaluations[number], SorterPoolHistory.empty)).ToArray(), null)).ToArray();
        var lattice = SorterPoolLattice.create([2, 2], MapModule.OfSeq(pools.Select((pool, index) => Tuple.Create(pool.Id, latticePoint.create([index % 2, index / 2])))));
        var population = new sorterPoolSet(0, SortableTests.getId(tests), pools, FSharpOption<sorterPoolLattice>.Some(lattice));
        string SaveValue(dataKey key, sortopiaStorageData value)
        {
            var saved = ((ISortopiaDb)store).GetOrCreate(key, FuncConvert.FromFunc(() => FSharpResult<sortopiaStorageData, string>.NewOk(value)), Token);
            Assert.True(saved.IsOk, saved.IsError ? saved.ErrorValue : "");
            return store.GetPath(key.Reference);
        }
        var testsKey = DataKey.create(project, "Setup", true, "tests", "1", sortopiaDataType.NewSortableTests(""), [], parameterSet.fromBindings([]), []);
        SaveValue(testsKey, sortopiaStorageData.NewSortableTests(tests));
        var dependencies = new[] { testsKey.Reference };
        var parameters = (mutationSettings ?? parameterSet.fromBindings([]))
            .WithBinding(ParameterBinding.create(ParamKeys.snapshotIntervalKey, 2))
            .WithBinding(ParameterBinding.fromText("Repl", parameterValueType.Integer, "0"));
        dataKey Key(sortopiaDataType type, parameterSet query, storedDataReference[]? inputs = null) => DataKey.create(project, "Results", false,
            "sorter-sgd.toroidal-scan.msrs.simple", "1", type, ListModule.OfSeq(query.ParamMap.Keys), query, ListModule.OfSeq(inputs ?? dependencies));
        var snapshots = new Dictionary<int, string>();
        foreach (var generation in new[] { 0, 2, 4 })
            snapshots[generation] = SaveValue(Key(sortopiaDataType.NewSorterPoolSet(""), parameters.WithBinding(ParameterBinding.create(ParamKeys.generationCurrentKey, generation))),
                sortopiaStorageData.NewSorterPoolSet(new(generation, population.TestsId, pools, population.Lattice)));
        // Same folder, wrong sweep or dependencies: neither may color the matching summary generation red.
        SaveValue(Key(sortopiaDataType.NewSorterPoolSet(""), parameters.WithBinding(ParameterBinding.create(ParamKeys.generationCurrentKey, 1))
            .WithBinding(ParameterBinding.fromText("Repl", parameterValueType.Integer, "1"))), sortopiaStorageData.NewSorterPoolSet(new(1, population.TestsId, pools, population.Lattice)));
        SaveValue(Key(sortopiaDataType.NewSorterPoolSet(""), parameters.WithBinding(ParameterBinding.create(ParamKeys.generationCurrentKey, 3)), []),
            sortopiaStorageData.NewSorterPoolSet(new(3, population.TestsId, pools, population.Lattice)));
        var summary = new sorterPoolSummarySet(population.TestsId, Enumerable.Range(0, 5).SelectMany(generation =>
            EvolutionReports.summarize(SorterEvalMeasure.stageBiased_UnsortedCount, new(generation, population.TestsId, pools, population.Lattice))).ToArray(), population.Lattice);
        var query = parameters.WithBinding(ParameterBinding.create(ParamKeys.generationFirstKey, 0))
            .WithBinding(ParameterBinding.create(ParamKeys.generationCurrentKey, 4))
            .WithBinding(ParameterBinding.fromText("SummaryGenerations", parameterValueType.Text, "0,1,2,3,4"));
        return new(SaveValue(Key(sortopiaDataType.NewSorterPoolSummarySet(""), query), sortopiaStorageData.NewSorterPoolSummarySet(summary)), snapshots, population);
    }

    [Fact]
    public void Saved_grid_generations_filter_pool_and_bin_networks_and_support_all_four_layouts() => GridDispatcher(async () =>
    {
        var fixture = NetworkFixture();
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(Path.GetDirectoryName(fixture.SummaryPath)!, fixture.SummaryPath);
        Assert.Empty(model.Error);
        Assert.Equal(new[] { 0, 2, 4 }, model.GridSnapshotGenerations.Order());
        Assert.Equal(new[] { 0, 2, 4 }, FileInspection.listPoolSnapshots(fixture.Snapshots[2], Token).Select(file => file.Generation));
        Assert.False(model.HasGridSnapshot);
        model.Lattice!.SelectPoolCommand.Execute(model.Lattice.At(0, 0));
        await model.PendingGridSnapshot;
        await model.GridPoolNetworks.PendingPreview;
        Assert.Equal(4, model.GridPoolNetworks.Members.Count);
        Assert.All(model.GridPoolNetworks.Members, row => Assert.Equal(PoolId(0), row.PoolId));
        Assert.NotNull(model.GridPoolNetworks.Network); Assert.True(model.GridPoolNetworks.HasTestResults);
        Assert.Empty(model.GridPoolNetworks.PreviewStatus);
        var movie = model.BinMovie!;
        foreach (var population in new[] { "Successful", "Unsuccessful" })
        {
            movie.SelectedHistogram = population;
            var bin = movie.Visits.Counts.First();
            movie.SelectBinCommand.Execute(bin.Key);
            await model.GridBinNetworks.PendingPreview;
            Assert.Equal(bin.Value, model.GridBinNetworks.Members.Count);
            Assert.Equal(PoolId(0), Assert.Single(model.Lattice.HighlightedPoolIds!));
            Assert.All(model.GridBinNetworks.Members, row => {
                Assert.Equal(bin.Key.X, row.StageLength); Assert.Equal(bin.Key.Y, row.CeLength);
                Assert.Equal(population == "Successful", row.Successful); Assert.Equal(PoolId(0), row.PoolId);
            });
            Assert.NotNull(model.GridBinNetworks.Network); Assert.True(model.GridBinNetworks.HasTestResults);
        }
        movie.SelectedPool = movie.PoolOptions.First(option => option.Index is null);
        var allBin = movie.Visits.Counts.First(); movie.SelectBinCommand.Execute(allBin.Key);
        await model.GridBinNetworks.PendingPreview;
        Assert.Equal(allBin.Value, model.GridBinNetworks.Members.Count);
        Assert.Equal(3, model.GridBinNetworks.Members.Select(member => member.PoolId).Distinct().Count());
        Assert.True(model.Lattice.HighlightedPoolIds!.SetEquals(model.GridBinNetworks.Members.Select(member => member.PoolId)));
        Assert.Equal(4, model.GridPoolNetworks.Members.Count);
        Assert.Equal(PoolId(0), model.Lattice.SelectedCell!.Id);
        model.Lattice.SelectPoolCommand.Execute(model.Lattice.At(1, 1));
        Assert.Empty(model.GridPoolNetworks.Members); Assert.Null(model.GridPoolNetworks.Network);
        model.Lattice.SelectPoolCommand.Execute(model.Lattice.At(0, 0));
        model.Lattice.SelectedGeneration = 2;
        await model.PendingGridSnapshot; await model.GridPoolNetworks.PendingPreview;
        movie.SelectedHistogram = "Successful";
        var trackedBin = movie.Visits.Counts.First();
        movie.SelectBinCommand.Execute(trackedBin.Key);
        await model.GridBinNetworks.PendingPreview;

        var errors = new BindingErrors(); PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
        var page = new SorterPoolSetGridPage { DataContext = model };
        var window = new Window { Content = page, Width = 1280, Height = 1000, Left = -10000, Top = -10000,
            ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize };
        try
        {
            window.Show();
            model.StopHistoryMonitoring(stopGridLoading: false);
            void Layout() { page.Measure(new Size(1280, 1000)); page.Arrange(new Rect(0, 0, 1280, 1000)); page.UpdateLayout(); }
            Layout();
            var selector = (ComboBox)page.FindName("SharedGenerationSelector");
            Assert.Equal(2, selector.SelectedItem);
            Assert.Contains(Descendants(selector).OfType<TextBlock>(), block => block.Text == "2" && block.Foreground is SolidColorBrush brush && brush.Color == Color.FromRgb(255, 100, 100));
            selector.IsDropDownOpen = true; Layout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            for (var index = 0; index < selector.Items.Count; index++)
            {
                var item = (ComboBoxItem)selector.ItemContainerGenerator.ContainerFromIndex(index);
                var label = Assert.Single(Descendants(item).OfType<TextBlock>(), text => text.Text == index.ToString());
                Assert.Equal(index % 2 == 0, ((SolidColorBrush)label.Foreground).Color == Color.FromRgb(255, 100, 100));
            }
            selector.IsDropDownOpen = false;
            foreach (var (name, pane) in new[] { ("PoolNetworks", model.GridPoolNetworks), ("BinNetworks", model.GridBinNetworks) })
            {
                var view = (GridNetworkPane)page.FindName(name);
                var network = (NetworkDiagram)view.FindName("ModelNetwork");
                var modes = (StageLayoutSelector)view.FindName("StageLayouts");
                Assert.Same(pane.Network, network.StaticNetwork);
                Assert.Same(pane.Network, modes.Network);
                Assert.Same(pane.Usage, modes.Usage);
                Assert.True(((Button)modes.FindName("CopyCompact")).IsEnabled);
                for (var mode = 0; mode < 4; mode++) { modes.Mode = mode; Layout(); Assert.Equal(mode, pane.DisplayMode); Assert.Equal(mode, network.DisplayMode); }
                Assert.True(((ScrollViewer)view.FindName("NetworkViewport")).ActualHeight > 70);
                Assert.Equal(4, Descendants(modes).OfType<RadioButton>().Count(button => button.IsEnabled));
                pane.SelectedMember = pane.Members.Last(); await pane.PendingPreview;
                Assert.Same(pane.Network, modes.Network);
                Assert.Same(pane.Usage, modes.Usage);
                var memberSelector = (ComboBox)view.FindName("MemberSelector");
                Assert.Same(pane.SelectedMember, memberSelector.SelectedItem);
                Assert.True(memberSelector.Focus());
                Assert.Same(page.FindResource("Workspace.Focus"), ((Border)view.Parent).BorderBrush);
            }
            Layout();
            if (Environment.GetEnvironmentVariable("SORTOPIA_GRID_NETWORK_SCREENSHOT") is { Length: > 0 } output)
            {
                var bitmap = new RenderTargetBitmap(1280, 1000, 96, 96, PixelFormats.Pbgra32); bitmap.Render(page);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(output); encoder.Save(file);
            }
            var poolNetworks = (GridNetworkPane)page.FindName("PoolNetworks");
            var message = (TextBlock)poolNetworks.FindName("EmptyStatusMessage");
            var binMessage = (TextBlock)((GridNetworkPane)page.FindName("BinNetworks")).FindName("EmptyStatusMessage");
            Assert.Equal(Visibility.Collapsed, message.Visibility);
            selector.SelectedItem = 4; Layout();
            Assert.Equal("Loading sorterModels for generation 4…", message.Text);
            Assert.Equal(Visibility.Visible, message.Visibility);
            Assert.Equal(Visibility.Collapsed, binMessage.Visibility);
            await model.PendingGridSnapshot; await model.GridPoolNetworks.PendingPreview; Layout();
            Assert.Equal(Visibility.Collapsed, message.Visibility);
            Assert.Equal(trackedBin.Key, movie.SelectedPosition);
            Assert.Equal(trackedBin.Value, model.GridBinNetworks.Members.Count);
            selector.SelectedItem = 1; Layout();
            Assert.Equal("No sorterModels are available for generation 1.", message.Text);
            Assert.Equal(trackedBin.Key, movie.SelectedPosition);
            Assert.Equal(PoolId(0), Assert.Single(model.Lattice.HighlightedPoolIds!));
            Assert.Empty(model.GridBinNetworks.Members);
            Assert.Equal(Visibility.Visible, message.Visibility);
            Assert.Equal(Visibility.Collapsed, binMessage.Visibility);
            selector.SelectedItem = 2;
            await model.PendingGridSnapshot; await model.GridPoolNetworks.PendingPreview; Layout();
            Assert.Equal(Visibility.Collapsed, message.Visibility);
            Assert.Empty(errors.Messages);
        }
        finally { page.DataContext = null; window.Close(); PresentationTraceSources.DataBindingSource.Listeners.Remove(errors); }

        Assert.False(model.HasGridSnapshot);
        Assert.Equal(0, model.ResidentGridBatches);
        await model.OpenFileAsync(Path.GetDirectoryName(fixture.SummaryPath)!, fixture.SummaryPath);
        Assert.Same(movie, model.BinMovie);
        Assert.Equal(2, model.Lattice.SelectedGeneration);
        Assert.Equal(trackedBin.Key, movie.SelectedPosition);
        model.Lattice.SelectedGeneration = 1;
        Assert.Empty(model.GridPoolNetworks.Members); Assert.Empty(model.GridBinNetworks.Members);
        Assert.Null(model.GridPoolNetworks.Network); Assert.Null(model.GridBinNetworks.Network);
        Assert.Equal("No sorterModels are available for generation 1.", model.GridPoolNetworks.Status);
        // Superseded loads must not repopulate a summary-only generation.
        model.Lattice.SelectedGeneration = 4; var obsolete = model.PendingGridSnapshot;
        model.Lattice.SelectedGeneration = 3;
        await obsolete;
        Assert.Empty(model.GridPoolNetworks.Members); Assert.Equal(3, movie.SelectedGeneration);
        model.Lattice.SelectedGeneration = 2; await model.PendingGridSnapshot; await model.GridPoolNetworks.PendingPreview;
        Assert.NotNull(model.GridPoolNetworks.Network);
        File.Delete(fixture.Snapshots[2]); await model.RefreshAsync();
        Assert.DoesNotContain(2, model.GridSnapshotGenerations); Assert.Empty(model.GridPoolNetworks.Members);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Grid_slider_loads_only_the_saved_generation_where_seeking_ends(bool keyboard) => GridDispatcher(async () =>
    {
        var fixture = NetworkFixture();
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(temporary.FullName, fixture.SummaryPath);
        var page = new SorterPoolSetGridPage { DataContext = model };
        var window = new Window { Content = page, Width = 1100, Height = 780, Left = -10000, Top = -10000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            model.StopHistoryMonitoring(stopGridLoading: false);
            model.Lattice!.SelectPoolCommand.Execute(model.Lattice.At(0, 0));
            await model.PendingGridSnapshot;
            var slider = (Slider)page.FindName("SharedGenerationSlider");
            var thumb = ((Track)slider.Template.FindName("PART_Track", slider)).Thumb;
            void Seek(bool start)
            {
                if (keyboard)
                    slider.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(slider)!, 0, Key.Right)
                        { RoutedEvent = start ? Keyboard.PreviewKeyDownEvent : Keyboard.PreviewKeyUpEvent });
                else if (start) Assert.True(thumb.CaptureMouse());
                else thumb.ReleaseMouseCapture();
            }

            var initialLoad = model.PendingGridSnapshot;
            Seek(true);
            foreach (var generation in new[] { 1, 2, 4, 3 })
            {
                slider.Value = generation;
                Assert.Equal(generation, model.Lattice!.SelectedGeneration);
                Assert.Equal(generation, model.BinMovie!.SelectedGeneration);
                Assert.Same(initialLoad, model.PendingGridSnapshot);
            }
            Seek(false);
            Assert.Same(initialLoad, model.PendingGridSnapshot);
            Assert.Equal($"No sorterModels are available for generation {model.Lattice!.SelectedGeneration}.", model.GridPoolNetworks.Status);

            Seek(true);
            slider.Value = 2;
            slider.Value = 4;
            Assert.Same(initialLoad, model.PendingGridSnapshot);
            Seek(false);
            Assert.NotSame(initialLoad, model.PendingGridSnapshot);
            await model.PendingGridSnapshot;
            model.Lattice!.SelectPoolCommand.Execute(model.Lattice.At(0, 0));
            Assert.Contains("Generation 4", model.GridPoolNetworks.Status);
            Assert.NotEmpty(model.GridPoolNetworks.Members);
        }
        finally { page.DataContext = null; window.Close(); }
    });

    [Fact]
    public void Network_usage_preserves_fixed_prefixes_and_saved_results_after_the_pool_cutoff_changes() => GridDispatcher(async () =>
    {
        var fixture = NetworkFixture(prefixed: true);
        var data = GridSnapshotData.Read(fixture.Snapshots[2], 2, fixture.Population.TestsId, Token);
        using var pane = new GridNetworkPaneViewModel("Pool networks");
        pane.Show(data, data.Pool(PoolId(0)), "Generation 2");
        await pane.PendingPreview;
        Assert.NotNull(pane.Network); Assert.True(pane.HasTestResults); Assert.Empty(pane.PreviewStatus);
        Assert.Equal(new[] { -1, -1 }, pane.Usage!.CeUses.Take(2));
    });

    [Fact]
    public void Bin_alone_requests_models_and_leaving_releases_and_restores_the_selection() => GridDispatcher(async () =>
    {
        var fixture = NetworkFixture();
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(temporary.FullName, fixture.SummaryPath);
        var map = model.Lattice!;
        var movie = model.BinMovie!;
        var idle = model.PendingGridSnapshot;
        foreach (var generation in new[] { 2, 3, 4 })
        {
            map.SelectedGeneration = generation;
            Assert.Same(idle, model.PendingGridSnapshot);
            Assert.False(model.HasGridSnapshot);
        }
        Assert.Null(map.SelectedCell);
        var bin = movie.Visits.Counts.First();
        movie.SelectBinCommand.Execute(bin.Key);
        await model.PendingGridSnapshot;
        await model.GridBinNetworks.PendingPreview;
        Assert.True(model.HasGridSnapshot);
        Assert.Equal(bin.Value, model.GridBinNetworks.Members.Count);
        Assert.NotNull(model.GridBinNetworks.Network);
        model.StopHistoryMonitoring();
        Assert.False(model.HasGridSnapshot);
        Assert.Null(model.GridBinNetworks.Network);
        Assert.Empty(model.GridBinNetworks.Members);
        Assert.Empty(map.Cells);
        await model.OpenFileAsync(temporary.FullName, fixture.SummaryPath);
        await model.PendingGridSnapshot;
        await model.GridBinNetworks.PendingPreview;
        Assert.Equal(4, map.SelectedGeneration);
        Assert.Equal(bin.Key, movie.SelectedPosition);
        Assert.Equal(bin.Value, model.GridBinNetworks.Members.Count);
        Assert.NotNull(model.GridBinNetworks.Network);
        map.SelectedGeneration = 3;
        Assert.False(model.HasGridSnapshot);
        Assert.Empty(model.GridBinNetworks.Members);
    });

    [Fact]
    public void Snapshot_discovery_reads_only_headers_and_defers_payload_errors_to_selection() => GridDispatcher(async () =>
    {
        var fixture = NetworkFixture();
        var path = fixture.Snapshots[4];
        var bytes = File.ReadAllBytes(path); bytes[^1] ^= 0x1; File.WriteAllBytes(path, bytes);
        Assert.Contains(FileInspection.listPoolSnapshots(fixture.SummaryPath, Token), file => file.Generation == 4);
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(temporary.FullName, fixture.SummaryPath);
        Assert.Empty(model.Error);
        model.Lattice!.SelectedGeneration = 4;
        Assert.False(model.HasGridSnapshot);
        Assert.DoesNotContain("Cannot load", model.GridPoolNetworks.Status);
        model.Lattice.SelectPoolCommand.Execute(model.Lattice.At(0, 0));
        await model.PendingGridSnapshot;
        Assert.Contains("Cannot load generation 4", model.GridPoolNetworks.Status);
        Assert.Empty(model.GridPoolNetworks.Members);
        model.Lattice.SelectedGeneration = 0; await model.PendingGridSnapshot;
        model.Lattice.SelectPoolCommand.Execute(model.Lattice.At(0, 0)); await model.GridPoolNetworks.PendingPreview;
        Assert.NotNull(model.GridPoolNetworks.Network);
    });

    [Fact]
    public void Publishing_or_removing_a_snapshot_updates_generation_colors_and_networks_without_reopening() => GridDispatcher(async () =>
    {
        var fixture = NetworkFixture();
        var path = fixture.Snapshots[4]; var bytes = File.ReadAllBytes(path); File.Delete(path);
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(temporary.FullName, fixture.SummaryPath);
        Assert.DoesNotContain(4, model.GridSnapshotGenerations);
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var removed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(model.GridSnapshotGenerations)) return;
            if (model.GridSnapshotGenerations.Contains(4)) published.TrySetResult();
            else if (published.Task.IsCompleted) removed.TrySetResult();
        };
        var dispatcher = Dispatcher.CurrentDispatcher;
        model.StartHistoryMonitoring(action => dispatcher.BeginInvoke(action));
        File.WriteAllBytes(path, bytes);
        await published.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        model.Lattice!.SelectedGeneration = 4;
        model.Lattice.SelectPoolCommand.Execute(model.Lattice.At(0, 0));
        await model.PendingGridSnapshot;
        await model.GridPoolNetworks.PendingPreview;
        Assert.NotNull(model.GridPoolNetworks.Network);
        File.Delete(path);
        await removed.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.Equal(4, model.Lattice.SelectedGeneration);
        Assert.Empty(model.GridPoolNetworks.Members); Assert.Null(model.GridPoolNetworks.Network);
        Assert.Equal("No sorterModels are available for generation 4.", model.GridPoolNetworks.Status);
    });
}
