using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using System.Numerics;
using Windows.UI.ViewManagement;

namespace TExplorer;

/// <summary>Short movements that show where things come from. They run outside the UI thread and never hold up input.</summary>
internal static class Motion
{
    private static readonly UISettings Settings = new();

    /// <summary>False when the user has turned animations off in Windows.</summary>
    public static bool IsOn => Settings.AnimationsEnabled;

    private static readonly TimeSpan HoverTime = TimeSpan.FromMilliseconds(220);

    /// <summary>For the background of what lights up under the pointer. The brushes are HoverBrush and HoverOffBrush.</summary>
    public static BrushTransition? Hover() => IsOn ? new BrushTransition { Duration = HoverTime } : null;

    public static ScalarTransition? HoverOpacity() => IsOn ? new ScalarTransition { Duration = HoverTime } : null;

    /// <summary>Lets an element appear while it glides to its place.</summary>
    public static void Enter(UIElement element, double fromX = 0, double fromY = 0, int milliseconds = 240)
    {
        if (!IsOn)
            return;
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var ease = Ease(visual.Compositor);
        var duration = TimeSpan.FromMilliseconds(milliseconds);

        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, ease);
        fade.Duration = duration;
        visual.StartAnimation("Opacity", fade);

        var glide = visual.Compositor.CreateVector3KeyFrameAnimation();
        glide.InsertKeyFrame(0, new Vector3((float)fromX, (float)fromY, 0));
        glide.InsertKeyFrame(1, Vector3.Zero, ease);
        glide.Duration = duration;
        visual.StartAnimation("Translation", glide);
    }

    /// <summary>Fades an element in when it is added to the window.</summary>
    public static void FadeIn(UIElement element) => ElementCompositionPreview.SetImplicitShowAnimation(element, IsOn ? Fade(element, 0, 1, 180) : null);

    /// <summary>Fades an element out when it is removed. It gets no input meanwhile. Not for elements with a video.</summary>
    public static void FadeOut(UIElement element) => ElementCompositionPreview.SetImplicitHideAnimation(element, IsOn ? Fade(element, 1, 0, 140) : null);

    public static void NoFadeOut(UIElement element) => ElementCompositionPreview.SetImplicitHideAnimation(element, null);

    private static ScalarKeyFrameAnimation Fade(UIElement element, float from, float to, int milliseconds)
    {
        var compositor = ElementCompositionPreview.GetElementVisual(element).Compositor;
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.Target = "Opacity";
        fade.InsertKeyFrame(0, from);
        fade.InsertKeyFrame(1, to, Ease(compositor));
        fade.Duration = TimeSpan.FromMilliseconds(milliseconds);
        return fade;
    }

    // Starts fast and settles gently.
    private static CubicBezierEasingFunction Ease(Compositor compositor) =>
        compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.7f), new Vector2(0.1f, 1));
}
