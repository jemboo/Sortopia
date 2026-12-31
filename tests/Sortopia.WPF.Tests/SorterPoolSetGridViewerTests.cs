using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Permutations;
using Sortopia.Runs;
using Sortopia.Workspaces.Persistence;
using Sortopia.WPF.Models;
using Sortopia.WPF.Rendering;
using Sortopia.WPF.Settings;
using Sortopia.WPF.ViewModels;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.ViewModels.Pages.Home;
using Sortopia.WPF.ViewModels.Shared;
using Sortopia.WPF.ViewModels.Shared.Controls;
using Sortopia.WPF.Views.Pages.FileInspector;
using Sortopia.WPF.Views.Shared.Controls;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed partial class ToroidalLatticeTests
{
    [Theory]
    [InlineData("Standard", "Migration interval", "Dwell", "Diffusion seed")]
    [InlineData("Scan", "Dwell", "Migration interval", "Diffusion seed")]
    [InlineData("Diffuse", "Diffusion seed", "Migration interval", "Dwell")]
    public void Unified_grid_header_shows_the_mode_and_its_applicable_controls(string mode, string included, string excluded1, string excluded2)
    {
        var parameters = new Dictionary<string, string> { ["ToroidalMode"] = ToroidalMode.toString(ToroidalMode.defaultForKind(ToroidalModeKind.fromString(mode))) };
        var json = System.Text.Json.JsonSerializer.Serialize(new { FunctionName = "sorter-sgd.toroidal.msuf4.simple",
            Parameters = parameters.Select(value => new { Key = value.Key, Value = value.Value }) });
        var info = GridFileInfo.Read(Path.Combine(temporary.FullName, "runParameters", "test.msgpack"), new("Run parameters", "", json), Token);
        Assert.NotNull(info);
        var settings = new ExecutionColumnSettings();
        var header = info.VisibleAttributes(settings);
        Assert.Contains("Mode " + mode, header);
        Assert.Contains(included, header);
        Assert.DoesNotContain(excluded1, header);
        Assert.DoesNotContain(excluded2, header);
        settings.SetVisible([ExecutionColumnId.Parameter("ToroidalMode")], false);
        Assert.Empty(info.VisibleAttributes(settings));
    }

    [Fact]
    public async Task Summary_header_uses_visible_columns_on_open_refresh_and_reopen()
    {
        var path = Save(Store(), Summary(0, 5), repl: 8);
        var settingsPath = Path.Combine(temporary.FullName, "columns.json");
        var settings = new ExecutionColumnSettings(settingsPath);
        using var model = new FileInspectorPageViewModel(() => { }, _ => null, columnSettings: settings);
        await model.OpenFileAsync(temporary.FullName, path);
        Assert.Equal("Repl 8", model.GridHeader);
        settings.SetVisible([ExecutionColumnId.Parameter("Repl"), ExecutionColumnId.File("File name"),
            ExecutionColumnId.File("Generations"), ExecutionColumnId.File("Executor")], false);
        Assert.Empty(model.GridHeader);
        Assert.Empty(model.GridFileName);
        Assert.DoesNotContain("generations", model.GridContext);
        Assert.DoesNotContain("sorter-sgd", model.GridContext);
        await model.RefreshAsync();
        Assert.Empty(model.GridHeader);
        var restored = new ExecutionColumnSettings(settingsPath);
        Assert.Empty(model.GridFile!.VisibleAttributes(restored));
        restored.SetVisible([ExecutionColumnId.Parameter("Repl")], true);
        Assert.Equal("Repl 8", model.GridFile.VisibleAttributes(restored));
    }

    [Fact]
    public void Grid_header_distinguishes_each_setup_input_from_same_named_results_parameters()
    {
        var pools = sortopiaDataType.NewSorterPoolSet("");
        var tests = sortopiaDataType.NewSortableTests("");
        var setup = new SetupQueryData();
        setup.Inputs[pools] = [ParameterBinding.create(ParamKeys.replKey, 1)];
        setup.Inputs[tests] = [ParameterBinding.create(ParamKeys.replKey, 2)];
        var info = new GridFileInfo("x", "Project", "executor",
            new Dictionary<string, string> { ["Repl"] = "3", ["Lifespan"] = "400", ["SorterCountPerPool"] = "8" }, "") { Setup = setup };
        var settings = new ExecutionColumnSettings();
        settings.SetVisible([new SetupQueryKey(tests, "Repl").ColumnId, ExecutionColumnId.Parameter("Repl"),
            ExecutionColumnId.Parameter("SorterCountPerPool")], false);
        Assert.Equal("Setup · SorterPoolSet · Repl 1 · Lifespan 400", info.VisibleAttributes(settings));
    }

    [Theory]
    [InlineData("sorter-sgd.toroidal-standard.msuf4.simple", true)]
    [InlineData("sorter-sgd.toroidal-standard.msrs.simple", true)]
    [InlineData("sorter-sgd.toroidal-scan.msuf4.simple", true)]
    [InlineData("sorter-sgd.toroidal-scan.msrs.simple", true)]
    [InlineData("sorter-sgd.toroidal-diffuse.msuf4.simple", true)]
    [InlineData("sorter-sgd.toroidal-diffuse.msrs.simple", true)]
    [InlineData("sorter-sgd.toroidal.msuf4.simple", true)]
    [InlineData("sorter-sgd.toroidal.msrs.simple", true)]
    [InlineData("sorter-sgd.standard.msuf4.simple", false)]
    public async Task Only_toroidal_summary_results_choose_the_grid_viewer(string function, bool grid)
    {
        var path = Save(Store(), Summary(0, 5), functionName: function);
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(temporary.FullName, path);
        Assert.Empty(model.Error);
        Assert.Equal(grid, model.IsGridViewer);
        Assert.NotNull(model.Lattice);
        Assert.NotNull(model.BinMovie);
        if (grid)
        {
            Assert.Equal(path, model.GridFile!.FullPath);
            Assert.Equal(Path.GetFileName(path), model.GridFile.FileName);
            Assert.Contains("4 × 2 torus", model.GridContext);
            Assert.Contains("File generations 0–5", model.GridContext);
            Assert.Empty(model.ProducingRuns);
            Assert.Equal("2 saved generations · 0–5", model.GridHistoryStatus);
            await model.RefreshAsync();
            Assert.True(model.IsGridViewer);
            Assert.Equal(path, model.Selected!.FullPath);
        }
        var notes = Path.Combine(temporary.FullName, "notes.txt");
        File.WriteAllText(notes, "Unrelated file");
        await model.OpenFileAsync(temporary.FullName, notes);
        Assert.False(model.IsGridViewer);
        Assert.Null(model.GridFile);
    }

    [Fact]
    public async Task Grid_back_restores_the_browser_or_returns_to_the_navigation_caller()
    {
        var path = Save(Store(), Summary(0, 5));
        using var shell = new MainWindowViewModel(_ => null, new WorkspaceFolderSettings(Path.Combine(temporary.FullName, "settings.txt")));
        var home = Assert.IsType<HomePageViewModel>(shell.CurrentPage);
        string? title = null;
        shell.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(shell.PageTitle)) title = shell.PageTitle; };
        home.OpenFileInspectorCommand.Execute(null);
        var model = Assert.IsType<FileInspectorPageViewModel>(shell.CurrentPage);
        Assert.Equal("File inspector", title);
        await model.OpenRootAsync(temporary.FullName);
        await model.InspectAsync(new(WorkspaceFileInspection.entry(path)));
        Assert.True(model.IsGridViewer);
        Assert.Equal("SorterPoolSet Grid viewer", title);
        model.GridReturnCommand.Execute(null);
        Assert.False(model.IsGridViewer);
        Assert.Same(model, shell.CurrentPage);
        Assert.Equal("File inspector", title);
        await model.OpenFileAsync(temporary.FullName, path);
        Assert.True(model.IsGridViewer);
        Assert.Equal("SorterPoolSet Grid viewer", title);
        model.GridReturnCommand.Execute(null);
        Assert.Same(home, shell.CurrentPage);
        Assert.Equal("Home", title);
    }

    [Fact]
    public async Task Grid_header_copies_selected_attributes_or_both_lines_without_hidden_columns()
    {
        var path = Save(Store(), Summary(0, 5), repl: 8);
        var columns = new ExecutionColumnSettings();
        using var model = new FileInspectorPageViewModel(() => { }, _ => null, columnSettings: columns);
        await model.OpenFileAsync(temporary.FullName, path);
        Sta(() =>
        {
            var page = new SorterPoolSetGridPage { DataContext = model };
            try
            {
                page.Measure(new Size(1100, 780)); page.Arrange(new Rect(0, 0, 1100, 780)); page.UpdateLayout();
                var header = Assert.IsType<RichTextBox>(page.FindName("HeaderText"));
                Assert.True(header.IsReadOnly);
                string? copied = null;
                DataObject.AddCopyingHandler(header, (_, e) =>
                {
                    e.CancelCommand(); // Inspect the copy payload without changing the system clipboard.
                    copied = e.DataObject.GetData(DataFormats.UnicodeText) as string;
                });
                var attributes = header.Document.Blocks.FirstBlock!;
                header.Selection.Select(attributes.ContentStart, attributes.ContentEnd);
                header.Copy();
                Assert.Equal("Repl 8", copied);
                header.SelectAll();
                header.Copy();
                Assert.Equal($"Repl 8\r\n{model.GridContext} {Path.GetFileName(path)}", copied?.TrimEnd());
                columns.SetVisible([ExecutionColumnId.File("File name")], false);
                header.SelectAll();
                header.Copy();
                Assert.Equal($"Repl 8\r\n{model.GridContext}", copied?.TrimEnd());
            }
            finally { page.DataContext = null; }
        });
    }

    [Fact]
    public void Grid_panes_highlight_only_the_pane_with_mouse_or_keyboard_focus() => GridDispatcher(async () =>
    {
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(temporary.FullName, Save(Store(), Summary(0, 5)));
        var page = new SorterPoolSetGridPage { DataContext = model };
        var window = new Window { Content = page, Width = 1100, Height = 780, Left = -10000, Top = -10000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            model.StopHistoryMonitoring(stopGridLoading: false);
            window.UpdateLayout();
            var panes = new[] { "HeatMapPane", "HistogramPane", "HeatMapLowerPane", "HistogramLowerPane" }
                .Select(name => (Border)page.FindName(name)).ToArray();
            void AssertSelected(Border? active)
            {
                foreach (var pane in panes)
                    Assert.Same(page.FindResource(pane == active ? "Workspace.Focus" : "Workspace.StrokeSubtle"), pane.BorderBrush);
            }
            void Click(UIElement element, bool handled = false) =>
                element.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = Mouse.MouseDownEvent, Handled = handled });

            foreach (var pane in panes)
            {
                Assert.True(KeyboardNavigation.GetIsTabStop(pane));
                Click(pane);
                Assert.Same(pane, Keyboard.FocusedElement);
                AssertSelected(pane);
            }

            var histogram = (SorterBinMovie)page.FindName("sorterBinMovie");
            Click((EvolutionPlot)histogram.FindName("HistogramPlot"), handled: true);
            AssertSelected(panes[1]);
            var selector = (ComboBox)((ToroidalLatticeView)page.FindName("PoolLatticeView")).FindName("MetricSelector");
            Assert.True(panes[0].Focus());
            Assert.True(panes[0].MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)));
            Assert.Same(selector, Keyboard.FocusedElement);
            Click(selector, handled: true);
            Assert.True(selector.IsKeyboardFocused);
            AssertSelected(panes[0]);

            foreach (var pane in panes.Skip(1).Append(panes[0]))
            {
                var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(page)!, 0, Key.F6)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                Keyboard.FocusedElement.RaiseEvent(key);
                Assert.True(key.Handled);
                Assert.Same(pane, Keyboard.FocusedElement);
                AssertSelected(pane);
            }
            Assert.True(((RichTextBox)page.FindName("HeaderText")).Focus());
            AssertSelected(null);
        }
        finally { page.DataContext = null; window.Close(); }
    });

    [Fact]
    public async Task Grid_page_places_heat_map_left_and_histogram_right_without_browser_or_provenance()
    {
        var lattice = SorterPoolLattice.create([16, 16], MapModule.OfSeq(Enumerable.Range(0, 256)
            .Select(index => Tuple.Create(PoolId(index), latticePoint.create([index % 16, index / 16])))));
        var rows = new[] { 0, 4, 8 }.SelectMany(generation => Enumerable.Range(0, 256).Select(pool =>
        {
            var ce = 42 + (pool + generation) % 12;
            var stage = 8 + (pool / 16 + generation) % 8;
            return new sgdPoolStatistics {
                Generation = generation, PoolIndex = pool, PoolId = PoolId(pool), MemberCount = 4,
                SuccessfulCount = 4, SuccessFraction = 1, RawCeLength = 100, MinimumCeLength = ce, MeanCeLength = ce + .5,
                MinimumStageLength = stage, MeanStageLength = stage + .25, MinimumScore = ce + stage * 1.1, MeanScore = ce + stage * 1.1 + .5,
                SuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([new(ce, stage, 4)]),
                UnsuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([])
            };
        })).ToArray();
        var store = new SortopiaFileDb(Path.Combine(temporary.FullName, "16x16-psz-4"), new Guid("00000000-0000-0000-0000-000000000123"));
        var path = Save(store, new(TestsId, rows, FSharpOption<sorterPoolLattice>.Some(lattice)), functionName: "sorter-sgd.toroidal-scan.msuf4.simple");
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(temporary.FullName, path);
        Assert.Empty(model.Error);
        Sta(() =>
        {
            var errors = new BindingErrors();
            PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
            var page = new SorterPoolSetGridPage { DataContext = model };
            try
            {
                page.Measure(new Size(1100, 780)); page.Arrange(new Rect(0, 0, 1100, 780)); page.UpdateLayout();
                Assert.Null(page.FindName("PageTitle"));
                var map = (ToroidalLatticeView)page.FindName("PoolLatticeView");
                var histogram = (SorterBinMovie)page.FindName("sorterBinMovie");
                Assert.Same(model.Lattice, map.DataContext); Assert.Same(model.BinMovie, histogram.DataContext);
                Assert.Equal(Visibility.Visible, map.Visibility); Assert.Equal(Visibility.Visible, histogram.Visibility);
                Assert.True(map.TranslatePoint(new Point(), page).X + map.ActualWidth < histogram.TranslatePoint(new Point(), page).X);
                Assert.True(map.ActualWidth >= 390); Assert.True(histogram.ActualWidth >= 360);
                Assert.False(map.ShowPlaybackControls); Assert.False(histogram.ShowPlaybackControls);
                var playback = (Border)page.FindName("SharedPlayback");
                var slider = (Slider)page.FindName("SharedGenerationSlider");
                Assert.Same(model.Lattice, slider.DataContext);
                foreach (var name in new[] { "HeatMapPane", "HistogramPane" })
                {
                    var pane = (Border)page.FindName(name);
                    Assert.True(playback.TranslatePoint(new Point(), page).Y >= pane.TranslatePoint(new Point(0, pane.ActualHeight), page).Y);
                }
                // Offscreen controls have IsVisible == false; collapsed timelines receive no layout space.
                var sliders = Descendants(page).OfType<Slider>().Where(control => control.ActualWidth > 0).ToArray();
                Assert.Same(slider, Assert.Single(sliders, control => control.Name is not ("MinimumSaturationSlider" or "MaximumSaturationSlider")));
                Assert.Equal(2, sliders.Count(control => control.Name == "MinimumSaturationSlider"));
                Assert.Equal(2, sliders.Count(control => control.Name == "MaximumSaturationSlider"));
                var mapModel = model.Lattice!;
                var movie = model.BinMovie!;
                var gridLegend = (GradientLegend)map.FindName("ColorLegend");
                var histogramLegend = (GradientLegend)histogram.FindName("ColorLegend");
                var plot = (EvolutionPlot)histogram.FindName("HistogramPlot");
                Assert.Equal(new Rect(8, 42, 7, 11), plot.AllBufferBounds);
                foreach (var legend in new[] { gridLegend, histogramLegend })
                {
                    Assert.True(legend.ActualWidth > 0);
                    var bar = Assert.Single(Descendants(legend).OfType<Border>(), border => border.Height == 10);
                    Assert.Same(SpectralPalette.Gradient, bar.Background);
                }
                var scalePanel = (StackPanel)((ComboBox)map.FindName("ColorScaleSelector")).Parent;
                Assert.Equal(Visibility.Collapsed, scalePanel.Visibility);
                Assert.Equal(0, scalePanel.DesiredSize.Width);
                Assert.Equal(Visibility.Collapsed, ((ItemsControl)map.FindName("ColorLegendSteps")).Visibility);
                Assert.Equal(("42", "53"), (gridLegend.MinimumLabel, gridLegend.MaximumLabel));
                Assert.Equal(("8", "12"), (histogramLegend.MinimumLabel, histogramLegend.MaximumLabel));
                DragMinimumCutoff(gridLegend, .25);
                Assert.Equal(0, plot.MinimumSaturation);
                DragMinimumCutoff(histogramLegend, .75);
                Assert.Equal(.25, mapModel.LegendScale.MinimumSaturation, 6);
                Assert.Equal(.75, plot.MinimumSaturation, 6);
                DragMinimumCutoff(gridLegend, 0);
                DragMinimumCutoff(histogramLegend, 0);
                Assert.Same(SpectralPalette.Shades[0], mapModel.ColorFor(42).Fill);
                Assert.Same(SpectralPalette.Shades[^1], mapModel.ColorFor(53).Fill);
                DragLegendThumb(gridLegend, "MaximumSaturationSlider", .65);
                Assert.Equal(1, plot.MaximumSaturation);
                DragLegendThumb(histogramLegend, "MaximumSaturationSlider", .8);
                Assert.Equal(.65, mapModel.LegendScale.MaximumSaturation, 6);
                Assert.Equal(.8, plot.MaximumSaturation, 6);
                Assert.NotEqual(Colors.Red, mapModel.ColorFor(49).Fill.Color);
                Assert.Equal(Colors.Red, mapModel.ColorFor(50).Fill.Color);
                AssertLegendTicks(gridLegend, Enumerable.Range(43, 10).Select(value =>
                    (value.ToString(), (value - 42) / 11d)).ToArray());
                AssertLegendTicks(histogramLegend, ("9", Math.Log(9d / 8) / Math.Log(1.5)),
                    ("10", Math.Log(10d / 8) / Math.Log(1.5)), ("11", Math.Log(11d / 8) / Math.Log(1.5)));
                void CapturePreview(string variable)
                {
                    if (Environment.GetEnvironmentVariable(variable) is not { Length: > 0 } output) return;
                    var bitmap = new RenderTargetBitmap(1100, 780, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(page);
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var file = File.Create(output); encoder.Save(file);
                }
                CapturePreview("SORTOPIA_GRID_SCREENSHOT");
                var diagram = (ToroidalLatticeDiagram)map.FindName("LatticeDiagram");
                var clear = (Button)map.FindName("ClearRegionButton");
                var zoom = (ComboBox)map.FindName("ZoomSelector");
                Assert.False(clear.IsEnabled);
                Assert.True(clear.TranslatePoint(new Point(), zoom).X >= zoom.ActualWidth);
                var start = diagram.CellBounds(mapModel.At(11, 12)!);
                var end = diagram.CellBounds(mapModel.At(4, 3)!);
                var original = movie.Visits;
                Assert.True(diagram.BeginSelection(new Point(start.Left + 2, start.Top + 2)));
                var finish = new Point(end.Left + 2, end.Top + 2);
                diagram.PreviewSelection(finish);
                Assert.Same(original, movie.Visits);
                diagram.EndSelection(finish);
                page.UpdateLayout();
                Assert.Equal(new Int32Rect(4, 3, 8, 10), mapModel.SelectedRegion);
                Assert.True(clear.IsEnabled);
                Assert.Equal("Selected region", movie.SelectedPool.Label);
                Assert.Equal(8 * 10 * 4, movie.Visits.Counts.Values.Sum());
                Assert.Equal(("8", "12"), (histogramLegend.MinimumLabel, histogramLegend.MaximumLabel));
                Assert.Equal(new Rect(8, 42, 7, 11), plot.AllBufferBounds);
                Assert.Same(movie.Visits, plot.Visits);
                CapturePreview("SORTOPIA_GRID_REGION_SCREENSHOT");
                // Grab away from the corner and verify the bound plot before mouse-up.
                Point Center(int x, int y)
                {
                    var rect = diagram.CellBounds(mapModel.At(x, y)!);
                    return new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
                }
                var beforeMove = movie.Visits;
                var poolOptions = movie.PoolOptions;
                Assert.True(diagram.BeginSelection(Center(7, 5)));
                var destination = Center(5, 8);
                diagram.PreviewSelection(destination);
                page.UpdateLayout();
                Assert.Equal(new Int32Rect(2, 6, 8, 10), mapModel.SelectedRegion);
                Assert.NotSame(beforeMove, plot.Visits);
                Assert.Same(movie.Visits, plot.Visits);
                Assert.Same(poolOptions, movie.PoolOptions);
                Assert.Equal(8 * 10 * 4, plot.Visits.Counts.Values.Sum());
                Assert.Equal("Selected region", movie.SelectedPool.Label);
                var moved = movie.Visits;
                diagram.PreviewSelection(destination + new Vector(1, 0));
                diagram.EndSelection(destination);
                Assert.Same(moved, plot.Visits);
                Assert.Null(mapModel.SelectedCell);
                CapturePreview("SORTOPIA_GRID_MOVED_SCREENSHOT");
                // The top of the selection touches the map boundary. Grab the corner from the margin.
                var corner = diagram.CellBounds(mapModel.At(9, 15)!).TopRight;
                var resizeStart = corner + new Vector(2, -2);
                var resizeEnd = diagram.CellBounds(mapModel.At(12, 12)!).TopRight + new Vector(2, -2);
                Assert.True(diagram.BeginSelection(resizeStart));
                diagram.PreviewSelection(resizeEnd);
                page.UpdateLayout();
                Assert.Equal(new Int32Rect(2, 6, 11, 7), mapModel.SelectedRegion);
                Assert.Equal(11 * 7 * 4, plot.Visits.Counts.Values.Sum());
                Assert.Equal(new Rect(8, 42, 7, 11), plot.AllBufferBounds);
                Assert.Same(poolOptions, movie.PoolOptions);
                CapturePreview("SORTOPIA_GRID_RESIZED_SCREENSHOT");
                diagram.EndSelection(resizeEnd);
                clear.Command.Execute(null);
                page.UpdateLayout();
                Assert.False(clear.IsEnabled);
                Assert.Null(mapModel.SelectedRegion);
                Assert.Equal("All pools", movie.SelectedPool.Label);
                Assert.Same(original, movie.Visits);
                mapModel.SelectedMetric = mapModel.Metrics[2];
                page.UpdateLayout();
                Assert.Equal(("8", "15"), (gridLegend.MinimumLabel, gridLegend.MaximumLabel));
                mapModel.SelectedMetric = mapModel.Metrics[1];
                page.UpdateLayout();
                Assert.Equal((42.5.ToString("F2"), 53.5.ToString("F2")), (gridLegend.MinimumLabel, gridLegend.MaximumLabel));
                AssertDecimalTicks(gridLegend, 42.5, 53.5);
                mapModel.SelectedMetric = mapModel.Metrics[0];
                var poolSelector = (ComboBox)histogram.FindName("PoolSelector");
                Assert.Null(Assert.Single(poolSelector.Items.Cast<HistogramPoolOption>()).Index);
                mapModel.SelectPoolCommand.Execute(mapModel.At(1, 1));
                Assert.Equal(17, movie.SelectedPool.Index);
                page.UpdateLayout();
                Assert.Equal(("8", "12"), (histogramLegend.MinimumLabel, histogramLegend.MaximumLabel));
                AssertLegendTicks(histogramLegend, ("9", Math.Log(9d / 8) / Math.Log(1.5)),
                    ("10", Math.Log(10d / 8) / Math.Log(1.5)), ("11", Math.Log(11d / 8) / Math.Log(1.5)));
                Assert.Equal(new Rect(8, 42, 7, 11), plot.AllBufferBounds);
                Assert.Equal(new Rect(9, 47, 0, 0), plot.Visits.Bounds);
                CapturePreview("SORTOPIA_GRID_POOL_SCREENSHOT");
                Assert.Equal(new int?[] { null, 17 }, poolSelector.Items.Cast<HistogramPoolOption>().Select(pool => pool.Index));
                Assert.Equal(4, movie.Visits.Counts.Values.Sum());
                ((ComboBox)page.FindName("SharedGenerationSelector")).SelectedItem = 4;
                Assert.Equal(4, mapModel.SelectedGeneration); Assert.Equal(4, movie.SelectedGeneration);
                Assert.Equal(4, movie.Visits.Counts[new Point(13, 51)]);
                slider.Value = 2;
                Assert.Equal(8, mapModel.SelectedGeneration); Assert.Equal(8, movie.SelectedGeneration);
                mapModel.SelectPoolCommand.Execute(mapModel.At(1, 0));
                Assert.Equal(new int?[] { null, 1 }, poolSelector.Items.Cast<HistogramPoolOption>().Select(pool => pool.Index));
                Assert.Same(movie.SelectedPool, poolSelector.SelectedItem);
                Assert.Equal(PoolId(1), mapModel.SelectedCell!.Id);
                var play = (Button)page.FindName("SharedPlayPauseButton");
                play.Command.Execute(null);
                Assert.True(mapModel.IsPlaying); Assert.False(movie.IsPlaying); // Only one clock runs.
                Assert.Equal(0, mapModel.SelectedGeneration); Assert.Equal(0, movie.SelectedGeneration);
                ((ComboBox)page.FindName("SharedPlaybackSpeedSelector")).SelectedItem = 4d;
                Assert.Equal(4, mapModel.PlaybackSpeed); Assert.True(mapModel.IsPlaying);
                mapModel.AdvanceFrame();
                Assert.Equal(4, mapModel.SelectedGeneration); Assert.Equal(4, movie.SelectedGeneration);
                play.Command.Execute(null);
                Assert.False(mapModel.IsPlaying);
                mapModel.AdvanceFrame();
                Assert.Equal(4, movie.SelectedGeneration);
                var readout = (TextBlock)page.FindName("SelectedBinSummary");
                Assert.StartsWith("Select a bin", readout.Text);
                var trackedBin = Assert.Single(movie.Visits.Counts).Key;
                movie.SelectBinCommand.Execute(trackedBin);
                Assert.Equal(PoolId(1), Assert.Single(mapModel.HighlightedPoolIds!));
                Assert.Equal("CE 47  ·  Stages 12  ·  Bin count 4  ·  Highlighted pools 1", readout.Text);
                mapModel.PreviousCommand.Execute(null);
                Assert.Equal(0, movie.SelectedGeneration);
                Assert.Equal(new Rect(8, 42, 7, 11), plot.AllBufferBounds);
                Assert.Equal(new Rect(8, 43, 0, 0), plot.Visits.Bounds);
                Assert.Equal(trackedBin, plot.SelectedPosition);
                Assert.Null(mapModel.HighlightedPoolIds);
                Assert.Equal("CE 47  ·  Stages 12  ·  Bin count 0  ·  Highlighted pools 0", readout.Text);
                mapModel.NextCommand.Execute(null);
                Assert.Equal(4, movie.SelectedGeneration);
                Assert.Equal(PoolId(1), Assert.Single(mapModel.HighlightedPoolIds!));
                play.Command.Execute(null); mapModel.AdvanceFrame();
                Assert.Equal(8, movie.SelectedGeneration); Assert.False(mapModel.IsPlaying);
                Assert.Equal(trackedBin, plot.SelectedPosition);
                Assert.Null(mapModel.HighlightedPoolIds);
                Assert.Equal("CE 47  ·  Stages 12  ·  Bin count 0  ·  Highlighted pools 0", readout.Text);
                play.Command.Execute(null); slider.Value = 1;
                Assert.Equal(4, movie.SelectedGeneration); Assert.False(mapModel.IsPlaying);
                Assert.Equal(trackedBin, plot.SelectedPosition);
                Assert.Equal(PoolId(1), Assert.Single(mapModel.HighlightedPoolIds!));
                Assert.Equal("CE 47  ·  Stages 12  ·  Bin count 4  ·  Highlighted pools 1", readout.Text);
                poolSelector.SelectedItem = movie.PoolOptions[0];
                Assert.Null(plot.SelectedPosition);
                Assert.Null(mapModel.HighlightedPoolIds);
                Assert.StartsWith("Select a bin", readout.Text);
                Assert.Equal(PoolId(1), mapModel.SelectedCell!.Id); Assert.Equal(1024, movie.Visits.Counts.Values.Sum());
                Assert.Equal(new int?[] { null, 1 }, poolSelector.Items.Cast<HistogramPoolOption>().Select(pool => pool.Index));
                poolSelector.SelectedItem = movie.PoolOptions[1];
                Assert.Equal(4, movie.Visits.Counts.Values.Sum());
                mapModel.SelectPoolCommand.Execute(mapModel.At(1, 1));
                page.UpdateLayout();
                var descendants = Descendants(page).ToArray();
                Assert.DoesNotContain(descendants, item => item is DataGrid or TreeView or Expander);
                Assert.DoesNotContain(descendants.OfType<TextBlock>(), text => text.Text == "Producing run");
                Assert.DoesNotContain(descendants.OfType<Button>(), button => button.Command == model.BrowseCommand);
                Assert.Equal(.65, mapModel.LegendScale.MaximumSaturation, 6);
                Assert.Equal(.8, plot.MaximumSaturation, 6);
                AssertGridResizingAndZoom(page, model);
                Assert.Empty(errors.Messages);
            }
            finally { page.DataContext = null; PresentationTraceSources.DataBindingSource.Listeners.Remove(errors); }
        });
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public async Task Grid_dividers_can_drag_to_either_edge_and_back_after_maximizing(double scale)
    {
        var path = Save(Store(), Summary(0, 5), functionName: "sorter-sgd.toroidal.msuf4.simple");
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(temporary.FullName, path);
        Sta(() =>
        {
            var page = new SorterPoolSetGridPage { DataContext = model, UseLayoutRounding = true };
            VisualTreeHelper.SetRootDpi(page, new DpiScale(scale, scale));
            var left = (Grid)page.FindName("HeatMapSections");
            var right = (Grid)page.FindName("HistogramSections");
            void Resize(double width, double height)
            {
                page.Measure(new Size(width, height));
                page.Arrange(new Rect(0, 0, width, height));
                page.UpdateLayout();
            }
            void Drag(GridSplitter splitter, double distance)
            {
                var horizontal = splitter.ResizeDirection == GridResizeDirection.Rows;
                var thickness = horizontal ? splitter.ActualHeight : splitter.ActualWidth;
                Assert.True(thickness >= 10);
                var grip = Assert.IsType<Border>(splitter.Template.FindName("Grip", splitter));
                Assert.Equal(2, horizontal ? grip.Height : grip.Width);
                Assert.Equal(40, horizontal ? grip.Width : grip.Height);
                var surface = Assert.IsType<Border>(VisualTreeHelper.GetParent(grip));
                Assert.Equal(0, Assert.IsType<SolidColorBrush>(surface.Background).Color.A);
                // The transparent margins on both sides of the thin line must still accept drags.
                foreach (var offset in new[] { 1, thickness / 2, thickness - 1 })
                {
                    var grab = horizontal ? new Point(splitter.ActualWidth / 2, offset) : new Point(offset, splitter.ActualHeight / 2);
                    var hit = VisualTreeHelper.HitTest(page, splitter.TranslatePoint(grab, page))?.VisualHit;
                    Assert.True(hit == splitter || hit != null && splitter.IsAncestorOf(hit));
                }
                var x = horizontal ? 0 : distance;
                var y = horizontal ? distance : 0;
                var start = splitter.TranslatePoint(new Point(), page);
                splitter.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                foreach (var part in new[] { 0.25, 0.5, 1.0 })
                {
                    splitter.RaiseEvent(new DragDeltaEventArgs(x * part, y * part) { RoutedEvent = Thumb.DragDeltaEvent });
                    page.UpdateLayout();
                    // Only the guide moves until release, even on a large, expensive plot.
                    Assert.Equal(start, splitter.TranslatePoint(new Point(), page));
                }
                splitter.RaiseEvent(new DragCompletedEventArgs(x, y, false) { RoutedEvent = Thumb.DragCompletedEvent });
                page.UpdateLayout();
            }

            Resize(1100, 780);
            var columns = Assert.Single(Descendants(page).OfType<GridSplitter>(), s => s.ResizeDirection == GridResizeDirection.Columns);
            foreach (var size in new[] { new Size(1920, 1080), new Size(1001, 721) })
            {
                Resize(size.Width, size.Height);
                var initialWidth = left.ActualWidth;
                Drag(columns, -size.Width);
                Assert.InRange(left.ActualWidth, 1, 100);
                Drag(columns, size.Width);
                Assert.InRange(right.ActualWidth, 1, 100);
                Drag(columns, initialWidth - left.ActualWidth);
                Assert.InRange(Math.Abs(left.ActualWidth - initialWidth), 0, 1);
                foreach (var (current, other) in new[] { (left, right), (right, left) })
                {
                    var divider = Assert.Single(current.Children.OfType<GridSplitter>());
                    var originalHeight = current.RowDefinitions[0].ActualHeight;
                    var otherHeight = other.RowDefinitions[0].ActualHeight;
                    Drag(divider, size.Height);
                    Assert.InRange(current.RowDefinitions[2].ActualHeight, 1, 80);
                    Drag(divider, -size.Height);
                    Assert.InRange(current.RowDefinitions[0].ActualHeight, 1, 80);
                    Drag(divider, originalHeight - current.RowDefinitions[0].ActualHeight);
                    Assert.InRange(Math.Abs(current.RowDefinitions[0].ActualHeight - originalHeight), 0, 1);
                    Assert.Equal(otherHeight, other.RowDefinitions[0].ActualHeight);
                }
            }
            page.DataContext = null;
        });
    }

    [Fact]
    public void Grid_restores_both_legend_thumbs_when_navigation_replaces_the_charts() => GridDispatcher(async () =>
    {
        var store = Store();
        var summary = Summary(0, 5);
        foreach (var row in summary.Rows)
        {
            row.SuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([new(40, 7, 8), new(50, 9, 24)]);
            row.UnsuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([]);
        }
        var first = Save(store, summary);
        var second = Save(store, summary, repl: 1);
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenRootAsync(temporary.FullName);
        async Task Visit(string path, double gridPosition, double histogramPosition, bool adjust = false)
        {
            await model.InspectAsync(new(WorkspaceFileInspection.entry(path)));
            Assert.True(model.IsGridViewer);
            var page = new SorterPoolSetGridPage { DataContext = model };
            page.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            page.Measure(new Size(1100, 780));
            page.Arrange(new Rect(0, 0, 1100, 780));
            page.UpdateLayout();
            var map = (ToroidalLatticeView)page.FindName("PoolLatticeView");
            var movie = (SorterBinMovie)page.FindName("sorterBinMovie");
            var gridLegend = (GradientLegend)map.FindName("ColorLegend");
            var histogramLegend = (GradientLegend)movie.FindName("ColorLegend");
            Assert.Equal(gridPosition, ((Slider)gridLegend.FindName("MinimumSaturationSlider")).Value, 6);
            Assert.Equal(histogramPosition, ((Slider)histogramLegend.FindName("MinimumSaturationSlider")).Value, 6);
            Assert.Equal(adjust ? 1 : .65, ((Slider)gridLegend.FindName("MaximumSaturationSlider")).Value, 6);
            Assert.Equal(adjust ? 1 : .30, ((Slider)histogramLegend.FindName("MaximumSaturationSlider")).Value, 6);
            Assert.Equal(gridPosition, model.Lattice!.LegendScale.MinimumSaturation, 6);
            Assert.Equal(histogramPosition, ((EvolutionPlot)movie.FindName("HistogramPlot")).MinimumSaturation, 6);
            if (adjust)
            {
                DragMinimumCutoff(gridLegend, .25);
                DragMinimumCutoff(histogramLegend, .12);
                DragLegendThumb(gridLegend, "MaximumSaturationSlider", .65);
                DragLegendThumb(histogramLegend, "MaximumSaturationSlider", .30);
            }
            model.GridReturnCommand.Execute(null);
            page.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            page.DataContext = null;
        }
        await Visit(first, 0, 0, adjust: true);
        await Visit(first, .25, .12);
        await Visit(second, .25, .12);
        await Visit(first, .25, .12);
    });

    [Fact]
    public void Grid_remembers_all_three_dividers_after_back_and_reopen()
    {
        var path = Save(Store(), Summary(0, 5));
        WpfTestThread.RunWithDispatcher(async () =>
        {
            using var model = new FileInspectorPageViewModel(() => { }, _ => null);
            await model.OpenRootAsync(temporary.FullName);
            async Task<SorterPoolSetGridPage> Open()
            {
                await model.InspectAsync(new(WorkspaceFileInspection.entry(path)));
                Assert.True(model.IsGridViewer);
                var page = new SorterPoolSetGridPage { DataContext = model, UseLayoutRounding = true };
                page.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                return page;
            }
            void Back(SorterPoolSetGridPage page)
            {
                model.GridReturnCommand.Execute(null);
                Assert.False(model.IsGridViewer);
                page.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                page.DataContext = null;
            }
            static (double Width, double LeftHeight, double RightHeight) Layout(SorterPoolSetGridPage page, double width, double height)
            {
                page.Measure(new Size(width, height));
                page.Arrange(new Rect(0, 0, width, height));
                page.UpdateLayout();
                var left = (Grid)page.FindName("HeatMapSections");
                var right = (Grid)page.FindName("HistogramSections");
                return (left.ActualWidth, left.RowDefinitions[0].ActualHeight, right.RowDefinitions[0].ActualHeight);
            }
            static void AssertPositions((double Width, double LeftHeight, double RightHeight) expected,
                (double Width, double LeftHeight, double RightHeight) actual)
            {
                // WPF may round a star-sized pane to the adjacent pixel at fractional display scales.
                Assert.InRange(Math.Abs(expected.Width - actual.Width), 0, 1);
                Assert.InRange(Math.Abs(expected.LeftHeight - actual.LeftHeight), 0, 1);
                Assert.InRange(Math.Abs(expected.RightHeight - actual.RightHeight), 0, 1);
            }

            var first = await Open();
            var initial = Layout(first, 1100, 780);
            var left = (Grid)first.FindName("HeatMapSections");
            var right = (Grid)first.FindName("HistogramSections");
            DragDivider(Assert.Single(Descendants(first).OfType<GridSplitter>(), s => s.ResizeDirection == GridResizeDirection.Columns), 90, 0);
            DragDivider(Assert.Single(left.Children.OfType<GridSplitter>()), 0, -35);
            DragDivider(Assert.Single(right.Children.OfType<GridSplitter>()), 0, 55);
            var chosen = Layout(first, 1100, 780);
            AssertPositions((initial.Width + 90, initial.LeftHeight - 35, initial.RightHeight + 55), chosen);
            var larger = Layout(first, 1600, 1000);
            Back(first);
            var weights = Assert.IsType<GridPaneLayout>(model.PaneLayout);

            var reopened = await Open();
            AssertPositions(chosen, Layout(reopened, 1100, 780));
            AssertPositions(larger, Layout(reopened, 1600, 1000));
            Back(reopened);
            Assert.Equal(weights, model.PaneLayout);
        });
    }

    private static void DragDivider(GridSplitter splitter, double x, double y)
    {
        splitter.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        splitter.RaiseEvent(new DragDeltaEventArgs(x, y) { RoutedEvent = Thumb.DragDeltaEvent });
        splitter.RaiseEvent(new DragCompletedEventArgs(x, y, false) { RoutedEvent = Thumb.DragCompletedEvent });
        splitter.UpdateLayout();
    }

    private static TextBlock[] VisibleTickLabels(GradientLegend legend) =>
        Descendants((ItemsControl)legend.FindName("ValueLabels")).OfType<ContentPresenter>()
            .Where(item => item.Content is LegendTick && item.Visibility == Visibility.Visible)
            .Select(item => Assert.Single(Descendants(item).OfType<TextBlock>())).ToArray();

    private static void AssertLegendTicks(GradientLegend legend, params (string Label, double Position)[] expected)
    {
        var bar = (Border)legend.FindName("ColorBar");
        TextBlock Endpoint(string name) => Assert.Single(Descendants((ContentPresenter)legend.FindName(name)).OfType<TextBlock>());
        TextBlock[] labels = [Endpoint("FirstTick"), .. VisibleTickLabels(legend), Endpoint("LastTick")];
        expected = [(legend.MinimumLabel, 0), .. expected, (legend.MaximumLabel, 1)];
        Assert.Equal(expected.Select(tick => tick.Label), labels.Select(label => label.Text));
        for (var i = 0; i < labels.Length; i++)
        {
            var label = labels[i];
            var center = label.TranslatePoint(new Point(label.ActualWidth / 2, 0), bar);
            Assert.True(center.Y >= bar.ActualHeight);
            Assert.InRange(Math.Abs(center.X - bar.ActualWidth * expected[i].Position), 0, 1.5);
            Assert.InRange(Math.Abs(label.TranslatePoint(new Point(), labels[0]).Y), 0, 1);
            Assert.InRange(label.TranslatePoint(new Point(), legend).X, -1, legend.ActualWidth - label.ActualWidth + 1);
            if (i > 0)
                Assert.True(labels[i - 1].TranslatePoint(new Point(labels[i - 1].ActualWidth, 0), label).X < 0);
        }
    }

    private static void AssertDecimalTicks(GradientLegend legend, double minimum, double maximum)
    {
        var values = VisibleTickLabels(legend).Select(label => double.Parse(label.Text)).ToArray();
        Assert.True(values.Length > 3);
        Assert.Equal(values.Distinct().Order(), values);
        AssertLegendTicks(legend, values.Select(value =>
            (value.ToString("F2"), (value - minimum) / (maximum - minimum))).ToArray());
    }

    private static Slider DragLegendThumb(GradientLegend legend, string name, double target)
    {
        var slider = (Slider)legend.FindName(name);
        var track = Assert.Single(Descendants(slider).OfType<Track>());
        var thumb = track.Thumb;
        var dx = (target - slider.Value) * (track.ActualWidth - thumb.ActualWidth) / (slider.Maximum - slider.Minimum);
        thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        thumb.RaiseEvent(new DragDeltaEventArgs(dx, 0) { RoutedEvent = Thumb.DragDeltaEvent });
        thumb.RaiseEvent(new DragCompletedEventArgs(dx, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
        slider.UpdateLayout();
        Assert.Equal(target, slider.Value, 5);
        var bar = Assert.Single(Descendants(legend).OfType<Border>(), b => b.Height == 10);
        var center = thumb.TranslatePoint(new Point(thumb.ActualWidth / 2, 0), bar);
        Assert.InRange(Math.Abs(center.X - bar.ActualWidth * target), 0, 1.5);
        return slider;
    }

    private static Slider DragMinimumCutoff(GradientLegend legend, double target)
    {
        var slider = DragLegendThumb(legend, "MinimumSaturationSlider", target);
        var bar = Assert.Single(Descendants(legend).OfType<Border>(), b => b.Height == 10);
        var gradient = Assert.IsType<LinearGradientBrush>(bar.Background);
        var green = Assert.Single(gradient.GradientStops, stop => stop.Color == Colors.Lime);
        var maximum = ((Slider)legend.FindName("MaximumSaturationSlider")).Value;
        Assert.Equal((target + maximum) / 2, green.Offset, 6);
        return slider;
    }

    private static void AssertGridResizingAndZoom(SorterPoolSetGridPage page, FileInspectorPageViewModel model)
    {
        var map = (ToroidalLatticeView)page.FindName("PoolLatticeView");
        var histogram = (SorterBinMovie)page.FindName("sorterBinMovie");
        var diagram = (ToroidalLatticeDiagram)map.FindName("LatticeDiagram");
        var plot = (EvolutionPlot)histogram.FindName("HistogramPlot");
        var splitters = Descendants(page).OfType<GridSplitter>().ToArray();
        Assert.Single(splitters, splitter => splitter.ResizeDirection == GridResizeDirection.Columns);
        Assert.Equal(2, splitters.Count(splitter => splitter.ResizeDirection == GridResizeDirection.Rows));
        foreach (var name in new[] { "HeatMapLowerPane", "HistogramLowerPane" })
        {
            var empty = (Border)page.FindName(name);
            Assert.IsType<GridNetworkPane>(empty.Child);
            Assert.True(empty.ActualHeight > 0);
            var playback = (Border)page.FindName("SharedPlayback");
            Assert.True(empty.TranslatePoint(new Point(0, empty.ActualHeight), page).Y <= playback.TranslatePoint(new Point(), page).Y);
        }

        var originalMapHeight = diagram.ActualHeight;
        var originalHistogramHeight = plot.ActualHeight;
        page.Measure(new Size(1100, 1000)); page.Arrange(new Rect(0, 0, 1100, 1000)); page.UpdateLayout();
        Assert.True(diagram.ActualHeight > originalMapHeight + 100);
        Assert.True(plot.ActualHeight > originalHistogramHeight + 100);

        foreach (var (sectionsName, currentPlot, otherPlot) in new (string, FrameworkElement, FrameworkElement)[] {
            ("HeatMapSections", diagram, plot), ("HistogramSections", plot, diagram) })
        {
            var sections = (Grid)page.FindName(sectionsName);
            var splitter = Assert.Single(sections.Children.OfType<GridSplitter>());
            var height = currentPlot.ActualHeight;
            var otherHeight = otherPlot.ActualHeight;
            DragDivider(splitter, 0, 50);
            Assert.Equal(height + 50, currentPlot.ActualHeight, 1);
            Assert.Equal(otherHeight, otherPlot.ActualHeight, 1);
        }

        foreach (var view in new UserControl[] { map, histogram })
        {
            var viewport = (PlotViewport)view.FindName("PlotViewport");
            var selector = (ComboBox)view.FindName("ZoomSelector");
            var scroller = Assert.Single(Descendants(viewport).OfType<ScrollViewer>());
            var width = viewport.Plot!.ActualWidth;
            var height = viewport.Plot.ActualHeight;
            selector.SelectedItem = PlotViewport.ZoomLevels.Single(zoom => zoom.Factor == 2);
            page.UpdateLayout();
            Assert.Equal(2, viewport.SelectedZoom.Factor);
            Assert.True(viewport.Plot.ActualWidth > width * 1.8);
            Assert.True(viewport.Plot.ActualHeight > height * 1.8);
            Assert.True(scroller.ScrollableWidth > 0); Assert.True(scroller.ScrollableHeight > 0);
            scroller.ScrollToHorizontalOffset(90); scroller.ScrollToVerticalOffset(80); page.UpdateLayout();
            Assert.Equal(90, scroller.HorizontalOffset); Assert.Equal(80, scroller.VerticalOffset);
            if (view == map)
            {
                var cell = model.Lattice!.At(4, 4)!;
                var rect = diagram.CellBounds(cell);
                var position = diagram.TranslatePoint(new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2), viewport);
                Assert.Same(cell, diagram.NodeAt(viewport.TranslatePoint(position, diagram)));
                // The selection and shared generation survive zooming, scrolling, and resizing.
                Assert.Equal(PoolId(17), model.Lattice.SelectedCell!.Id);
                Assert.Equal(17, model.BinMovie!.SelectedPool.Index);
                Assert.Equal(4, model.Lattice.SelectedGeneration); Assert.Equal(4, model.BinMovie.SelectedGeneration);
            }
            selector.SelectedItem = PlotViewport.ZoomLevels[0]; page.UpdateLayout();
            Assert.Equal(width, viewport.Plot.ActualWidth, 1); Assert.Equal(height, viewport.Plot.ActualHeight, 1);
            Assert.Equal(0, scroller.HorizontalOffset); Assert.Equal(0, scroller.VerticalOffset);
            Assert.Equal(0, scroller.ScrollableWidth); Assert.Equal(0, scroller.ScrollableHeight);
        }

        // Narrow panes still keep their selectors and legends above the empty lower sections.
        page.Measure(new Size(900, 600)); page.Arrange(new Rect(0, 0, 900, 600)); page.UpdateLayout();
        foreach (var (view, paneName) in new (UserControl, string)[] { (map, "HeatMapPane"), (histogram, "HistogramPane") })
        {
            var pane = (Border)page.FindName(paneName);
            foreach (var control in Descendants(view).OfType<FrameworkElement>().Where(control => control is ComboBox or TextBlock && control.ActualHeight > 0))
                Assert.True(control.TranslatePoint(new Point(0, control.ActualHeight), pane).Y <= pane.ActualHeight);
        }
    }

    [Fact]
    public void Legend_ticks_fit_narrow_panes_and_skip_repeated_values_in_short_ranges() => Sta(() =>
    {
        var scale = new LegendColorScale(true);
        var legend = new GradientLegend { DataContext = new { LegendScale = scale }, MinimumLabel = "10", MaximumLabel = "30" };
        void Layout(double width)
        {
            legend.Measure(new Size(width, 60));
            legend.Arrange(new Rect(0, 0, width, legend.DesiredSize.Height));
            legend.UpdateLayout();
        }
        scale.SetRange(10, 30, integers: true);
        Layout(360);
        var height = legend.ActualHeight;
        var expected = Enumerable.Range(1, 9).Select(i => ((10 + 2 * i).ToString(), i / 10d)).ToArray();
        AssertLegendTicks(legend, expected);
        Layout(100);
        var labels = VisibleTickLabels(legend);
        Assert.InRange(labels.Length, 1, 2);
        AssertLegendTicks(legend, labels.Select(label => (label.Text, (int.Parse(label.Text) - 10) / 20d)).ToArray());
        Layout(360);
        AssertLegendTicks(legend, expected);
        Layout(720);
        AssertLegendTicks(legend, Enumerable.Range(1, 19).Select(i => ((10 + i).ToString(), i / 20d)).ToArray());
        legend.MaximumLabel = "12";
        scale.SetRange(10, 12, integers: true);
        Layout(360);
        AssertLegendTicks(legend, ("11", .5));
        legend.MaximumLabel = "11";
        scale.SetRange(10, 11, integers: true);
        Layout(360);
        AssertLegendTicks(legend);
        Assert.Equal(height, legend.ActualHeight);
        scale.SetRange(10, 11, integers: false);
        Layout(360);
        AssertDecimalTicks(legend, 10, 11);
        legend.MinimumLabel = "9";
        legend.MaximumLabel = "123456";
        scale.SetRange(9, 123456, integers: true);
        Layout(90);
        AssertLegendTicks(legend);
        legend.DataContext = new { LegendScale = new LegendColorScale(false) };
        Layout(360);
        AssertLegendTicks(legend);
    });

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Average_length_legends_keep_decimal_ticks_even_for_whole_number_frames(int metric) => Sta(() =>
    {
        var summary = Summary(0, 10);
        foreach (var row in summary.Rows)
        {
            var value = 10d + (row.PoolIndex == 0 ? 0 : 1) + (row.Generation == 0 ? 0 : .25);
            row.MeanCeLength = value;
            row.MeanStageLength = value;
        }
        using var model = ToroidalLatticeViewModel.FromHistory(PoolSummaryFrames.Create(summary), gridLegend: new(true));
        var view = new ToroidalLatticeView { DataContext = model, ShowDetails = false, ShowPlaybackControls = false };
        var legend = (GradientLegend)view.FindName("ColorLegend");
        model.SelectedMetric = model.Metrics[metric];
        foreach (var generation in new[] { 0, 10, 0 })
        {
            model.SelectedGeneration = generation;
            view.Measure(new Size(600, 400));
            view.Arrange(new Rect(0, 0, 600, 400));
            view.UpdateLayout();
            Assert.Equal((10.25.ToString("F2"), 11.25.ToString("F2")), (legend.MinimumLabel, legend.MaximumLabel));
            AssertDecimalTicks(legend, 10.25, 11.25);
            Assert.Contains(VisibleTickLabels(legend), label => !double.IsInteger(double.Parse(label.Text)));
        }
    });

    [Fact]
    public void Saturation_cutoffs_reserve_pure_blue_and_red_and_stretch_the_palette_between_them() => Sta(() =>
    {
        using var model = ToroidalLatticeViewModel.FromHistory(PoolSummaryFrames.Create(Summary(0, 20)), gridLegend: new(true));
        var view = new ToroidalLatticeView { DataContext = model, ShowDetails = false, ShowPlaybackControls = false };
        view.Measure(new Size(600, 400));
        view.Arrange(new Rect(0, 0, 600, 400));
        view.UpdateLayout();
        var legend = (GradientLegend)view.FindName("ColorLegend");
        var original = model.Cells;
        var high = DragLegendThumb(legend, "MaximumSaturationSlider", .75);
        var low = DragMinimumCutoff(legend, .25);
        Assert.Same(original, model.Cells);
        Assert.Contains("35", Assert.IsType<string>(low.Tag));
        Assert.Contains("45", Assert.IsType<string>(high.Tag));
        Assert.Equal(Colors.Blue, model.ColorFor(10).Fill.Color);
        Assert.Equal(Colors.Blue, model.ColorFor(35).Fill.Color);
        Assert.NotEqual(Colors.Blue, model.ColorFor(35.001).Fill.Color);
        Assert.Equal(Colors.Cyan, model.ColorFor(37.5).Fill.Color);
        Assert.Equal(Colors.Lime, model.ColorFor(40).Fill.Color);
        Assert.Equal(Colors.Yellow, model.ColorFor(42.5).Fill.Color);
        Assert.NotEqual(Colors.Red, model.ColorFor(44.999).Fill.Color);
        Assert.Equal(Colors.Red, model.ColorFor(45).Fill.Color);
        Assert.Equal(Colors.Red, model.ColorFor(50).Fill.Color);
        var stops = model.LegendScale.Gradient.GradientStops;
        Assert.Equal((0d, Colors.Blue), (stops[0].Offset, stops[0].Color));
        Assert.Equal((.25, Colors.Blue), (stops[1].Offset, stops[1].Color));
        Assert.Equal((.75, Colors.Red), (stops[^2].Offset, stops[^2].Color));
        Assert.Equal((1d, Colors.Red), (stops[^1].Offset, stops[^1].Color));
        high.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = Control.PreviewMouseDoubleClickEvent });
        view.UpdateLayout();
        Assert.Equal(.25, low.Value, 6);
        Assert.Equal(1, high.Value);
        model.SelectedGeneration = 20;
        view.UpdateLayout();
        Assert.Contains("35", Assert.IsType<string>(low.Tag));
        Assert.Contains("50", Assert.IsType<string>(high.Tag));
    });

    [Fact]
    public void Saturation_handles_allow_fine_keyboard_adjustments_and_cannot_cross() => Sta(() =>
    {
        using var model = ToroidalLatticeViewModel.FromHistory(PoolSummaryFrames.Create(Summary(0)), gridLegend: new(true));
        var view = new ToroidalLatticeView { DataContext = model, ShowDetails = false, ShowPlaybackControls = false };
        view.Measure(new Size(600, 400));
        view.Arrange(new Rect(0, 0, 600, 400));
        view.UpdateLayout();
        var legend = (GradientLegend)view.FindName("ColorLegend");
        var high = DragLegendThumb(legend, "MaximumSaturationSlider", .5);
        var low = DragMinimumCutoff(legend, .495);
        Assert.True(low.TranslatePoint(new Point(0, low.ActualHeight), legend).Y <=
                    high.TranslatePoint(new Point(), legend).Y);
        Slider.IncreaseSmall.Execute(null, low);
        Assert.Equal(.4975, low.Value, 6);
        Slider.IncreaseSmall.Execute(null, low);
        Slider.DecreaseSmall.Execute(null, high);
        view.UpdateLayout();
        Assert.True(low.Value < high.Value);
        Assert.Equal(low.Value, model.LegendScale.MinimumSaturation, 6);
        Assert.Equal(high.Value, model.LegendScale.MaximumSaturation, 6);
        Assert.Equal(Colors.Blue, model.ColorFor(10).Fill.Color);
        Assert.Equal(Colors.Red, model.ColorFor(30).Fill.Color);
    });

    [Fact]
    public void Grid_legend_drag_changes_the_rendered_colors_and_double_click_restores_it() => Sta(() =>
    {
        using var model = ToroidalLatticeViewModel.FromHistory(PoolSummaryFrames.Create(Summary(0, 10)), gridLegend: new(true));
        var view = new ToroidalLatticeView { DataContext = model, ShowDetails = false, ShowPlaybackControls = false };
        view.Measure(new Size(600, 400));
        view.Arrange(new Rect(0, 0, 600, 400));
        view.UpdateLayout();
        var legend = (GradientLegend)view.FindName("ColorLegend");
        var diagram = (ToroidalLatticeDiagram)view.FindName("LatticeDiagram");
        var cells = model.Cells;
        model.PlayPauseCommand.Execute(null);
        var slider = DragMinimumCutoff(legend, .25);
        Assert.True(model.IsPlaying);
        Assert.Same(cells, model.Cells);
        Assert.Equal(.25, model.LegendScale.MinimumSaturation, 6);
        Assert.Same(SpectralPalette.Shades[0], model.ColorFor(10).Fill);
        Assert.Same(SpectralPalette.Shades[0], model.ColorFor(20).Fill);
        Assert.Same(SpectralPalette.Shades[85], model.ColorFor(30).Fill);
        Assert.Contains(HistogramShapes(VisualTreeHelper.GetDrawing(diagram)), shape =>
            shape.Brush is SolidColorBrush fill && fill.Color == model.ColorFor(30).Fill.Color);
        model.AdvanceFrame();
        Assert.Equal(.25, slider.Value, 6);
        Assert.Same(SpectralPalette.Shades[85], model.ColorFor(30).Fill);
        slider.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = Control.PreviewMouseDoubleClickEvent });
        view.UpdateLayout();
        Assert.Equal(0, slider.Value, 6);
        Assert.Equal(0, model.LegendScale.MinimumSaturation);
        Assert.Same(SpectralPalette.Gradient, model.LegendScale.Gradient);
        Assert.Same(SpectralPalette.Shades[128], model.ColorFor(30).Fill);
    });

    [Fact]
    public void Grid_gradient_uses_the_last_populated_frame_including_constant_values() => Sta(() =>
    {
        var summary = Summary(0, 20);
        using var model = ToroidalLatticeViewModel.FromHistory(PoolSummaryFrames.Create(summary), gridLegend: new(true));
        var view = new ToroidalLatticeView { DataContext = model, ShowDetails = false, ShowPlaybackControls = false };
        var legend = (GradientLegend)view.FindName("ColorLegend");
        void Layout()
        {
            view.Measure(new Size(480, 360));
            view.Arrange(new Rect(0, 0, 480, 360));
            view.UpdateLayout();
        }
        Layout();
        Assert.Equal(("30", "50"), (legend.MinimumLabel, legend.MaximumLabel));
        var ticks = VisibleTickLabels(legend).Select(label => (label.Text, (int.Parse(label.Text) - 30) / 20d)).ToArray();
        Assert.True(ticks.Length > 3);
        AssertLegendTicks(legend, ticks);
        Assert.Same(SpectralPalette.Shades[0], model.ColorFor(10).Fill);
        Assert.Same(SpectralPalette.Shades[128], model.ColorFor(40).Fill);
        model.PlayPauseCommand.Execute(null);
        model.AdvanceFrame();
        Layout();
        Assert.Equal(20, model.SelectedGeneration);
        Assert.Equal(("30", "50"), (legend.MinimumLabel, legend.MaximumLabel));
        AssertLegendTicks(legend, ticks);
        Assert.Same(SpectralPalette.Shades[128], model.ColorFor(40).Fill);
        foreach (var row in summary.Rows.Where(row => row.Generation == 20)) row.MinimumCeLength = 17;
        model.UpdateSummary(summary);
        Layout();
        Assert.Equal(("17", "17"), (legend.MinimumLabel, legend.MaximumLabel));
        AssertLegendTicks(legend);
        Assert.Same(SpectralPalette.Shades[0], model.ColorFor(17).Fill);
        foreach (var row in summary.Rows.Where(row => row.Generation == 20)) { row.SuccessfulCount = 0; row.SuccessFraction = 0; }
        model.UpdateSummary(summary);
        Layout();
        Assert.Equal(Visibility.Visible, legend.Visibility);
        Assert.Equal(("10", "30"), (legend.MinimumLabel, legend.MaximumLabel));
        foreach (var row in summary.Rows) { row.SuccessfulCount = 0; row.SuccessFraction = 0; }
        model.UpdateSummary(summary);
        Layout();
        Assert.Equal(Visibility.Collapsed, legend.Visibility);
        Assert.Contains(Descendants(view).OfType<TextBlock>(), text =>
            text.Text == "No successful sorter values available" && text.ActualHeight > 0);
        model.UpdateSummary(Summary(0));
        Layout();
        Assert.Equal(Visibility.Visible, legend.Visibility);
        Assert.Equal(("10", "30"), (legend.MinimumLabel, legend.MaximumLabel));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Zoomable_plots_keep_a_bounded_default_height_in_the_general_inspector(bool heatMap) => Sta(() =>
    {
        UserControl view = heatMap ? new ToroidalLatticeView() : new SorterBinMovie();
        var host = new StackPanel { Children = { view } };
        host.Measure(new Size(800, double.PositiveInfinity));
        host.Arrange(new Rect(new Point(), host.DesiredSize)); host.UpdateLayout();
        var viewport = (PlotViewport)view.FindName("PlotViewport");
        var height = viewport.Plot!.ActualHeight;
        Assert.Equal(heatMap ? 380 : 300, height, 1);
        ((ComboBox)view.FindName("ZoomSelector")).SelectedItem = PlotViewport.ZoomLevels.Single(zoom => zoom.Factor == 4);
        host.UpdateLayout();
        Assert.True(viewport.Plot.ActualHeight > height * 3.5);
        Assert.InRange(view.ActualHeight, height, height + 350);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Shared_playback_preserves_the_pool_and_generation_during_backfill_and_extension(bool allPools) => Sta(() =>
    {
        using var lattice = new ToroidalLatticeViewModel(Summary(0, 20));
        using var movie = new SorterBinMovieViewModel(Summary(0, 20));
        using var synchronization = new GridSelectionSynchronization(lattice, movie);
        lattice.SelectPoolCommand.Execute(lattice.At(3, 0));
        if (allPools) movie.SelectedPool = movie.PoolOptions[0];
        lattice.PlayPauseCommand.Execute(null);
        synchronization.BeginUpdate();
        movie.UpdateSummary(Summary(0, 5, 20, 40));
        lattice.UpdateSummary(Summary(0, 5, 20, 40));
        synchronization.EndUpdate();
        Assert.Equal(0, lattice.SelectedGeneration); Assert.Equal(0, movie.SelectedGeneration);
        Assert.True(lattice.IsPlaying);
        lattice.AdvanceFrame();
        Assert.Equal(5, lattice.SelectedGeneration); Assert.Equal(5, movie.SelectedGeneration);
        Assert.Equal(allPools ? null : (int?)1, movie.SelectedPool.Index); Assert.Equal(PoolId(1), lattice.SelectedCell!.Id);
        Assert.Equal(new int?[] { null, 1 }, movie.PoolOptions.Select(pool => pool.Index));
        movie.SelectedGeneration = 20;
        Assert.Equal(20, lattice.SelectedGeneration); Assert.False(lattice.IsPlaying);
        movie.SelectedPool = movie.PoolOptions[1];
        Assert.Equal(1, movie.SelectedPool.Index); Assert.Equal(PoolId(1), lattice.SelectedCell!.Id);
        synchronization.Dispose();
        Assert.Equal(new int?[] { null, 0, 1, 2 }, movie.PoolOptions.Select(pool => pool.Index));
        lattice.SelectedGeneration = 40;
        Assert.Equal(20, movie.SelectedGeneration);
    });

    [Fact]
    public async Task Summary_only_bin_selection_highlights_pools_with_the_exact_ce_and_stage_pair()
    {
        var summary = Summary(0, 5);
        foreach (var row in summary.Rows)
        {
            row.SuccessfulCount = 31;
            row.SuccessFraction = 31d / 32;
            var matches = row.Generation == 0 ? row.PoolIndex != 1 : row.PoolIndex == 1;
            row.SuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some(matches
                ? [new(40, 7, 30), new(45, 8, 1)]
                : [new(45, 9, 30), new(46, 8, 1)]);
            row.UnsuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some(
                matches ? [new(47, 10, 1)] : [new(45, 8, 1)]);
        }
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(temporary.FullName, Save(Store(), summary));
        Assert.Empty(model.GridSnapshotGenerations);
        var lattice = model.Lattice!;
        var movie = model.BinMovie!;
        movie.SelectBinCommand.Execute(new Point(7, 40));
        Assert.Equal("CE 40  ·  Stages 7  ·  Bin count 60  ·  Highlighted pools 2", model.GridBinSummary);
        var bin = new Point(8, 45);
        movie.SelectBinCommand.Execute(bin);
        Assert.True(lattice.HighlightedPoolIds!.SetEquals([PoolId(0), PoolId(2)]));
        Assert.Null(lattice.SelectedCell);
        lattice.SelectedMetric = lattice.Metrics[2];
        Assert.True(lattice.HighlightedPoolIds.SetEquals([PoolId(0), PoolId(2)]));
        movie.SelectBinCommand.Execute(new Point(7, 46));
        Assert.Null(lattice.HighlightedPoolIds);
        movie.SelectBinCommand.Execute(bin);
        lattice.SelectedGeneration = 5;
        Assert.Equal(bin, movie.SelectedPosition);
        Assert.Equal(PoolId(1), Assert.Single(lattice.HighlightedPoolIds!));
        movie.SelectedHistogram = "Unsuccessful";
        Assert.Null(movie.SelectedPosition);
        Assert.Null(lattice.HighlightedPoolIds);
        movie.SelectBinCommand.Execute(bin);
        Assert.True(lattice.HighlightedPoolIds!.SetEquals([PoolId(0), PoolId(2)]));
        Assert.Equal("CE 45  ·  Stages 8  ·  Bin count 2  ·  Highlighted pools 2", model.GridBinSummary);
        movie.SelectedGeneration = 0;
        Assert.Equal(bin, movie.SelectedPosition);
        Assert.Equal(PoolId(1), Assert.Single(lattice.HighlightedPoolIds!));
        Assert.Equal("CE 45  ·  Stages 8  ·  Bin count 1  ·  Highlighted pools 1", model.GridBinSummary);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(48)]
    public void Bin_markers_are_drawn_on_matching_cells_and_clear_with_the_bin(int cellSize) => Sta(() =>
    {
        var summary = Summary(0);
        foreach (var row in summary.Rows)
        {
            row.SuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([new(45 + row.PoolIndex, 8, 32)]);
            row.UnsuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([]);
        }
        using var lattice = new ToroidalLatticeViewModel(summary);
        using var movie = new SorterBinMovieViewModel(summary);
        using var synchronization = new GridSelectionSynchronization(lattice, movie);
        var diagram = new ToroidalLatticeDiagram { Model = lattice };
        var size = new Size(64 + lattice.Width * cellSize, 54 + lattice.Height * cellSize);
        diagram.Measure(size);
        diagram.Arrange(new Rect(new Point(), size));
        var selected = lattice.At(0, 0)!;
        lattice.SelectPoolCommand.Execute(selected);
        movie.SelectedPool = movie.PoolOptions[0];
        movie.SelectBinCommand.Execute(new Point(8, 47));
        GeometryDrawing[] Markers()
        {
            diagram.UpdateLayout();
            return VisualTreeHelper.GetDrawing(diagram).Children.OfType<GeometryDrawing>()
                .Where(shape => shape.Brush == Brushes.Yellow || shape.Pen?.Brush == Brushes.Yellow).ToArray();
        }
        var marker = Assert.Single(Markers());
        Assert.True(diagram.CellBounds(lattice.At(1, 1)!).Contains(marker.Bounds));
        Assert.Same(selected, lattice.SelectedCell);
        movie.SelectBinCommand.Execute(new Point(8, 48));
        Assert.Empty(Markers());
        Assert.Same(selected, lattice.SelectedCell);
    });

    [Fact]
    public async Task Selecting_a_pool_without_saved_samples_never_shows_the_all_pools_histogram()
    {
        var summary = Summary(0, 5);
        foreach (var row in summary.Rows)
        {
            row.SuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([new(40, 8, 32)]);
            row.UnsuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([]);
        }
        summary = new(TestsId, summary.Rows.Where(row => row.PoolIndex != 2 && (row.PoolIndex != 1 || row.Generation != 5)).ToArray(), summary.Lattice);
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(temporary.FullName, Save(Store(), summary));
        Assert.Empty(model.Error);
        var lattice = model.Lattice!;
        var movie = model.BinMovie!;
        lattice.SelectPoolCommand.Execute(lattice.At(3, 0));
        Assert.Equal(32, movie.Visits.Counts.Values.Sum());
        movie.SelectBinCommand.Execute(new Point(8, 40));
        Assert.Equal("CE 40  ·  Stages 8  ·  Bin count 32  ·  Highlighted pools 1", model.GridBinSummary);
        lattice.SelectedGeneration = 5;
        Assert.Equal("No sample for this pool.", movie.EmptyMessage); Assert.Empty(movie.Visits.Counts);
        Assert.Equal("CE 40  ·  Stages 8  ·  Bin count —  ·  Highlighted pools 0", model.GridBinSummary);
        lattice.SelectPoolCommand.Execute(lattice.At(1, 1));
        Assert.Equal("Pool at (1, 1)", movie.SelectedPool.Label);
        Assert.Equal(new int?[] { null, -1 }, movie.PoolOptions.Select(pool => pool.Index));
        Assert.Empty(movie.Visits.Counts);
        lattice.SelectedGeneration = 0;
        Assert.Equal("No sample for this pool.", movie.EmptyMessage); Assert.Empty(movie.Visits.Counts);
        lattice.SelectPoolCommand.Execute(lattice.At(0, 0));
        Assert.Equal(0, movie.SelectedPool.Index); Assert.Equal(32, movie.Visits.Counts.Values.Sum());
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
