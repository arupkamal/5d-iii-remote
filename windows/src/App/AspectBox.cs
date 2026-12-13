using System.Windows;
using System.Windows.Controls;

namespace FiveDIIIRemote.App;

/// <summary>Gives its content the largest centred 3:2 area, the shape of the camera's picture.</summary>
public sealed class AspectBox : Decorator
{
    static Size Fit(Size space)
    {
        var width = Math.Min(space.Width, space.Height * 1.5);
        return double.IsInfinity(width) ? new(960, 640) : new(width, width / 1.5);
    }

    protected override Size MeasureOverride(Size space)
    {
        var size = Fit(space);
        Child?.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size space)
    {
        var size = Fit(space);
        Child?.Arrange(new(new((space.Width - size.Width) / 2, (space.Height - size.Height) / 2), size));
        return space;
    }
}
