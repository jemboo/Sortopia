using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Sortopia.WPF.Views.Pages.Workspace;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed partial class WorkspaceParameterSetsPreviewTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_controls_use_the_selected_spans_values_and_unlink_without_changing_values(bool setup)
    {
        var (page, run) = LinkedRun(false);
        var editor = run.Editor!;
        var source = (setup ? editor.SetupParameters : editor.ResultsParameters).Single(span => span.Key == "Repl");
        var target = (setup ? editor.ResultsParameters : editor.SetupParameters).Single(span => span.Key == "Repl");
        Assert.False(source.Link!.IsLinked); Assert.False(target.Link!.IsLinked);
        Assert.Contains("48 file combinations", page.RunParameterPreviewSummary);
        Assert.Contains(setup ? "Results" : "Setup", source.Link.ActionLabel);
        source.Values[0].Text = "7";
        Assert.Equal("1", target.Values[0].Text);
        Assert.Contains("replaces", source.Link.Hint);
        var changes = 0;
        editor.Changed += () => changes++;
        source.Link.ToggleCommand.Execute(null);
        Assert.Equal(1, changes);
        Assert.True(source.Link.IsLinked); Assert.True(target.Link.IsLinked);
        Assert.Equal("Unlink", source.Link.ActionLabel);
        Assert.Equal(source.Values.Select(value => value.Text), target.Values.Select(value => value.Text));
        Assert.Contains("12 file combinations", page.RunParameterPreviewSummary);
        Assert.Contains("Repl", editor.SetupParameterSetsSummary);
        Assert.Contains("Repl", editor.ResultsParameterSetsSummary);
        target.Values[0].Text = "8";
        Assert.Equal("8", source.Values[0].Text);
        await page.SaveWorkspaceAsync(); Assert.Empty(page.Error);
        var linkedPage = Open();
        var linked = linkedPage.Roots.Single().DescendantsAndSelf().Single(node => node.Id == run.Id).Editor!;
        Assert.True(linked.SetupParameters.Single(span => span.Key == "Repl").Link!.IsLinked);
        Assert.True(linked.ResultsParameters.Single(span => span.Key == "Repl").Link!.IsLinked);

        page = linkedPage;
        run = page.Roots.Single().DescendantsAndSelf().Single(node => node.Id == run.Id);
        page.Selected = run;
        editor = run.Editor!;
        source = (setup ? editor.SetupParameters : editor.ResultsParameters).Single(span => span.Key == "Repl");
        target = (setup ? editor.ResultsParameters : editor.SetupParameters).Single(span => span.Key == "Repl");
        editor.Changed += () => changes++;
        var values = source.Values.Select(value => value.Text).ToArray();
        changes = 0;
        target.Link!.ToggleCommand.Execute(null);
        Assert.Equal(1, changes);
        Assert.False(source.Link!.IsLinked); Assert.False(target.Link.IsLinked);
        Assert.Equal(values, source.Values.Select(value => value.Text));
        Assert.Equal(values, target.Values.Select(value => value.Text));
        Assert.Contains("48 file combinations", page.RunParameterPreviewSummary);
        source.Values[0].Text = "9";
        Assert.Equal("8", target.Values[0].Text);
        await page.SaveWorkspaceAsync(); Assert.Empty(page.Error);
        var reopened = Open();
        var restored = reopened.Roots.Single().DescendantsAndSelf().Single(node => node.Id == run.Id).Editor!;
        Assert.Empty(restored.LinkedParameterKeys);
        Assert.False(restored.SetupParameters.Single(span => span.Key == "Repl").Link!.IsLinked);
        Assert.False(restored.ResultsParameters.Single(span => span.Key == "Repl").Link!.IsLinked);
    }

    [Fact]
    public void Link_controls_explain_unavailable_links_and_allow_unlinking_invalid_drafts()
    {
        var (_, run) = LinkedRun(false);
        var editor = run.Editor!;
        var span = editor.SetupParameters.Single(span => span.Key == "Repl");
        var link = span.Link!;
        span.Values[0].Text = "invalid";
        Assert.False(link.ToggleCommand.CanExecute(null)); Assert.Contains("valid values", link.Hint);
        link.ToggleCommand.Execute(null); Assert.Empty(editor.LinkedParameterKeys);
        span.Values[0].Text = "+002";
        Assert.False(link.ToggleCommand.CanExecute(null)); Assert.Contains("unique values", link.Hint);
        span.Values[0].Text = "1";
        Assert.True(link.ToggleCommand.CanExecute(null));
        link.ToggleCommand.Execute(null);
        span.Values[0].Text = "invalid";
        Assert.True(link.ToggleCommand.CanExecute(null));
        link.ToggleCommand.Execute(null);
        Assert.False(link.IsLinked);
        editor.AddDraftSpan(false, "Unmatched", ["value"]);
        var missing = editor.ResultsParameters.Single(row => row.Key == "Unmatched");
        Assert.False(missing.Link!.ToggleCommand.CanExecute(null)); Assert.Contains("as a Setup span", missing.Link.Hint);
        span.Values[0].Text = "1";
        link.ToggleCommand.Execute(null);
        editor.SetGeneratedParametersLock(true);
        Assert.True(link.IsLinked); Assert.Contains("Linked to Results", link.Status);
        Assert.False(link.ToggleCommand.CanExecute(null)); Assert.Contains("read-only", link.Hint);
        link.ToggleCommand.Execute(null); Assert.True(link.IsLinked);
    }

    [Theory]
    [InlineData(420)]
    [InlineData(760)]
    public void Link_controls_render_both_phase_indicators_and_disabled_state(int width)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var (_, run) = LinkedRun(false);
                var editor = run.Editor!;
                var setup = editor.SetupParameters.Single(span => span.Key == "Repl");
                var results = editor.ResultsParameters.Single(span => span.Key == "Repl");
                var view = new WorkspaceConfigurationEditor();
                var template = (DataTemplate)view.Resources["ParameterSpan"];
                var panel = new StackPanel();
                var setupPresenter = new ContentPresenter { Content = setup, ContentTemplate = template };
                var resultsPresenter = new ContentPresenter { Content = results, ContentTemplate = template };
                foreach (var (name, presenter) in new[] { ("Setup", setupPresenter), ("Results", resultsPresenter) })
                {
                    panel.Children.Add(new TextBlock { Text = name, FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new(0, 10, 0, 8) });
                    panel.Children.Add(presenter);
                }
                var border = new Border { Background = new SolidColorBrush(Color.FromRgb(16, 19, 24)), Padding = new(16), Child = panel };
                border.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Sortopia.WPF;component/Styles/WorkspaceTheme.xaml", UriKind.Relative) });
                void Draw(string state)
                {
                    border.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                    border.Measure(new Size(width, double.PositiveInfinity));
                    border.Arrange(new Rect(0, 0, width, border.DesiredSize.Height)); border.UpdateLayout();
                    if (Environment.GetEnvironmentVariable("SORTOPIA_LINK_SCREENSHOTS") is { Length: > 0 } directory)
                    {
                        Directory.CreateDirectory(directory);
                        var bitmap = new RenderTargetBitmap(width, (int)Math.Ceiling(border.ActualHeight), 96, 96, PixelFormats.Pbgra32); bitmap.Render(border);
                        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var file = File.Create(Path.Combine(directory, $"links-{width}-{state}.png")); encoder.Save(file);
                    }
                }
                Draw("independent");
                var setupButton = (Button)template.FindName("ToggleParameterLinkButton", setupPresenter);
                var resultsButton = (Button)template.FindName("ToggleParameterLinkButton", resultsPresenter);
                var setupStatus = (TextBlock)template.FindName("ParameterLinkStatus", setupPresenter);
                var resultsStatus = (TextBlock)template.FindName("ParameterLinkStatus", resultsPresenter);
                Assert.Equal("Link to Results", setupButton.Content); Assert.Equal("Link to Setup", resultsButton.Content);
                Assert.True(setupButton.IsEnabled); Assert.True(resultsButton.IsEnabled);
                Assert.Equal("Independent", setupStatus.Text); Assert.Equal("Independent", resultsStatus.Text);
                setupButton.Command.Execute(null); Draw("linked");
                Assert.Equal("Linked to Results", setupStatus.Text); Assert.Equal("Linked to Setup", resultsStatus.Text);
                Assert.Equal("Unlink", setupButton.Content); Assert.Equal("Unlink", resultsButton.Content);
                foreach (var button in new[] { setupButton, resultsButton })
                {
                    var bounds = button.TransformToAncestor(border).TransformBounds(new Rect(button.RenderSize));
                    Assert.True(bounds.Left >= 0 && bounds.Right <= width, "Link control must fit inside a narrow editor.");
                }
                editor.SetGeneratedParametersLock(true); Draw("locked");
                Assert.False(setupButton.IsEnabled); Assert.False(resultsButton.IsEnabled);
                Assert.Equal("Linked to Results", setupStatus.Text); Assert.Equal("Linked to Setup", resultsStatus.Text);
            }
            catch (Exception error) { failure = error; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
