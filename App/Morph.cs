using System.Windows;
using System.Windows.Media;

namespace PackSwitch;

/// <summary>
/// The picture of the first-start guide: the same pixels fly from one shape to the next.
/// Shapes: loose dust, a sphere, three stored packs, an arrow. Phase keeps the shape alive.
/// </summary>
public sealed class Morph : Drawn
{
    public static readonly DependencyProperty ProgressProperty = Prop(nameof(Progress), typeof(Morph), 1.0);
    public static readonly DependencyProperty PhaseProperty = Prop(nameof(Phase), typeof(Morph), 0.0);
    public static readonly DependencyProperty LitProperty = Prop<Brush>(nameof(Lit), typeof(Morph), Brushes.White);
    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public double Phase { get => (double)GetValue(PhaseProperty); set => SetValue(PhaseProperty, value); }
    public Brush Lit { get => (Brush)GetValue(LitProperty); set => SetValue(LitProperty, value); }

    /// <summary>Shape the pixels come from, then shape they go to: 0 dust, 1 sphere, 2 packs, 3 arrow.</summary>
    public int From { get; set; }
    public int To { get; set; } = 1;

    const int N = 180;
    readonly record struct Bit(double X, double Y, double Size, double Opacity, bool Lit);

    /// <summary>The same every time, so a change of language does not shuffle the pixels.</summary>
    static readonly double[] Chance = [.. new Random(11) is var r ? Enumerable.Range(0, N * 3).Select(_ => r.NextDouble()) : []];

    /// <summary>Always N pixels, in a 300 x 220 area. Pixels a shape does not need lie invisible on another one.</summary>
    static Bit[] Shape(int shape, double phase)
    {
        var bits = new List<Bit>(N);
        if (shape == 0)
            for (var i = 0; i < N; i++) bits.Add(new(-90 + Chance[i] * 480, -40 + Chance[N + i] * 300, 3 + 4 * Chance[2 * N + i], 0, true));
        else if (shape == 1)
            bits.AddRange(Sphere.Dots("FiveM", phase, false).Select(d => new Bit(55 + d.X * 190, 15 + d.Y * 190, d.Size * 190, d.Opacity, true)));
        else if (shape == 2)
        {
            // Each pack comes forward in turn.
            for (var card = 0; card < 3; card++)
            {
                var near = Math.Max(0, 1 - Math.Abs((phase * 3 - card - 0.5 + 4.5) % 3 - 1.5) * 1.5);
                for (var y = 0; y < 8; y++)
                    for (var x = 0; x < 7; x++)
                    {
                        if (x is 0 or 6 && y is 0 or 7) continue;
                        bits.Add(new(18 + card * 96 + (x + 0.5) * 10.5, 66 - 16 * near + (y + 0.5) * 11.5, 6.4 + 1.8 * near, 0.3 + 0.7 * near, near > 0.25));
                    }
            }
        }
        else
            bits.AddRange(DropArrow.Dots(phase).SelectMany(d => new[] { (0.27, 0.27), (0.73, 0.27), (0.27, 0.73), (0.73, 0.73) }.Select(q =>
                new Bit(65 + (d.X + q.Item1) * 17, 14 + (d.Y + q.Item2) * 17.5, 6.8, d.Opacity, true))));
        for (var i = 0; bits.Count < N; i++) bits.Add(bits[i] with { Opacity = 0 });
        return [.. bits];
    }

    protected override void OnRender(DrawingContext dc)
    {
        var k = Math.Min(ActualWidth / 300, ActualHeight / 220);
        if (k <= 0) return;
        double ox = (ActualWidth - 300 * k) / 2, oy = (ActualHeight - 220 * k) / 2;
        var to = Shape(To, Phase);
        var from = Progress < 1 ? Shape(From, Phase) : to;
        for (var i = 0; i < N; i++)
        {
            // Every pixel leaves a little later than the one before, on its own curve.
            var u = Math.Clamp((Progress - Chance[i] * 0.4) / 0.6, 0, 1);
            u = u < 0.5 ? 4 * u * u * u : 1 - Math.Pow(-2 * u + 2, 3) / 2;
            Bit a = from[i], b = to[i];
            double bend = Math.Sin(u * Math.PI) * (Chance[N + i] - 0.5) * 90, q = 1 - u;
            Dot(dc, (u < 0.5 ? a.Lit : b.Lit) ? Lit : Ink, ox + (a.X * q + b.X * u + bend * 0.5) * k, oy + (a.Y * q + b.Y * u - Math.Abs(bend) * 0.6) * k,
                (a.Size * q + b.Size * u) * k, a.Opacity * q + b.Opacity * u + (Progress < 1 ? 0.35 * Math.Sin(u * Math.PI) : 0));
        }
    }
}
