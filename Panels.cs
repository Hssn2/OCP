using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

// The panel's layout: up to four equal columns. A child says with Grid.Column and Grid.ColumnSpan where it belongs,
// and drops as high as the ones before it allow.
public class Tiles : Panel
{
    public const int Most = 4;
    const double Gap = 6, One = 160;

    public int Columns = Most;

    // How wide the panel makes this many columns.
    public static double WidthOf(int span) { return span * One + (span - 1) * Gap; }

    // Where a part ends up when there are fewer columns than it was made for.
    public static int Span(int span, int columns) { return Math.Max(1, Math.Min(span, columns)); }
    public static int Column(int column, int span, int columns) { return Math.Max(0, Math.Min(column, columns - Span(span, columns))); }

    // "height" gets the index and width of a part.
    public static List<Rect> Positions(IList<Tuple<int, int>> parts, int columns, double width, Func<int, double, double> height)
    {
        double one = Math.Max(0, (width - (columns - 1) * Gap) / columns);
        var bottoms = new double[columns];
        var places = new List<Rect>();
        for (int i = 0; i < parts.Count; i++)
        {
            int span = Span(parts[i].Item2, columns), column = Column(parts[i].Item1, span, columns);
            double wide = span * one + (span - 1) * Gap, top = bottoms.Skip(column).Take(span).Max(), high = height(i, wide);
            places.Add(new Rect(column * (one + Gap), top, wide, high));
            for (int c = column; c < column + span; c++) bottoms[c] = top + high;
        }
        return places;
    }

    List<UIElement> Shown { get { return Children.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToList(); } }

    List<Rect> Place(List<UIElement> shown, double width, bool measure)
    {
        return Positions(shown.Select(c => Tuple.Create(Grid.GetColumn(c), Grid.GetColumnSpan(c))).ToList(), Columns, width, (i, wide) =>
        {
            if (measure) shown[i].Measure(new Size(wide, double.PositiveInfinity));
            return shown[i].DesiredSize.Height;
        });
    }

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? WidthOf(Columns) : available.Width;
        return new Size(width, Place(Shown, width, true).Select(p => p.Bottom).DefaultIfEmpty(0).Max());
    }

    protected override Size ArrangeOverride(Size final)
    {
        var shown = Shown;
        var places = Place(shown, final.Width, false);
        for (int i = 0; i < shown.Count; i++) shown[i].Arrange(places[i]);
        return final;
    }
}

// Buttons of the same width beside each other, in two rows or in one column where they do not fit.
public class Even : UniformGrid
{
    protected override Size MeasureOverride(Size available)
    {
        double widest = 0;
        foreach (UIElement child in Children)
        {
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            widest = Math.Max(widest, child.DesiredSize.Width);
        }
        Columns = new[] { Children.Count, (Children.Count + 1) / 2 }.FirstOrDefault(c => c * widest <= available.Width);
        if (Columns == 0) Columns = 1;
        return base.MeasureOverride(available);
    }
}

// A value on the right and its name on the left, or below each other where the module is too narrow for both.
public class Row : Panel
{
    bool below;

    protected override Size MeasureOverride(Size available)
    {
        UIElement value = Children[0], name = Children[1];
        var all = new Size(double.PositiveInfinity, double.PositiveInfinity);
        value.Measure(all);
        name.Measure(all);
        double both = value.DesiredSize.Width + name.DesiredSize.Width + 8;
        below = both > available.Width;
        if (!below) return new Size(both, Math.Max(value.DesiredSize.Height, name.DesiredSize.Height));
        foreach (var each in new[] { value, name }) each.Measure(new Size(available.Width, double.PositiveInfinity));
        return new Size(Math.Max(value.DesiredSize.Width, name.DesiredSize.Width), value.DesiredSize.Height + name.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        UIElement value = Children[0], name = Children[1];
        double wide = value.DesiredSize.Width, high = name.DesiredSize.Height;
        name.Arrange(new Rect(0, 0, below ? final.Width : Math.Max(0, final.Width - wide), below ? high : final.Height));
        value.Arrange(below ? new Rect(0, high, final.Width, value.DesiredSize.Height) : new Rect(Math.Max(0, final.Width - wide), 0, wide, final.Height));
        return final;
    }
}
