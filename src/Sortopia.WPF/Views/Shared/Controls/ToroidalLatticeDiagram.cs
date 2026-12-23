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
    private static readonly Pen RegionOutline = Frozen(new Pen(Brushes.White, 1.5) { DashStyle = DashStyles.Dash });
    private static readonly Pen HandleOutline = Frozen(new Pen(Brushes.Black, 1));
    [Flags]
    private enum RegionPart
    {
        Outside = 0, Interior = 1, Left = 2, Right = 4, Top = 8, Bottom = 16,
        TopLeft = Top | Left, TopRight = Top | Right, BottomLeft = Bottom | Left, BottomRight = Bottom | Right
    }

    // Redraw only this overlay while dragging, even on a large heat map.
    private readonly DrawingVisual overlay = new();
    private (Point Start, Int32Rect? Origin, RegionPart Part)? drag;
    private Int32Rect? preview;
    private static T Frozen<T>(T value) where T : Freezable { value.Freeze(); return value; }
    public ToroidalLatticeDiagram()
    {
        Focusable = true;
        ClipToBounds = true;
        AddVisualChild(overlay);
    }
    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => index == 0 ? overlay : throw new ArgumentOutOfRangeException(nameof(index));
    private static void ModelChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var view = (ToroidalLatticeDiagram)sender;
        view.ResetDrag();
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
    private void Changed(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ToroidalLatticeViewModel.SelectedRegion)) DrawRegion();
        else InvalidateVisual();
    }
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
        var (x, y) = Coordinates(position, bounds, model);
        return model.At(x, y);
    }
    private static (int X, int Y) Coordinates(Point position, Rect bounds, ToroidalLatticeViewModel model) =>
        (Math.Clamp((int)((position.X - bounds.Left) / bounds.Width * model.Width), 0, model.Width - 1),
            Math.Clamp((int)((bounds.Bottom - position.Y) / bounds.Height * model.Height), 0, model.Height - 1));

    private static Rect RegionBounds(Int32Rect area, Rect bounds, ToroidalLatticeViewModel model)
    {
        var dx = bounds.Width / model.Width;
        var dy = bounds.Height / model.Height;
        return new Rect(bounds.Left + area.X * dx, bounds.Bottom - (area.Y + area.Height) * dy,
            area.Width * dx, area.Height * dy);
    }

    private RegionPart RegionAt(Point position)
    {
        if (Model is not { SelectedRegion: { } area } model || MapBounds is not { IsEmpty: false } bounds)
            return RegionPart.Outside;
        var rect = RegionBounds(area, bounds, model);
        // Include a margin outside the outline, even along the map boundary.
        // Leave the center of narrow regions available for moving.
        const double margin = 5;
        var target = rect;
        target.Inflate(margin, margin);
        if (!target.Contains(position)) return RegionPart.Outside;
        var dx = Math.Min(margin, rect.Width / 4);
        var dy = Math.Min(margin, rect.Height / 4);
        var horizontal = position.X <= rect.Left + dx ? RegionPart.Left :
            position.X >= rect.Right - dx ? RegionPart.Right : RegionPart.Outside;
        var vertical = position.Y <= rect.Top + dy ? RegionPart.Top :
            position.Y >= rect.Bottom - dy ? RegionPart.Bottom : RegionPart.Outside;
        var part = horizontal | vertical;
        return part == RegionPart.Outside ? RegionPart.Interior : part;
    }

    private static Cursor CursorFor(RegionPart part) => part switch
    {
        RegionPart.Left or RegionPart.Right => Cursors.SizeWE,
        RegionPart.Top or RegionPart.Bottom => Cursors.SizeNS,
        RegionPart.TopLeft or RegionPart.BottomRight => Cursors.SizeNWSE,
        RegionPart.TopRight or RegionPart.BottomLeft => Cursors.SizeNESW,
        RegionPart.Interior => Cursors.SizeAll,
        _ => Cursors.Cross
    };

    private void DrawRegion()
    {
        using var dc = overlay.RenderOpen();
        if (Model is not { } model || (preview ?? model.SelectedRegion) is not { } area ||
            MapBounds is not { IsEmpty: false } bounds) return;
        var rect = RegionBounds(area, bounds, model);
        dc.DrawRectangle(Dim, null, new Rect(bounds.Left, bounds.Top, bounds.Width, Math.Max(0, rect.Top - bounds.Top)));
        dc.DrawRectangle(Dim, null, new Rect(bounds.Left, rect.Bottom, bounds.Width, Math.Max(0, bounds.Bottom - rect.Bottom)));
        dc.DrawRectangle(Dim, null, new Rect(bounds.Left, rect.Top, Math.Max(0, rect.Left - bounds.Left), rect.Height));
        dc.DrawRectangle(Dim, null, new Rect(rect.Right, rect.Top, Math.Max(0, bounds.Right - rect.Right), rect.Height));
        dc.DrawRectangle(null, BinOutline, rect);
        dc.DrawRectangle(null, RegionOutline, rect);
        var size = Math.Min(6, Math.Min(rect.Width, rect.Height) / 3);
        if (size < 3) return;
        void Handle(double x, double y) => dc.DrawRectangle(Brushes.White, HandleOutline,
            new Rect(x - size / 2, y - size / 2, size, size));
        Handle(rect.Left, rect.Top);
        Handle(rect.Right, rect.Top);
        Handle(rect.Left, rect.Bottom);
        Handle(rect.Right, rect.Bottom);
        if (rect.Width >= 4 * size)
        {
            Handle(rect.Left + rect.Width / 2, rect.Top);
            Handle(rect.Left + rect.Width / 2, rect.Bottom);
        }
        if (rect.Height >= 4 * size)
        {
            Handle(rect.Left, rect.Top + rect.Height / 2);
            Handle(rect.Right, rect.Top + rect.Height / 2);
        }
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        DrawRegion();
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
        var position = e.GetPosition(this);
        if (BeginSelection(position, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)))
        {
            if (!CaptureMouse()) CancelSelection();
            e.Handled = true;
        }
        else if (NodeAt(position) is { } cell) { Model?.SelectPoolCommand.Execute(cell); e.Handled = true; }
    }
    internal bool BeginSelection(Point position, bool replace = false)
    {
        if (Model is not { UsesGradient: true } model) return false;
        var part = replace ? RegionPart.Outside : RegionAt(position);
        if (part == RegionPart.Outside && !MapBounds.Contains(position)) return false;
        drag = (position, part == RegionPart.Outside ? null : model.SelectedRegion, part);
        ToolTip = null;
        return true;
    }
    private static Int32Rect ResizeRegion(Int32Rect origin, RegionPart part, Vector delta,
        Rect bounds, ToroidalLatticeViewModel model)
    {
        // Snap the displacement of the grabbed border, preserving the pointer's
        // offset within the handle. Lattice Y increases toward the top.
        var dx = Math.Round(delta.X / bounds.Width * model.Width, MidpointRounding.AwayFromZero);
        var dy = Math.Round(-delta.Y / bounds.Height * model.Height, MidpointRounding.AwayFromZero);
        int left = origin.X, right = left + origin.Width;
        int bottom = origin.Y, top = bottom + origin.Height;
        if (part.HasFlag(RegionPart.Left)) left = (int)Math.Clamp(left + dx, 0, right - 1);
        if (part.HasFlag(RegionPart.Right)) right = (int)Math.Clamp(right + dx, left + 1, model.Width);
        if (part.HasFlag(RegionPart.Bottom)) bottom = (int)Math.Clamp(bottom + dy, 0, top - 1);
        if (part.HasFlag(RegionPart.Top)) top = (int)Math.Clamp(top + dy, bottom + 1, model.Height);
        return new Int32Rect(left, bottom, right - left, top - bottom);
    }
    internal void PreviewSelection(Point position)
    {
        if (drag is not { } active || Model is not { } model || MapBounds is not { IsEmpty: false } bounds) return;
        var delta = position - active.Start;
        var withinClick = preview is null &&
            Math.Abs(delta.X) < Math.Min(SystemParameters.MinimumHorizontalDragDistance, bounds.Width / model.Width) &&
            Math.Abs(delta.Y) < Math.Min(SystemParameters.MinimumVerticalDragDistance, bounds.Height / model.Height);
        Int32Rect area;
        if (active.Origin is { } original && active.Part != RegionPart.Interior)
        {
            area = ResizeRegion(original, active.Part, delta, bounds, model);
            // A drag against a clamped edge still counts as a drag, not a pool click.
            if (withinClick && area == original) return;
        }
        else
        {
            if (withinClick) return;
            var (x, y) = Coordinates(active.Start, bounds, model);
            var (endX, endY) = Coordinates(position, bounds, model);
            area = active.Origin is { } origin
                ? new Int32Rect(Math.Clamp(origin.X + (endX - x), 0, model.Width - origin.Width),
                                Math.Clamp(origin.Y + (endY - y), 0, model.Height - origin.Height),
                                origin.Width, origin.Height)
                : new Int32Rect(Math.Min(x, endX), Math.Min(y, endY), Math.Abs(endX - x) + 1, Math.Abs(endY - y) + 1);
        }
        if (preview == area) return;
        preview = area;
        Cursor = CursorFor(active.Part);
        if (active.Origin.HasValue) model.SelectRegion(area);
        else DrawRegion();
    }
    internal void EndSelection(Point position)
    {
        if (drag is not { } active) return;
        PreviewSelection(position);
        var region = preview;
        ResetDrag();
        if (region.HasValue) Model?.SelectRegion(region);
        else if (NodeAt(active.Start) is { } cell) Model?.SelectPoolCommand.Execute(cell);
        UpdateHover(position);
    }
    internal void CancelSelection()
    {
        var origin = drag?.Origin;
        ResetDrag();
        if (origin.HasValue) Model?.SelectRegion(origin);
    }
    private void ResetDrag()
    {
        if (drag is null) return;
        drag = null;
        preview = null;
        Cursor = Cursors.Arrow;
        if (IsMouseCaptured) ReleaseMouseCapture();
        DrawRegion();
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (drag is null) return;
        EndSelection(e.GetPosition(this));
        e.Handled = true;
    }
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        CancelSelection();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (drag.HasValue) { PreviewSelection(e.GetPosition(this)); return; }
        UpdateHover(e.GetPosition(this));
    }
    private void UpdateHover(Point position)
    {
        var cell = NodeAt(position);
        var part = RegionAt(position);
        Cursor = part != RegionPart.Outside ? CursorFor(part) : cell is not null ? Cursors.Hand
            : Model?.UsesGradient == true && MapBounds.Contains(position) ? Cursors.Cross : Cursors.Arrow;
        var details = cell is null ? "Unoccupied lattice site" : $"{Model!.SelectedMetric.Label} · {cell.Details}";
        ToolTip = part switch
        {
            RegionPart.Interior => $"{details}\nDrag to move the region. Shift-drag to draw a new one.",
            RegionPart.Outside => Model?.UsesGradient == true ? $"{details}\nDrag to filter the histogram by region." : details,
            _ => "Drag to resize the region. Press Esc to cancel."
        };
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && drag.HasValue) { CancelSelection(); e.Handled = true; return; }
        if (Model is not { } model || (model.SelectedCell ?? model.Cells.FirstOrDefault()) is not { } selected) return;
        var next = e.Key switch
        {
            Key.Left => model.At(selected.X - 1, selected.Y), Key.Right => model.At(selected.X == model.Width - 1 ? 0 : selected.X + 1, selected.Y),
            Key.Down => model.At(selected.X, selected.Y - 1), Key.Up => model.At(selected.X, selected.Y == model.Height - 1 ? 0 : selected.Y + 1), _ => null
        };
        if (next is not null) { model.SelectPoolCommand.Execute(next); e.Handled = true; }
    }
}
