using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace Hisingen.App.Views;

/// <summary>
/// The one place Now and its cards decide whether continuous motion may run, and how a live mark
/// breathes. Continuous motion exists only while a state lasts and never under reduced motion.
/// </summary>
internal static class NowMotion
{
    public static readonly TimeSpan Micro = TimeSpan.FromMilliseconds(110);
    public static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(200);
    public static readonly TimeSpan Standard = TimeSpan.FromMilliseconds(320);
    private const int EntranceStaggerLimit = 5;

    private static readonly UISettings? Settings = Create();

    /// <summary>True when the system allows animation (Settings, Accessibility, Visual effects).</summary>
    public static bool AnimationsEnabled
    {
        get
        {
            try
            {
                return Settings?.AnimationsEnabled ?? true;
            }
            catch (Exception)
            {
                return true;
            }
        }
    }

    /// <summary>The system text scale (1 is 100 %).</summary>
    public static double TextScaleFactor
    {
        get
        {
            try
            {
                return Settings?.TextScaleFactor ?? 1d;
            }
            catch (Exception)
            {
                return 1d;
            }
        }
    }

    /// <summary>True when the system asks for reduced motion.</summary>
    public static bool ReducedMotionPreferred => !AnimationsEnabled;

    /// <summary>True when one-shot and continuous motion may run for this surface.</summary>
    public static bool AllowsMotion(bool reducedMotion) => !reducedMotion && AnimationsEnabled;

    private static bool windowMotionAllowed = true;

    /// <summary>
    /// False while the main window is hidden, minimized or deactivated. The host sets it on the
    /// UI thread; every continuous cue (looping pulse) stops while it is false, because a
    /// looping storyboard keeps waking the UI thread for something nobody can see.
    /// </summary>
    public static bool WindowMotionAllowed => windowMotionAllowed;

    /// <summary>Raised on the UI thread when <see cref="WindowMotionAllowed"/> flips.</summary>
    public static event Action? WindowMotionChanged;

    public static void SetWindowMotionAllowed(bool allowed)
    {
        if (windowMotionAllowed == allowed)
        {
            return;
        }

        windowMotionAllowed = allowed;
        WindowMotionChanged?.Invoke();
    }

    /// <summary>Whether a looping cue may run: reader preference, system setting and window state.</summary>
    public static bool AllowsContinuousMotion(bool reducedMotion) =>
        ContinuousMotionPermitted(reducedMotion, AnimationsEnabled, windowMotionAllowed);

    /// <summary>The pure rule behind <see cref="AllowsContinuousMotion"/>.</summary>
    internal static bool ContinuousMotionPermitted(
        bool reducedMotion, bool animationsEnabled, bool windowAllowed) =>
        !reducedMotion && animationsEnabled && windowAllowed;

    /// <summary>The capped delay for a card arriving in reading order.</summary>
    public static TimeSpan EntranceDelay(int index) =>
        TimeSpan.FromMilliseconds(Math.Clamp(index, 0, EntranceStaggerLimit) * 40);

    /// <summary>A card fade-in with the reading-order stagger capped by the shared motion contract.</summary>
    public static Storyboard CreateEntrance(DependencyObject target, int index)
    {
        var animation = Opacity(target, 0d, 1d, Standard, EntranceDelay(index));
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        return storyboard;
    }

    /// <summary>A short opacity response for a changed glyph or state.</summary>
    public static Storyboard CreateStateFade(DependencyObject target, double from = 0.35d)
    {
        var animation = Opacity(target, from, 1d, Fast, TimeSpan.Zero);
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        return storyboard;
    }

    /// <summary>A direct control press: a small, immediate compression with no overshoot.</summary>
    public static Storyboard CreatePress(DependencyObject target, bool pressed)
    {
        var value = pressed ? 0.98d : 1d;
        var storyboard = new Storyboard();
        storyboard.Children.Add(Scale(target, "ScaleX", value));
        storyboard.Children.Add(Scale(target, "ScaleY", value));
        return storyboard;
    }

    /// <summary>A slow opacity breath on <paramref name="target"/>; the caller begins and stops it.</summary>
    public static Storyboard CreateBreath(DependencyObject target, TimeSpan halfPeriod, double lowest = 0.35d)
    {
        var animation = new DoubleAnimation
        {
            From = 1d,
            To = lowest,
            Duration = new Duration(halfPeriod),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EnableDependentAnimation = true,
            EasingFunction = EaseOut()
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, "Opacity");
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        return storyboard;
    }

    /// <summary>Continuous fan rotation; the caller stops it when the state or visibility ends.</summary>
    public static Storyboard CreateSpin(DependencyObject target, TimeSpan cycle)
    {
        var animation = new DoubleAnimation
        {
            From = 0d,
            To = 360d,
            Duration = new Duration(cycle),
            RepeatBehavior = RepeatBehavior.Forever,
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, "Angle");
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        return storyboard;
    }

    private static DoubleAnimation Opacity(
        DependencyObject target,
        double from,
        double to,
        TimeSpan duration,
        TimeSpan beginTime)
    {
        var animation = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = new Duration(duration),
            BeginTime = beginTime,
            EnableDependentAnimation = true,
            EasingFunction = EaseOut()
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, "Opacity");
        return animation;
    }

    private static DoubleAnimation Scale(DependencyObject target, string property, double to)
    {
        var animation = new DoubleAnimation
        {
            To = to,
            Duration = new Duration(Micro),
            EnableDependentAnimation = true,
            EasingFunction = EaseOut()
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        return animation;
    }

    private static CubicEase EaseOut() =>
        new() { EasingMode = EasingMode.EaseOut };

    private static UISettings? Create()
    {
        try
        {
            return new UISettings();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
