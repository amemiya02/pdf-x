using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace PdfX;

/// <summary>
/// The app's motion vocabulary. Everything runs on the compositor, uses the Fluent
/// decelerate curve, and collapses to instant when Windows animations are turned off.
/// </summary>
public static class Motion
{
    private static readonly UISettings Settings = new();

    public static bool Enabled => Settings.AnimationsEnabled;

    public static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(120);
    public static readonly TimeSpan Normal = TimeSpan.FromMilliseconds(200);

    private static CubicBezierEasingFunction Decelerate(Compositor c) =>
        c.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f));

    /// <summary>
    /// Makes an element fade and glide in from <paramref name="from"/> whenever it becomes
    /// visible, and fade out when collapsed. Only X/Y move: see <see cref="Controls.Card"/> for
    /// why the element itself is never lifted on Z.
    /// </summary>
    [DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
    public static void AttachEntrance(UIElement element, Vector2 from, float fromScale = 1f)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);

        var visual = ElementCompositionPreview.GetElementVisual(element);
        var c = visual.Compositor;

        var fadeIn = c.CreateScalarKeyFrameAnimation();
        fadeIn.Target = "Opacity";
        fadeIn.InsertKeyFrame(0f, 0f);
        fadeIn.InsertKeyFrame(1f, 1f);
        fadeIn.Duration = Fast;

        var glide = c.CreateVector3KeyFrameAnimation();
        glide.Target = "Translation";
        glide.InsertKeyFrame(0f, new Vector3(from, 0));
        glide.InsertKeyFrame(1f, Vector3.Zero, Decelerate(c));
        glide.Duration = Normal;

        var show = c.CreateAnimationGroup();
        show.Add(fadeIn);
        show.Add(glide);

        if (fromScale != 1f)
        {
            var grow = c.CreateVector3KeyFrameAnimation();
            grow.Target = "Scale";
            grow.InsertKeyFrame(0f, new Vector3(fromScale, fromScale, 1f));
            grow.InsertKeyFrame(1f, Vector3.One, Decelerate(c));
            grow.Duration = Normal;
            show.Add(grow);
            if (element is FrameworkElement fe)
            {
                void Center() => visual.CenterPoint = new Vector3((float)fe.ActualWidth / 2, (float)fe.ActualHeight / 2, 0);
                fe.SizeChanged += (_, _) => Center();
                Center();
            }
        }

        var fadeOut = c.CreateScalarKeyFrameAnimation();
        fadeOut.Target = "Opacity";
        fadeOut.InsertKeyFrame(0f, 1f);
        fadeOut.InsertKeyFrame(1f, 0f);
        fadeOut.Duration = TimeSpan.FromMilliseconds(90);

        if (!Enabled) return;
        ElementCompositionPreview.SetImplicitShowAnimation(element, show);
        ElementCompositionPreview.SetImplicitHideAnimation(element, fadeOut);
    }

    /// <summary>Animates a visual's opacity to a value (used for the page indicator's idle fade).</summary>
    public static void FadeTo(UIElement element, float opacity, TimeSpan? duration = null)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (!Enabled) { visual.Opacity = opacity; return; }
        var a = visual.Compositor.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(1f, opacity);
        a.Duration = duration ?? Normal;
        visual.StartAnimation("Opacity", a);
    }

    /// <summary>
    /// Drives a layout value (e.g. a column width) from one number to another with the standard
    /// curve. Layout cannot run on the compositor, so this ticks on the UI thread for ~200 ms.
    /// </summary>
    public static void Tween(double from, double to, Action<double> apply, Action? completed = null, TimeSpan? duration = null)
    {
        if (!Enabled || Math.Abs(from - to) < 0.5)
        {
            apply(to);
            completed?.Invoke();
            return;
        }

        var length = (duration ?? Normal).TotalMilliseconds;
        var start = Environment.TickCount64;
        EventHandler<object>? tick = null;
        tick = (_, _) =>
        {
            var t = Math.Clamp((Environment.TickCount64 - start) / length, 0, 1);
            var eased = 1 - Math.Pow(1 - t, 4); // quartic ease-out ≈ the Fluent decelerate curve
            apply(from + (to - from) * eased);
            if (t < 1) return;
            CompositionTarget.Rendering -= tick;
            completed?.Invoke();
        };
        CompositionTarget.Rendering += tick;
    }
}
