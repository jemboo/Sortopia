using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.ViewModels.Shared.Controls;

namespace Sortopia.WPF.Views.Shared.Controls;

/// <summary>Paints summary cells directly; even a large grid has no per-cell visual tree.</summary>
public sealed class ToroidalLatticeDiagram : FrameworkElement
{
    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(nameof(Model),
        typeof(ToroidalLatticeViewModel), typeof(ToroidalLatticeDiagram), new FrameworkPropertyMetadata(null,
            FrameworkPropertyMetadataOptions.AffectsRender, ModelChanged));
    public ToroidalLatticeViewModel? Model { get => (ToroidalLatticeViewModel?)GetValue(ModelProperty); set => SetValue(ModelProperty, value); }
    private static readonly Typeface Font = new("Segoe UI");
    private static readonly Brush Background = Frozen(new SolidColorBrush(Color.FromRgb(16, 24, 36)));
    private static readonly Brush Missing = Frozen(new SolidColorBrush(Color.FromRgb(49, 58, 70)));
    private static readonly Brush Dim = Frozen(new SolidColorBrush(Color.FromArgb(128, 16, 24, 36)));
    private static readonly Pen BinOutline = Frozen(new Pen(Brushes.Black, 3));
    private static readonly Pen BinHighlight = Frozen(new Pen(Brushes.Yellow, 1.5));
    private static T Frozen<T>(T value) where T : Freezable { value.Freeze(); return value; }
    public ToroidalLatticeDiagram() { Focusable = true; ClipToBounds = true; }
    private static void ModelChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var view = (ToroidalLatticeDiagram)sender;
        if (args.OldValue is ToroidalLatticeViewModel old)
        {
            PropertyChangedEventManager.RemoveHandler(old, view.Changed, "");
            PropertyChangedEventManager.RemoveHandler(old.LegendScale, view.Changed, nameof(LegendColorScale.Gradient));
        }
        if (args.NewValue is ToroidalLatticeViewModel next)
        {
            PropertyChangedEventManager.AddHandler(next, view.Changed, "");
            PropertyChangedEventManager.AddHandler(next.LegendScale, view.Changed, nameof(LegendColorScale.Gradient));
        }
    }
    private void Changed(object? sender, PropertyChangedEventArgs args) => InvalidateVisual();
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
    protected override Size MeasureOverride(Size size) => new(double.IsFinite(size.Width) ? size.Width : 500, double.IsFinite(size.Height) ? size.Height : 380);
    internal Rect MapBounds
    {
        get
        {
            if (Model is not { } model || ActualWidth <= 64 || ActualHeight <= 54) return Rect.Empty;
            var unit = Math.Min((ActualWidth - 64) / model.Width, (ActualHeight - 54) / model.Height);
            return new((ActualWidth - unit * model.Width) / 2, (ActualHeight - unit * model.Height) / 2, unit * model.Width, unit * model.Height);
        }
    }
    internal Rect CellBounds(LatticePoolCell cell)
    {
        var bounds = MapBounds;
        return new(bounds.Left + cell.X * bounds.Width / Model!.Width, bounds.Bottom - (cell.Y + 1d) * bounds.Height / Model.Height,
            bounds.Width / Model.Width, bounds.Height / Model.Height);
    }
    internal LatticePoolCell? NodeAt(Point position)
    {
        var bounds = MapBounds;
        if (Model is not { } model || bounds.IsEmpty || !bounds.Contains(position)) return null;
        return model.At(Math.Clamp((int)((position.X - bounds.Left) / bounds.Width * model.Width), 0, model.Width - 1),
            Math.Clamp((int)((bounds.Bottom - position.Y) / bounds.Height * model.Height), 0, model.Height - 1));
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Background, null, new Rect(RenderSize));
        if (Model is not { } model || MapBounds is not { IsEmpty: false } bounds) return;
        dc.DrawRectangle(Missing, null, bounds);
        var matches = model.HighlightedPoolIds;
        foreach (var cell in model.Cells)
        {
            var rect = CellBounds(cell);
            var color = cell.Value is { } value ? model.ColorFor(value) : null;
            var fill = color?.Fill ?? Missing;
            dc.DrawRectangle(fill, null, rect);
            if (rect.Width >= 48 && cell.Value is { } label) Text(dc, label.ToString("0.##", CultureInfo.CurrentCulture), new(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2 - 7), color!.Foreground, 11);
            if (matches is { Count: > 0 })
            {
                if (matches.Contains(cell.Id)) DrawBinHighlight(dc, rect);
                else dc.DrawRectangle(Dim, null, rect);
            }
        }
        if (model.Width <= 80 && model.Height <= 80 && bounds.Width / model.Width >= 8)
        {
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(90, 16, 24, 36)), 1);
            for (var x = 1; x < model.Width; x++) dc.DrawLine(pen, new(bounds.Left + x * bounds.Width / model.Width, bounds.Top), new(bounds.Left + x * bounds.Width / model.Width, bounds.Bottom));
            for (var y = 1; y < model.Height; y++) dc.DrawLine(pen, new(bounds.Left, bounds.Top + y * bounds.Height / model.Height), new(bounds.Right, bounds.Top + y * bounds.Height / model.Height));
        }
        if (model.SelectedCell is { } selected) dc.DrawRectangle(null, new Pen(Brushes.White, 2), CellBounds(selected));
        dc.DrawRectangle(null, new Pen(Brushes.SlateGray, 1), bounds);
        Text(dc, $"x: 0 … {model.Width - 1:N0}", new(bounds.Left + bounds.Width / 2, bounds.Bottom + 7), Brushes.LightSlateGray, 11);
        Text(dc, $"y ↑ {model.Height - 1:N0}", new(bounds.Left + bounds.Width / 2, bounds.Top - 20), Brushes.LightSlateGray, 11);
        if (IsKeyboardFocused) dc.DrawRectangle(null, new Pen(Brushes.LightSkyBlue, 1), new Rect(1, 1, Math.Max(0, ActualWidth - 2), Math.Max(0, ActualHeight - 2)));
    }
    private static void DrawBinHighlight(DrawingContext dc, Rect rect)
    {
        // Keep the outer edge free for the independently selected pool's white border.
        var inset = Math.Min(4, rect.Width / 5);
        rect.Inflate(-inset, -inset);
        if (rect.Width < 5)
        {
            dc.DrawRectangle(BinHighlight.Brush, null, rect);
            return;
        }
        dc.DrawRectangle(null, BinOutline, rect);
        dc.DrawRectangle(null, BinHighlight, rect);
    }

    private void Text(DrawingContext dc, string value, Point at, Brush fill, double size)
    {
        var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, size, fill, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(text, new(at.X - text.Width / 2, at.Y));
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e); Focus();
        if (NodeAt(e.GetPosition(this)) is { } cell) { Model?.SelectPoolCommand.Execute(cell); e.Handled = true; }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var cell = NodeAt(e.GetPosition(this));
        Cursor = cell is null ? Cursors.Arrow : Cursors.Hand;
        ToolTip = cell is null ? "Unoccupied lattice site" : $"{Model!.SelectedMetric.Label} · {cell.Details}";
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Model is not { } model || (model.SelectedCell ?? model.Cells.FirstOrDefault()) is not { } selected) return;
        var next = e.Key switch
        {
            Key.Left => model.At(selected.X - 1, selected.Y), Key.Right => model.At(selected.X == model.Width - 1 ? 0 : selected.X + 1, selected.Y),
            Key.Down => model.At(selected.X, selected.Y - 1), Key.Up => model.At(selected.X, selected.Y == model.Height - 1 ? 0 : selected.Y + 1), _ => null
        };
        if (next is not null) { model.SelectPoolCommand.Execute(next); e.Handled = true; }
    }
}
