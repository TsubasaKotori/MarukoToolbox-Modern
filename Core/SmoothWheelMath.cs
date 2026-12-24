using System;

namespace MarukoToolbox.Core;

/// <summary>Smoothing math for <see cref="SmoothWheel"/>, kept free of UI types so it can be unit tested.</summary>
public static class SmoothWheelMath
{
    /// <summary>Scroll distance (in XAML pixels) delivered for one standard 120-unit wheel notch.</summary>
    public const double PixelsPerNotch = 72;

    /// <summary>Fraction of the remaining distance covered per frame (~60 fps).</summary>
    public const double Ease = 0.28;

    /// <summary>Distance below which the glide snaps to its target and the animation stops.</summary>
    public const double SnapDistance = 0.5;

    /// <summary>
    /// Vertical offset change for one wheel event. WinUI reports negative deltas for a notch turned towards the
    /// user (scrolling down), which moves the offset forward, so the sign is flipped here. High-resolution mice
    /// and touchpads send fractions of 120 and get proportionally smaller steps.
    /// </summary>
    public static double OffsetDeltaForWheel(int delta) => -delta * (PixelsPerNotch / 120.0);

    /// <summary>
    /// One eased step towards <paramref name="target"/> (clamped to <c>[0, max]</c>). Returns the target exactly
    /// once it is within <see cref="SnapDistance"/>, so the animation stops after a finite number of frames.
    /// </summary>
    public static double Advance(double current, double target, double max)
    {
        target = Math.Clamp(target, 0, Math.Max(0, max));
        if (Math.Abs(target - current) <= SnapDistance) return target;
        return current + (target - current) * Ease;
    }
}
