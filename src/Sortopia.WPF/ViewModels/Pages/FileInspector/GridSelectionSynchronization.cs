using System.ComponentModel;
using Sortopia.WPF.ViewModels.Shared.Controls;

namespace Sortopia.WPF.ViewModels.Pages.FileInspector;

/// <summary>The lattice owns the playback clock; the histogram follows its saved generation and pool.</summary>
internal sealed class GridSelectionSynchronization : IDisposable
{
    private readonly ToroidalLatticeViewModel lattice;
    private readonly SorterBinMovieViewModel histogram;
    private Guid? unsampledPool;
    private bool synchronizing, updating, disposed;

    internal GridSelectionSynchronization(ToroidalLatticeViewModel lattice, SorterBinMovieViewModel histogram)
    {
        this.lattice = lattice;
        this.histogram = histogram;
        histogram.Pause();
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
            if (cell is { Index: < 0 }) unsampledPool = cell.Id;
            histogram.SelectPool(cell?.Index, cell is { Index: < 0 } ? $"Pool at ({cell.X}, {cell.Y})" : null);
        }
        finally { synchronizing = false; }
    }

    private void LatticeChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ToroidalLatticeViewModel.SelectedGeneration) or nameof(ToroidalLatticeViewModel.SelectedCell))
            Synchronize();
    }

    private void HistogramChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (disposed || updating || synchronizing) return;
        synchronizing = true;
        try
        {
            if (args.PropertyName == nameof(SorterBinMovieViewModel.SelectedPool))
            {
                var index = histogram.SelectedPool.Index;
                lattice.SelectPool(index is null ? null : index < 0 ? unsampledPool : lattice.Cells.FirstOrDefault(cell => cell.Index == index)?.Id);
            }
            else if (args.PropertyName == nameof(SorterBinMovieViewModel.SelectedGeneration))
                lattice.SelectedGeneration = histogram.SelectedGeneration;
        }
        finally { synchronizing = false; }
    }

    public void Dispose()
    {
        disposed = true;
        lattice.PropertyChanged -= LatticeChanged;
        histogram.PropertyChanged -= HistogramChanged;
    }
}
