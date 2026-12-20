using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Styling;

namespace LemonNeo.Desktop.Controls.Navigation;

internal static class SlideFadeTransition
{
    public static async Task RunAsync(Visual view, bool back)
    {
        var transform = view.RenderTransform;
        var opacity = view.Opacity;
        try
        {
            view.RenderTransform = new TranslateTransform();
            await CreateAnimation(back ? -32 : 32, opacity).RunAsync(view);
        }
        finally
        {
            view.RenderTransform = transform;
            view.Opacity = opacity;
        }
    }

    private static Animation CreateAnimation(double startY, double opacity)
    {
        return new Animation
        {
            Duration = TimeSpan.FromMilliseconds(220),
            Easing = new CubicEaseOut(),
            FillMode = FillMode.None,
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0),
                    Setters =
                    {
                        new Setter(TranslateTransform.YProperty, startY), new Setter(Visual.OpacityProperty, 0d)
                    }
                },
                new KeyFrame
                {
                    Cue = new Cue(1),
                    Setters =
                    {
                        new Setter(TranslateTransform.YProperty, 0d), new Setter(Visual.OpacityProperty, opacity)
                    }
                }
            }
        };
    }
}
