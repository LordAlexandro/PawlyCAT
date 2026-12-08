using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Styling;

namespace PawlyCAT.Desktop.Controls;

internal sealed class RestrainedPageTransition
{
    private readonly Animation _pageEntrance = CreateEntrance(TimeSpan.FromMilliseconds(150), 4);
    private readonly Animation _workspaceEntrance = CreateEntrance(TimeSpan.FromMilliseconds(140), 0);

    public Task Start(Visual page, bool isWorkspace, CancellationToken cancellationToken)
    {
        if (isWorkspace)
            return _workspaceEntrance.RunAsync(page, cancellationToken);

        page.RenderTransform = new TranslateTransform();
        return _pageEntrance.RunAsync(page, cancellationToken);
    }

    private static Animation CreateEntrance(TimeSpan duration, double verticalOffset)
    {
        var start = new KeyFrame { Cue = new Cue(0d) };
        start.Setters.Add(new Setter(Visual.OpacityProperty, 0d));
        var end = new KeyFrame { Cue = new Cue(1d) };
        end.Setters.Add(new Setter(Visual.OpacityProperty, 1d));

        if (verticalOffset != 0)
        {
            start.Setters.Add(new Setter(TranslateTransform.YProperty, verticalOffset));
            end.Setters.Add(new Setter(TranslateTransform.YProperty, 0d));
        }

        return new Animation
        {
            Duration = duration,
            Easing = new CubicEaseOut(),
            FillMode = FillMode.Forward,
            Children = { start, end }
        };
    }
}
