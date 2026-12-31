using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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

    /// <summary>How much a pressed element shrinks: about three points on each side, whatever its size.</summary>
    public static double PressedScale(double width, double height) => Math.Clamp(1 - 6 / Math.Max(1, Math.Max(width, height)), 0.92, 1);

    /// <summary>An element gives way under the finger and comes back when it is let go. A quick click shows both.</summary>
    /// <param name="wasQuick">The way down has had no time to be seen, so it is played together with the way back.</param>
    public static void Press(FrameworkElement element, bool isDown, bool wasQuick = false)
    {
        if (element.ActualWidth <= 0)
            return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (!IsOn)
        {
            visual.StopAnimation("Scale");
            visual.Scale = Vector3.One;
            return;
        }
        visual.CenterPoint = new Vector3((float)element.ActualWidth / 2, (float)element.ActualHeight / 2, 0);
        var small = (float)PressedScale(element.ActualWidth, element.ActualHeight);
        var ease = Ease(visual.Compositor);
        var scale = visual.Compositor.CreateVector3KeyFrameAnimation();
        if (!isDown && wasQuick)
            scale.InsertKeyFrame(0.3f, new Vector3(small, small, 1), ease);
        scale.InsertKeyFrame(1, isDown ? new Vector3(small, small, 1) : Vector3.One, ease);
        scale.Duration = TimeSpan.FromMilliseconds(isDown ? 100 : wasQuick ? 280 : 200);
        visual.StartAnimation("Scale", scale);
    }

    /// <summary>Changes the sign of an icon with a small jump, so that the eye catches the answer to a click.</summary>
    public static void Swap(FontIcon icon, string glyph)
    {
        if (icon.Glyph == glyph)
            return;
        icon.Glyph = glyph;
        if (icon.IsLoaded)
            Pop(icon);
    }

    public static void Pop(FrameworkElement element)
    {
        if (!IsOn || element.ActualWidth <= 0)
            return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.CenterPoint = new Vector3((float)element.ActualWidth / 2, (float)element.ActualHeight / 2, 0);
        var ease = Ease(visual.Compositor);
        var scale = visual.Compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(0, new Vector3(0.7f, 0.7f, 1));
        scale.InsertKeyFrame(0.55f, new Vector3(1.1f, 1.1f, 1), ease);
        scale.InsertKeyFrame(1, Vector3.One, ease);
        scale.Duration = TimeSpan.FromMilliseconds(260);
        visual.StartAnimation("Scale", scale);
    }

    /// <summary>When its neighbours come or go, the element glides to its new place instead of jumping there.</summary>
    public static void GlideOnMove(UIElement element)
    {
        if (!IsOn)
            return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var glide = visual.Compositor.CreateVector3KeyFrameAnimation();
        glide.Target = "Offset";
        glide.InsertExpressionKeyFrame(1, "this.FinalValue", Ease(visual.Compositor));
        glide.Duration = TimeSpan.FromMilliseconds(260);
        var moves = visual.Compositor.CreateImplicitAnimationCollection();
        moves["Offset"] = glide;
        visual.ImplicitAnimations = moves;
    }

    /// <summary>Fades an element in when it is added to the window or becomes visible.</summary>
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
