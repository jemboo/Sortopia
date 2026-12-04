using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using Sortopia.WPF.ViewModels.Pages.FileInspector;

namespace Sortopia.WPF.Views.Shared.Controls;

/// <summary>Draws occupied sites without allocating the (potentially very large) empty grid.</summary>
public sealed class ToroidalLatticeDiagram : FrameworkElement
{
    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(nameof(Model),
        typeof(ToroidalLatticeViewModel), typeof(ToroidalLatticeDiagram), new FrameworkPropertyMetadata(null,
            FrameworkPropertyMetadataOptions.AffectsRender, ModelChanged));
    public ToroidalLatticeViewModel? Model { get => (ToroidalLatticeViewModel?)GetValue(ModelProperty); set => SetValue(ModelProperty, value); }
    private static readonly Typeface Font = new("Segoe UI");
    private static readonly Brush Background = Frozen(new SolidColorBrush(Color.FromRgb(16, 24, 36)));
    private static readonly Brush Normal = Frozen(new SolidColorBrush(Color.FromRgb(56, 76, 99)));
    private static readonly Brush Selected = Frozen(new SolidColorBrush(Color.FromRgb(57, 126, 210)));
    private static readonly Brush Neighbor = Frozen(new SolidColorBrush(Color.FromRgb(27, 119, 119)));
    private static readonly Brush Copy = Brushes.Gold;
    private static readonly Pen Link = Frozen(new Pen(Brushes.Teal, 1.5));
    private static readonly Pen Migration = Frozen(new Pen(Brushes.LightSkyBlue, 2));
    private static readonly Pen GridPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(37, 52, 69)), 1));
    private static T Frozen<T>(T value) where T : Freezable { value.Freeze(); return value; }
    public ToroidalLatticeDiagram()
    {
        Focusable = true;
        ClipToBounds = true;
    }
    private static void ModelChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var view = (ToroidalLatticeDiagram)sender;
        if (args.OldValue is ToroidalLatticeViewModel old)
            PropertyChangedEventManager.RemoveHandler(old, view.Changed, "");
        if (args.NewValue is ToroidalLatticeViewModel next)
            PropertyChangedEventManager.AddHandler(next, view.Changed, "");
    }
    private void Changed(object? sender, PropertyChangedEventArgs args) => InvalidateVisual();
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
    protected override Size MeasureOverride(Size size) => new(double.IsFinite(size.Width) ? size.Width : 500, double.IsFinite(size.Height) ? size.Height : 260);
    internal Rect MapBounds
    {
        get
        {
            if (Model is not { } model || ActualWidth <= 64 || ActualHeight <= 54) return Rect.Empty;
            var unit = Math.Min((ActualWidth - 64) / model.Width, (ActualHeight - 54) / model.Height);
            return new((ActualWidth - unit * model.Width) / 2, (ActualHeight - unit * model.Height) / 2,
                unit * model.Width, unit * model.Height);
        }
    }
    internal Point Center(LatticePoolNode node)
    {
        var bounds = MapBounds;
        return new(bounds.Left + (node.X + .5) * bounds.Width / Model!.Width,
            bounds.Bottom - (node.Y + .5) * bounds.Height / Model.Height);
    }
    internal LatticePoolNode? NodeAt(Point position)
    {
        var bounds = MapBounds;
        if (Model is not { } model || bounds.IsEmpty || !bounds.Contains(position)) return null;
        return model.At(Math.Clamp((int)((position.X - bounds.Left) / bounds.Width * model.Width), 0, model.Width - 1),
            Math.Clamp((int)((bounds.Bottom - position.Y) / bounds.Height * model.Height), 0, model.Height - 1));
    }

    // Split wraparound links at opposite edges instead of drawing across unrelated sites.
    internal (Point Start, Point End)[] Segments(LatticePoolNode source, LatticePoolNode destination)
    {
        var start = Center(source); var end = Center(destination); var bounds = MapBounds;
        if (Math.Abs(source.X - destination.X) > 1)
            return [(start, new(source.X == 0 ? bounds.Left : bounds.Right, start.Y)),
                (new(destination.X == 0 ? bounds.Left : bounds.Right, end.Y), end)];
        if (Math.Abs(source.Y - destination.Y) > 1)
            return [(start, new(start.X, source.Y == 0 ? bounds.Bottom : bounds.Top)),
                (new(end.X, destination.Y == 0 ? bounds.Bottom : bounds.Top), end)];
        return [(start, end)];
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Background, null, new Rect(RenderSize));
        if (Model is not { } model || MapBounds is not { IsEmpty: false } bounds) return;
        var step = bounds.Width / model.Width;
        var radius = Math.Clamp(step * .23, 2, 19);
        dc.DrawRectangle(null, new Pen(Brushes.SlateGray, 1) { DashStyle = DashStyles.Dash }, bounds);
        // Bound grid decoration independently from the number of empty lattice sites.
        if (model.Width <= 80 && model.Height <= 80 && step >= 6)
        {
            for (var x = 1; x < model.Width; x++) dc.DrawLine(GridPen, new(bounds.Left + step * x, bounds.Top), new(bounds.Left + step * x, bounds.Bottom));
            for (var y = 1; y < model.Height; y++) dc.DrawLine(GridPen, new(bounds.Left, bounds.Top + step * y), new(bounds.Right, bounds.Top + step * y));
        }
        var neighbors = model.SelectedPool is { } selected ? model.Neighbors(selected) : [];
        foreach (var node in neighbors)
            foreach (var segment in Segments(model.SelectedPool!, node)) dc.DrawLine(Link, segment.Start, segment.End);
        foreach (var route in model.Routes.Where(r => r.Source.Id == model.SelectedPool?.Id || r.Destination.Id == model.SelectedPool?.Id))
        {
            var segments = Segments(route.Source, route.Destination);
            foreach (var segment in segments)
            {
                var direction = segment.End - segment.Start;
                if (direction.Length < 1) continue;
                direction.Normalize();
                var start = segment.Start == Center(route.Source) ? segment.Start + direction * radius : segment.Start;
                var end = segment.End == Center(route.Destination) ? segment.End - direction * radius : segment.End;
                // Opposing routes use opposite lanes.
                var lane = new Vector(-direction.Y, direction.X) * 3;
                start += lane; end += lane;
                dc.DrawLine(Migration, start, end);
                var perpendicular = new Vector(-direction.Y, direction.X);
                dc.DrawLine(new Pen(Migration.Brush, 2), end, end - direction * 6 + perpendicular * 3);
                dc.DrawLine(new Pen(Migration.Brush, 2), end, end - direction * 6 - perpendicular * 3);
                if (step > 55) Text(dc, route.Count.ToString("N0"), new((start.X + end.X) / 2, (start.Y + end.Y) / 2 - 13), Brushes.LightSkyBlue, 10);
            }
        }
        var neighborIds = neighbors.Select(n => n.Id).ToHashSet();
        foreach (var node in model.Nodes)
        {
            var center = Center(node);
            var fill = node.Id == model.SelectedPool?.Id ? Selected : neighborIds.Contains(node.Id) ? Neighbor : Normal;
            dc.DrawEllipse(fill, new Pen(Brushes.LightSlateGray, 1), center, radius, radius);
            if ((model.SelectedTransfer?.MemberId ?? model.SelectedMemberId) is { } member && node.MemberIds.Contains(member))
                dc.DrawEllipse(null, new Pen(Copy, 2), center, radius + 3, radius + 3);
            if (step >= 40)
            {
                Text(dc, (node.Index + 1).ToString(), center + new Vector(0, -7), Brushes.White, 11);
                if (step >= 65) Text(dc, $"{node.Count:N0} members", center + new Vector(0, radius + 5), Brushes.LightGray, 10);
            }
        }
        Text(dc, $"x: 0 … {model.Width - 1:N0}  ↔", new(bounds.Left + bounds.Width / 2, bounds.Bottom + 7), Brushes.LightSlateGray, 10);
        Text(dc, $"y ↑ {model.Height - 1:N0}", new(bounds.Left + bounds.Width / 2, bounds.Top - 18), Brushes.LightSlateGray, 10);
        if (IsKeyboardFocused) dc.DrawRectangle(null, new Pen(Brushes.LightSkyBlue, 1), new Rect(1, 1, Math.Max(0, ActualWidth - 2), Math.Max(0, ActualHeight - 2)));
    }
    private void Text(DrawingContext dc, string value, Point at, Brush fill, double size)
    {
        var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, size, fill, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(text, new(at.X - text.Width / 2, at.Y));
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e); Focus();
        if (NodeAt(e.GetPosition(this)) is { } node) { Model?.SelectPoolCommand.Execute(node); e.Handled = true; }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var node = NodeAt(e.GetPosition(this));
        Cursor = node is null ? Cursors.Arrow : Cursors.Hand;
        ToolTip = node?.Details ?? "Unoccupied lattice site";
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Model is not { } model || model.SelectedPool is not { } selected) return;
        var next = e.Key switch
        {
            Key.Left => model.At(selected.X - 1, selected.Y), Key.Right => model.At(selected.X == model.Width - 1 ? 0 : selected.X + 1, selected.Y),
            Key.Down => model.At(selected.X, selected.Y - 1), Key.Up => model.At(selected.X, selected.Y == model.Height - 1 ? 0 : selected.Y + 1), _ => null
        };
        if (next is not null) { model.SelectPoolCommand.Execute(next); e.Handled = true; }
    }
}
