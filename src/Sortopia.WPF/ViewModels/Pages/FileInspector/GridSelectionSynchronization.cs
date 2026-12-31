using System.ComponentModel;
using Sortopia.WPF.ViewModels.Shared.Controls;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

/// <summary>The lattice owns the playback clock; the histogram follows its saved generation and pool.</summary>
internal sealed class GridSelectionSynchronization : IDisposable
{
    private readonly ToroidalLatticeViewModel lattice;
    private readonly SorterBinMovieViewModel histogram;
    private Guid? selectedLatticePool;
    private bool synchronizing, updating, disposed;

    internal GridSelectionSynchronization(ToroidalLatticeViewModel lattice, SorterBinMovieViewModel histogram)
    {
        this.lattice = lattice;
        this.histogram = histogram;
        histogram.Pause();
        histogram.SetLatticePlaying(lattice.IsPlaying);
        lattice.PropertyChanged += LatticeChanged;
        histogram.PropertyChanged += HistogramChanged;
        Synchronize();
    }

    internal void BeginUpdate() => updating = true;
    internal void EndUpdate() { updating = false; Synchronize(); }

    private void Synchronize()
    {
        if (disposed || updating || synchronizing) return;
        synchronizing = true;
        try
        {
            histogram.SelectedGeneration = lattice.SelectedGeneration;
            var cell = lattice.SelectedCell;
            var poolChanged = selectedLatticePool != cell?.Id;
            selectedLatticePool = cell?.Id;
            histogram.SetLatticeSelection(cell?.Index, cell is { Index: < 0 } ? $"Pool at ({cell.X}, {cell.Y})" : null,
                poolChanged, lattice.RegionPoolIds);
            lattice.HighlightedPoolIds = histogram.SelectedBinPoolIds();
        }
        finally { synchronizing = false; }
    }

    private void LatticeChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ToroidalLatticeViewModel.IsPlaying))
            histogram.SetLatticePlaying(lattice.IsPlaying);
        // Rebuilding the cells already synchronizes the new frame before the generation notification.
        if (args.PropertyName is nameof(ToroidalLatticeViewModel.SelectedCell) or nameof(ToroidalLatticeViewModel.SelectedRegion) ||
            args.PropertyName == nameof(ToroidalLatticeViewModel.SelectedGeneration) && lattice.SelectedGeneration != histogram.SelectedGeneration)
            Synchronize();
    }

    private void HistogramChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (disposed || updating || synchronizing) return;
        synchronizing = true;
        try
        {
            // "All pools" changes only the histogram's scope; keep the heat-map selection available.
            if (args.PropertyName == nameof(SorterBinMovieViewModel.SelectedGeneration))
                lattice.SelectedGeneration = histogram.SelectedGeneration;
            else if (args.PropertyName == nameof(SorterBinMovieViewModel.SelectedPosition))
                lattice.HighlightedPoolIds = histogram.SelectedBinPoolIds();
        }
        finally { synchronizing = false; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        lattice.PropertyChanged -= LatticeChanged;
        histogram.PropertyChanged -= HistogramChanged;
        histogram.SetLatticePlaying(false);
        lattice.HighlightedPoolIds = null;
        histogram.ClearLatticePoolRestriction();
    }
}
