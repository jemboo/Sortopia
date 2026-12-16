using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Sortopia.Sorting.Catalog;
using Sortopia.WPF.Models;

namespace Sortopia.WPF.Views.Shared.Controls;

public partial class StageLayoutSelector : UserControl
{
    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(nameof(Mode), typeof(int), typeof(StageLayoutSelector),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnModeChanged), value => value is int mode && mode is >= 0 and <= 3);
    public int Mode { get => (int)GetValue(ModeProperty); set => SetValue(ModeProperty, value); }
    public static readonly DependencyProperty HasTestResultsProperty = DependencyProperty.Register(nameof(HasTestResults), typeof(bool), typeof(StageLayoutSelector), new PropertyMetadata(false, OnSourceChanged));
    public bool HasTestResults { get => (bool)GetValue(HasTestResultsProperty); set => SetValue(HasTestResultsProperty, value); }
    public static readonly DependencyProperty NetworkProperty = DependencyProperty.Register(nameof(Network), typeof(NetworkDefinition), typeof(StageLayoutSelector), new PropertyMetadata(null, OnSourceChanged));
    public NetworkDefinition? Network { get => (NetworkDefinition?)GetValue(NetworkProperty); set => SetValue(NetworkProperty, value); }
    public static readonly DependencyProperty UsageProperty = DependencyProperty.Register(nameof(Usage), typeof(NetworkCheckResult), typeof(StageLayoutSelector), new PropertyMetadata(null, OnSourceChanged));
    public NetworkCheckResult? Usage { get => (NetworkCheckResult?)GetValue(UsageProperty); set => SetValue(UsageProperty, value); }

    private readonly DispatcherTimer feedback = new() { Interval = TimeSpan.FromSeconds(2) };
    internal Action<string> WriteClipboardText { get; set; } = Clipboard.SetText;

    public StageLayoutSelector()
    {
        InitializeComponent();
        feedback.Tick += (_, _) => ResetCopyButton();
        Unloaded += (_, _) => ResetCopyButton();
        ResetCopyButton();
    }

    private static void OnSourceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((StageLayoutSelector)sender).ResetCopyButton();

    private void ResetCopyButton()
    {
        feedback.Stop();
        CopyCompact.Content = "Copy";
        CopyCompact.IsEnabled = HasTestResults && Network is { } network && Usage is { } usage
            && usage.CeUses.Count == network.ComparatorCount
            && (usage.UsedBeyondPreview.Count > 0 || Enumerable.Range(0, network.ComparatorCount).Any(usage.IsUsedOrFixed));
        CopyCompact.ToolTip = CopyCompact.IsEnabled
            ? "Copy the full Compact network as catalog text, one stage per line."
            : "Copy requires a tested network with used or fixed comparators.";
    }

    private void CopyCompactClicked(object sender, RoutedEventArgs e)
    {
        if (!CopyCompact.IsEnabled || Network is null || Usage is null) return;
        var compact = NetworkTransforms.CompactUsed(Network, Usage, includeBeyondPreview: true);
        feedback.Stop();
        try
        {
            WriteClipboardText(NetworkText.format(compact));
            CopyCompact.Content = "Copied";
            CopyCompact.ToolTip = "Copied the Compact network to the clipboard.";
        }
        catch (ExternalException)
        {
            CopyCompact.Content = "Retry";
            CopyCompact.ToolTip = "Could not access the clipboard. Click to try again.";
        }
        feedback.Start();
    }

    private void ModeChecked(object sender, RoutedEventArgs e) => SetCurrentValue(ModeProperty, int.Parse((string)((RadioButton)sender).Tag));
    private static void OnModeChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var selector = (StageLayoutSelector)sender;
        foreach (var button in new[] { selector.AllCes, selector.UsedStages, selector.UsedCes, selector.Compact })
            if (button is not null) button.SetCurrentValue(RadioButton.IsCheckedProperty, int.Parse((string)button.Tag) == (int)e.NewValue);
    }
}
