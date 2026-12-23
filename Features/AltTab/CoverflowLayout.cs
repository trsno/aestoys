using System;
using Aestoys.Services;

namespace Aestoys.Features.AltTab;

/// <summary>Where one window goes: position in DIPs around the screen's centre, tilt in degrees.</summary>
internal struct CoverflowPose
{
    public double X, Y, Z, Angle, Pivot, Scale, Opacity;

    public static CoverflowPose Lerp(CoverflowPose a, CoverflowPose b, double t) => new()
    {
        X = a.X + (b.X - a.X) * t, Y = a.Y + (b.Y - a.Y) * t, Z = a.Z + (b.Z - a.Z) * t,
        Angle = a.Angle + (b.Angle - a.Angle) * t, Pivot = a.Pivot + (b.Pivot - a.Pivot) * t,
        Scale = a.Scale + (b.Scale - a.Scale) * t, Opacity = a.Opacity + (b.Opacity - a.Opacity) * t,
    };
}

/// <summary>
/// The maths of the two layouts, shared by both ways of drawing them (<see cref="CoverflowWindow"/> with
/// WPF, <see cref="CompositionCoverflow"/> with the compositor). Sizes in DIPs; <paramref name="cameraZ"/>
/// is the camera's distance.
/// </summary>
internal readonly struct CoverflowLayout(CoverflowSettings settings, double width, double height, double cameraZ, int selected, int count, Func<int, (double W, double H)> size)
{
    public CoverflowPose Pose(int i, double yc) => settings.Style == CoverflowStyle.Timeline ? Stack(i, yc) : Side(i, yc);

    /// <summary>How many windows away from the selected one.</summary>
    public int Depth(int i)
    {
        if (settings.Style == CoverflowStyle.Timeline) return (i - selected + count) % count;
        int k = i - selected;
        if (settings.LoopingMethod == LoopingMethod.Carousel)
        {
            if (k > count / 2) k -= count;
            if (k < -(count - 1) / 2) k += count;
        }
        return Math.Abs(k);
    }

    private double Fit((double W, double H) n)
    {
        double r = Math.Clamp(settings.PreviewToMonitorRatio, 0.05, 1);
        return Math.Min(Math.Min(r * width / n.W, r * height / n.H), 1.5);
    }

    private CoverflowPose Side(int i, double yc)
    {
        int k = i - selected;
        if (settings.LoopingMethod == LoopingMethod.Carousel)
        {
            if (k > count / 2) k -= count;
            if (k < -(count - 1) / 2) k += count;
        }
        var n = size(i);
        double fitSel = Fit(size(selected));
        double s = Fit(n) * Math.Pow(Math.Clamp(settings.CoverflowScalingFactor, 0.05, 1), Math.Abs(k));
        if (k == 0) return new CoverflowPose { X = 0, Y = yc, Z = 0, Angle = 0, Pivot = 0, Scale = s, Opacity = 1 };

        // Classic coverflow: every side window has the same size and the same tilt (outer edge
        // toward the viewer, inner edge away). The first one sits right next to the selected
        // window; the rest follow side by side while there is room and only start to overlap
        // ("stack spacing") when a side holds more windows than fit on screen.
        int d = Math.Abs(k);
        double camZ = cameraZ;
        double a = Math.Clamp(settings.CoverflowWindowAngle, 0, 89) * Math.PI / 180;
        double cos = Math.Cos(a), sin = Math.Sin(a);
        double halfSel = size(selected).W * fitSel / 2;
        double limit = width / 2 - width * 0.02;   // outer edges stay on screen
        int sideCount = settings.LoopingMethod == LoopingMethod.Carousel
            ? (k < 0 ? (count - 1) / 2 : count / 2)
            : (k < 0 ? selected : count - 1 - selected);

        // Same scale for all side windows: the selected window's fit times the scaling factor,
        // capped so a tilted window's outer edge can't run off the screen.
        double f = Math.Clamp(settings.CoverflowScalingFactor, 0.05, 1);
        double sideH = size(selected).H * fitSel * f;              // common height
        double sDesired = sideH / n.H;
        double hw = n.W * sDesired / 2;                               // half width of this window
        double maxHalf = Math.Max(40, (limit - halfSel) / (cos + sin * limit / camZ) / 2);
        if (hw > maxHalf) { sDesired *= maxHalf / hw; hw = maxHalf; }
        s = sDesired;

        // Windows are lined up by their inner edges so a wider window further back can't poke
        // out in front of a narrower one. The inner edge sits back at z = -hw·sin, so perspective
        // pulls it toward the centre; correct for that so it lands just outside the selected window.
        var first = size((selected + (k < 0 ? -1 : 1) + count) % count);
        double hw1 = Math.Min(first.W * (sideH / first.H) / 2, maxHalf);
        double inner1 = (halfSel + 12) * (camZ + hw1 * sin) / camZ;
        // Furthest inner edge that still keeps a window's outer edge on screen.
        double innerMax = limit * (camZ - hw1 * sin) / camZ - 2 * hw1 * cos;
        double sideBySide = 2 * hw1 * cos + 8;
        double spacing = sideCount > 1
            ? Math.Min(sideBySide, Math.Max(Math.Max(1, settings.CoverflowOffsetWidth), (innerMax - inner1) / (sideCount - 1)))
            : 0;
        double x = inner1 + (d - 1) * spacing + hw * cos;
        return new CoverflowPose
        {
            X = k < 0 ? -x : x, Y = yc, Z = 0,
            Angle = k < 0 ? settings.CoverflowWindowAngle : -settings.CoverflowWindowAngle, Pivot = 0, Scale = s,
            Opacity = d > 12 ? 0 : 1,
        };
    }

    private CoverflowPose Stack(int i, double yc)
    {
        int k = (i - selected + count) % count;
        var n = size(i);
        double f = Math.Clamp(settings.TimelineScalingFactor, 0.05, 1);
        double step = settings.TimelineScaleWithDistance ? Math.Sqrt(k) : k;
        double s = Fit(n) * (settings.TimelineScaleWithDistance ? Math.Pow(f, k) : 1);
        double ang = settings.TimelineAngle * Math.PI / 180;
        double d = settings.TimelineDistance;

        // Windows are anchored by their top-left corner (like the GNOME extension), so the
        // ones behind peek out up and to the left of the selected window.
        // The anchor is a fixed box (monitor size × ratio) centred on screen, independent of
        // which window is selected, so the stack stays put while windows move through it.
        double r = Math.Clamp(settings.PreviewToMonitorRatio, 0.05, 1);
        double baseLeft = -r * width / 2 + width * 0.04;
        double baseTop = yc + r * height / 2 - height * 0.02;
        double left = baseLeft - d * Math.Cos(ang) * step;
        double top = baseTop + d * Math.Sin(ang) * step;
        return new CoverflowPose
        {
            // Pivot on the left edge and tilt the right edge away, so no window pokes
            // forward through the ones in front of it.
            X = left,
            Y = top - n.H * s / 2,
            Z = -k * 12,
            Angle = settings.TimelineTiltAngle, Pivot = -0.5, Scale = s,
            Opacity = k > 10 ? 0 : 1,
        };
    }

    public static double Ease(Easing e, double t)
    {
        const double c1 = 1.70158, c3 = c1 + 1;
        return e switch
        {
            Easing.Linear => t,
            Easing.EaseOutQuad => 1 - (1 - t) * (1 - t),
            Easing.EaseOutCubic => 1 - Math.Pow(1 - t, 3),
            Easing.EaseInOutCubic => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2,
            Easing.EaseOutQuint => 1 - Math.Pow(1 - t, 5),
            Easing.EaseInOutQuint => t < 0.5 ? 16 * Math.Pow(t, 5) : 1 - Math.Pow(-2 * t + 2, 5) / 2,
            Easing.EaseOutExpo => t >= 1 ? 1 : 1 - Math.Pow(2, -10 * t),
            Easing.EaseOutBack => 1 + c3 * Math.Pow(t - 1, 3) + c1 * Math.Pow(t - 1, 2),
            Easing.EaseOutElastic => t is 0 or 1 ? t : Math.Pow(2, -10 * t) * Math.Sin((t * 10 - 0.75) * (2 * Math.PI / 3)) + 1,
            Easing.EaseOutBounce => Bounce(t),
            _ => t,
        };

        static double Bounce(double x)
        {
            const double n1 = 7.5625, d1 = 2.75;
            if (x < 1 / d1) return n1 * x * x;
            if (x < 2 / d1) return n1 * (x -= 1.5 / d1) * x + 0.75;
            if (x < 2.5 / d1) return n1 * (x -= 2.25 / d1) * x + 0.9375;
            return n1 * (x -= 2.625 / d1) * x + 0.984375;
        }
    }
}
