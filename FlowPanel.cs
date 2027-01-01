using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace TExplorer;

/// <summary>Buttons in a row; those that do not fit go to the next one.</summary>
internal sealed partial class FlowPanel : Panel
{
    public double Spacing { get; init; } = 8;

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children)
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        return Place(availableSize.Width, (_, _) => { });
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Place(finalSize.Width, (child, place) => child.Arrange(place));
        return finalSize;
    }

    private Size Place(double width, Action<UIElement, Rect> put)
    {
        double x = 0, y = 0, row = 0, widest = 0;
        foreach (var child in Children)
        {
            var size = child.DesiredSize;
            if (size.Width == 0)
                continue; // Hidden.
            if (x > 0 && x + size.Width > width)
            {
                y += row + Spacing;
                (x, row) = (0, 0);
            }
            put(child, new Rect(x, y, size.Width, size.Height));
            x += size.Width;
            widest = Math.Max(widest, x);
            x += Spacing;
            row = Math.Max(row, size.Height);
        }
        return new Size(widest, y + row);
    }
}
