using System.Windows;
using System.Windows.Media;

namespace PackSwitch;

/// <summary>Base for the small drawings: every property change redraws.</summary>
public abstract class Drawn : FrameworkElement
{
    protected static DependencyProperty Prop<T>(string name, Type owner, T value) =>
        DependencyProperty.Register(name, typeof(T), owner, new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty InkProperty = Prop<Brush>(nameof(Ink), typeof(Drawn), Brushes.White);
    public Brush Ink { get => (Brush)GetValue(InkProperty); set => SetValue(InkProperty, value); }

    protected static void Dot(DrawingContext dc, Brush ink, double cx, double cy, double size, double opacity = 1)
    {
        if (size < 0.2 || opacity < 0.01) return;
        dc.DrawRoundedRectangle(Shade.Of(((SolidColorBrush)ink).Color, opacity), null, new Rect(cx - size / 2, cy - size / 2, size, size), size * 0.18, size * 0.18);
    }
}

/// <summary>Ready-made translucent brushes. Thousands of small dots with their own opacity layer would be far too slow.</summary>
public static class Shade
{
    static readonly Dictionary<Color, Brush> Known = [];

    public static Brush Of(Color c, double opacity)
    {
        // 32 levels of opacity are enough for the eye and keep the list short.
        c.A = (byte)(Math.Round(Math.Clamp(opacity, 0, 1) * 32) / 32 * 255);
        if (Known.TryGetValue(c, out var b)) return b;
        // Photos bring many colors: start over rather than grow forever.
        if (Known.Count > 20000) Known.Clear();
        b = new SolidColorBrush(c);
        b.Freeze();
        return Known[c] = b;
    }
}

/// <summary>A pixel sphere lit from an angle that depends on the pack's name. Light goes from 0 to 1 for a full turn.</summary>
public sealed class Sphere : Drawn
{
    public static readonly DependencyProperty SeedProperty = Prop(nameof(Seed), typeof(Sphere), "");
    public static readonly DependencyProperty LightProperty = Prop(nameof(Light), typeof(Sphere), 0.0);
    public static readonly DependencyProperty InvertProperty = Prop(nameof(Invert), typeof(Sphere), false);
    public string Seed { get => (string)GetValue(SeedProperty); set => SetValue(SeedProperty, value); }
    public double Light { get => (double)GetValue(LightProperty); set => SetValue(LightProperty, value); }
    /// <summary>For dark dots on a light card: dots then grow in the shadow.</summary>
    public bool Invert { get => (bool)GetValue(InvertProperty); set => SetValue(InvertProperty, value); }

    const int N = 15;

    static double Hash(string s)
    {
        var h = 2166136261u;
        foreach (var c in s) h = (h ^ c) * 16777619u;
        h ^= h >> 15;
        return h % 1000 / 1000.0;
    }

    /// <summary>Dots of the sphere in a 1 x 1 square: center, size and opacity.</summary>
    public static IEnumerable<(double X, double Y, double Size, double Opacity)> Dots(string seed, double light, bool invert)
    {
        // The resting angle always shows a good part of the lit side.
        var a = Math.PI * (0.12 + Hash(seed) * 0.76) + light * Math.PI * 2;
        double lx = Math.Cos(a), ly = -0.25 - 0.45 * Hash(seed + "y"), lz = Math.Sin(a);
        var len = Math.Sqrt(lx * lx + ly * ly + lz * lz);
        for (var row = 0; row < N; row++)
            for (var col = 0; col < N; col++)
            {
                double x = (col + 0.5) / N * 2 - 1, y = (row + 0.5) / N * 2 - 1, d = x * x + y * y;
                if (d > 1) continue;
                var lit = Math.Max(0, (x * lx + y * ly + Math.Sqrt(1 - d) * lz) / len);
                var v = invert ? 1 - lit * 0.92 : lit;
                // A checker in the half tones keeps the pixel look.
                if (v is > 0.12 and < 0.55 && (row + col) % 2 == 0) v *= 0.55;
                yield return ((col + 0.5) / N, (row + 0.5) / N, (0.22 + 0.66 * Math.Sqrt(v)) / N, 0.22 + 0.78 * v);
            }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size < 1) return;
        foreach (var d in Dots(Seed, Light, Invert)) Dot(dc, Ink, d.X * size, d.Y * size, d.Size * size, d.Opacity);
    }
}

/// <summary>
/// The on/off switch: the pack's own sphere rolls along a track of pixels and lights those it has passed.
/// Value goes from 0 (off) to 1 (on). Phase runs a slow wave through the lit pixels.
/// </summary>
public sealed class RollSwitch : Drawn
{
    public static readonly DependencyProperty ValueProperty = Prop(nameof(Value), typeof(RollSwitch), 0.0);
    public static readonly DependencyProperty PhaseProperty = Prop(nameof(Phase), typeof(RollSwitch), 0.0);
    public static readonly DependencyProperty SeedProperty = Prop(nameof(Seed), typeof(RollSwitch), "");
    public static readonly DependencyProperty LitProperty = Prop<Brush>(nameof(Lit), typeof(RollSwitch), Brushes.White);
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Phase { get => (double)GetValue(PhaseProperty); set => SetValue(PhaseProperty, value); }
    public string Seed { get => (string)GetValue(SeedProperty); set => SetValue(SeedProperty, value); }
    public Brush Lit { get => (Brush)GetValue(LitProperty); set => SetValue(LitProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, r = h / 2 - 9, step = 7;
        if (w < h || r < 4) return;
        var x0 = h / 2 + (w - h) * Math.Clamp(Value, -0.05, 1.05);
        int cols = (int)((w - 16) / step), rows = (int)((h - 16) / step);
        double ox = (w - (cols - 1) * step) / 2, oy = (h - (rows - 1) * step) / 2, corner = h / 2 - 7;
        for (var cx = 0; cx < cols; cx++)
            for (var cy = 0; cy < rows; cy++)
            {
                double x = ox + cx * step, y = oy + cy * step;
                // Stay inside the pill's rounded ends.
                var end = x < h / 2 ? h / 2 - x : x > w - h / 2 ? x - (w - h / 2) : 0;
                if (end * end + (y - h / 2) * (y - h / 2) > corner * corner) continue;
                var gap = Math.Sqrt((x - x0) * (x - x0) + (y - h / 2) * (y - h / 2));
                if (gap < r + 3 + 3 * Math.Clamp(Value, 0, 1)) continue;
                var passed = Math.Clamp((x0 - x) / 14, 0, 1) * Math.Clamp(Value * 3, 0, 1);
                var wave = 0.5 + 0.5 * Math.Cos((x / w - Phase) * Math.PI * 2 + cy * 0.35);
                Dot(dc, passed > 0 ? Lit : Ink, x, y, 2.2 + 1.8 * passed * wave, 0.13 + passed * (0.12 + 0.45 * wave));
            }
        var on = Math.Clamp(Value, 0, 1);
        foreach (var d in Sphere.Dots(Seed, Value, false))
        {
            double x = x0 - r + d.X * r * 2, y = h / 2 - r + d.Y * r * 2;
            Dot(dc, Ink, x, y, d.Size * r * 2, d.Opacity * (1 - on) * 0.75);
            // Once on, even the dark side glows, so the sphere stands out from the track.
            Dot(dc, Lit, x, y, Math.Max(d.Size, 0.05) * r * 2, Math.Max(d.Opacity, 0.42) * on);
        }
    }
}

/// <summary>Half gauge with a needle.</summary>
public sealed class Gauge : Drawn
{
    public static readonly DependencyProperty ValueProperty = Prop(nameof(Value), typeof(Gauge), 0.0);
    public static readonly DependencyProperty TrackProperty = Prop<Brush>(nameof(Track), typeof(Gauge), Brushes.Gray);
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        var r = Math.Min(ActualWidth / 2, ActualHeight - 5);
        if (r < 8) return;
        var c = new Point(ActualWidth / 2, r);
        var v = Math.Clamp(Value, 0, 1);
        Sector(dc, Track, c, r, 0, 1);
        if (v > 0.002) Sector(dc, Ink, c, r, 0, v);
        var a = Math.PI * (1 - v);
        var tip = new Point(c.X + Math.Cos(a) * r * 0.86, c.Y - Math.Sin(a) * r * 0.86);
        var pen = new Pen(Brushes.White, 4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(0x1A, 0x1B, 0x20)), 9) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, c, tip);
        dc.DrawLine(pen, c, tip);
        dc.DrawEllipse(Brushes.White, null, c, 5, 5);
    }

    static void Sector(DrawingContext dc, Brush b, Point c, double r, double from, double to)
    {
        Point P(double t, double k) => new(c.X - Math.Cos(Math.PI * t) * r * k, c.Y - Math.Sin(Math.PI * t) * r * k);
        const double inner = 0.56;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(from, 1), true, true);
            ctx.ArcTo(P(to, 1), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
            ctx.LineTo(P(to, inner), false, false);
            ctx.ArcTo(P(from, inner), new Size(r * inner, r * inner), 0, false, SweepDirection.Counterclockwise, false, false);
        }
        g.Freeze();
        dc.DrawGeometry(b, null, g);
    }
}

/// <summary>Pixel progress bar. Without a known length, a wave runs through it (Phase).</summary>
public sealed class DotBar : Drawn
{
    public static readonly DependencyProperty ValueProperty = Prop(nameof(Value), typeof(DotBar), 0.0);
    public static readonly DependencyProperty PhaseProperty = Prop(nameof(Phase), typeof(DotBar), 0.0);
    public static readonly DependencyProperty MeasuredProperty = Prop(nameof(Measured), typeof(DotBar), false);
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Phase { get => (double)GetValue(PhaseProperty); set => SetValue(PhaseProperty, value); }
    public bool Measured { get => (bool)GetValue(MeasuredProperty); set => SetValue(MeasuredProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        const int rows = 4;
        var cell = ActualHeight / rows;
        var cols = (int)(ActualWidth / cell);
        for (var x = 0; x < cols; x++)
            for (var y = 0; y < rows; y++)
            {
                var t = (x + y * 0.5) / cols;
                var wave = Math.Max(0, 1 - Math.Abs(((t - Phase * 1.3 + 1.45) % 1.3) - 0.15) * 7);
                var on = Measured ? (t < Value ? 0.8 + 0.2 * wave : 0) : wave;
                Dot(dc, Ink, (x + 0.5) * cell, (y + 0.5) * cell, cell * (0.35 + 0.4 * on), 0.18 + 0.82 * on);
            }
    }
}

/// <summary>Pixel arrow whose rows light up downwards (Phase), for the import areas.</summary>
public sealed class DropArrow : Drawn
{
    public static readonly DependencyProperty PhaseProperty = Prop(nameof(Phase), typeof(DropArrow), 0.6);
    public double Phase { get => (double)GetValue(PhaseProperty); set => SetValue(PhaseProperty, value); }
    static readonly string[] Map =
    [
        "....##....", "....##....", "....##....", "....##....", ".#..##..#.", ".##.##.##.", "..######..", "...####...", "....##....", "..........", "##########",
    ];

    /// <summary>Cells of the arrow, 10 wide and 11 high.</summary>
    public static IEnumerable<(int X, int Y, double Opacity)> Dots(double phase)
    {
        for (var y = 0; y < 11; y++)
            for (var x = 0; x < 10; x++)
                if (Map[y][x] == '#') yield return (x, y, 0.45 + 0.55 * Math.Max(0, 1 - Math.Abs(y / 11.0 - (phase * 1.8 - 0.4)) * 2.6));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var cell = Math.Min(ActualWidth / 10, ActualHeight / 11);
        foreach (var (x, y, opacity) in Dots(Phase)) Dot(dc, Ink, (x + 0.5) * cell, (y + 0.5) * cell, cell * 0.82, opacity);
    }
}
