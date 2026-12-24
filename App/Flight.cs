using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PackSwitch;

/// <summary>
/// The pack as loose pixels. They lift off at once, hover while the files are really being moved,
/// then fly to where the pack now is. The caller decides when, so the animation never lies.
/// </summary>
public sealed class Flight : FrameworkElement
{
    /// <summary>One pixel in window coordinates.</summary>
    public readonly record struct Bit(Point At, double Size, Color Color, double Opacity);

    sealed class Pixel
    {
        public Bit From, To;
        public Point Now;
        public double Delay, Turn, Reach;
    }

    enum Step { None, Hover, Fly, Wave }

    const double FlyTime = 0.62, Spread = 0.30, WaveTime = 0.75, WaveReach = 460;
    static readonly Color Ice = Color.FromRgb(0xCD, 0xEF, 0xF1);

    readonly Stopwatch _clock = new();
    readonly Random _random = new(7);
    List<Pixel> _pixels = [];
    Step _step;
    double _since;
    Point _impact;
    TaskCompletionSource? _landed;

    double Now => _clock.Elapsed.TotalSeconds;
    double Age => Now - _since;
    public bool Busy => _step is Step.Hover or Step.Fly;

    void Go(Step step)
    {
        if (_step == Step.None && step != Step.None) { _clock.Restart(); CompositionTarget.Rendering += Frame; }
        if (_step != Step.None && step == Step.None) { CompositionTarget.Rendering -= Frame; _pixels = []; }
        _step = step;
        _since = Now;
        InvalidateVisual();
    }

    void Frame(object? s, EventArgs e)
    {
        if (_step == Step.Fly && Age > FlyTime + Spread) { _landed?.TrySetResult(); _landed = null; }
        if (_step == Step.Wave && Age > WaveTime) Go(Step.None);
        else InvalidateVisual();
    }

    public void Lift(IEnumerable<Bit> bits)
    {
        Stop();
        _pixels = bits.Select(b => new Pixel { From = b, Now = b.At, Turn = _random.NextDouble() * Math.PI * 2, Reach = 8 + _random.NextDouble() * 26 }).ToList();
        Go(Step.Hover);
    }

    /// <summary>Ends when every pixel has arrived.</summary>
    public Task FlyTo(IReadOnlyList<Bit> targets)
    {
        if (_pixels.Count == 0 || targets.Count == 0) return Task.CompletedTask;
        double left = _pixels.Min(p => p.From.At.X), width = Math.Max(1, _pixels.Max(p => p.From.At.X) - left);
        var center = targets.Average(t => t.At.X);
        for (var i = 0; i < _pixels.Count; i++)
        {
            var p = _pixels[i];
            p.To = targets[i * targets.Count / _pixels.Count];
            p.From = p.From with { At = p.Now };
            // The side facing the target leaves first.
            var side = (p.From.At.X - left) / width;
            p.Delay = Spread * (0.75 * (center < left ? side : 1 - side) + 0.25 * _random.NextDouble());
        }
        _landed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Go(Step.Fly);
        return _landed.Task;
    }

    public Task Return() => FlyTo(_pixels.Select(p => p.From).ToList());

    /// <summary>A ring of pixels spreads from the impact and fades.</summary>
    public void Wave(Point center) { _impact = center; Go(Step.Wave); }

    public void Stop() { _landed?.TrySetResult(); _landed = null; Go(Step.None); }

    static void Square(DrawingContext dc, Color color, Point c, double size, double opacity)
    {
        if (opacity < 0.02 || size < 0.3) return;
        dc.DrawRectangle(Shade.Of(color, opacity), null, new Rect(c.X - size / 2, c.Y - size / 2, size, size));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var t = Age;
        if (_step == Step.Hover)
            foreach (var p in _pixels)
            {
                var k = 1 - Math.Pow(1 - Math.Min(1, t / 0.4), 3);
                var a = p.Turn + t * 2.2;
                p.Now = new Point(p.From.At.X + Math.Cos(a) * p.Reach * k, p.From.At.Y + Math.Sin(a) * p.Reach * k - 10 * k);
                Square(dc, p.From.Color, p.Now, p.From.Size, Math.Max(p.From.Opacity, 0.5 * k));
            }
        else if (_step == Step.Fly)
            foreach (var p in _pixels)
            {
                var u = Math.Clamp((t - p.Delay) / FlyTime, 0, 1);
                u = u < 0.5 ? 4 * u * u * u : 1 - Math.Pow(-2 * u + 2, 3) / 2;
                Point a = p.From.At, b = p.To.At;
                var arc = Math.Min(170, (b - a).Length * 0.3) * (0.55 + 0.45 * Math.Sin(p.Turn));
                var mid = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2 - arc);
                double q = 1 - u;
                p.Now = new Point(q * q * a.X + 2 * q * u * mid.X + u * u * b.X, q * q * a.Y + 2 * q * u * mid.Y + u * u * b.Y);
                var size = p.From.Size + (p.To.Size - p.From.Size) * u;
                Square(dc, p.From.Color, p.Now, size, Math.Max(0.5, p.From.Opacity) * q + p.To.Opacity * u);
            }
        else if (_step == Step.Wave)
        {
            var k = t / WaveTime;
            var r = WaveReach * (1 - Math.Pow(1 - k, 2.4));
            const double grid = 14, band = 58;
            for (var x = Math.Ceiling((_impact.X - r - band) / grid) * grid; x <= _impact.X + r + band; x += grid)
                for (var y = Math.Ceiling((_impact.Y - r - band) / grid) * grid; y <= _impact.Y + r + band; y += grid)
                {
                    if (x < 0 || y < 0 || x > ActualWidth || y > ActualHeight) continue;
                    var d = Math.Sqrt((x - _impact.X) * (x - _impact.X) + (y - _impact.Y) * (y - _impact.Y));
                    var near = 1 - Math.Abs(d - r) / band;
                    if (near > 0) Square(dc, Ice, new Point(x, y), 1.5 + 4 * near, near * (1 - k) * 0.85);
                }
        }
    }

    // ---- turning things into pixels

    public static List<Bit> FromSphere(string seed, Rect area, Color color) =>
        Sphere.Dots(seed, 0, false).Select(d => new Bit(new Point(area.X + d.X * area.Width, area.Y + d.Y * area.Height), d.Size * area.Width, color, d.Opacity)).ToList();

    /// <summary>
    /// Part of a square that lies inside a card with rounded corners: its middle, and how much is left (0 to 1).
    /// </summary>
    static (Point Middle, double Share) Inside(Rect cell, Rect card, double radius)
    {
        const int n = 8;
        double sx = 0, sy = 0; var hits = 0;
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++)
            {
                double x = cell.X + (i + 0.5) / n * cell.Width, y = cell.Y + (j + 0.5) / n * cell.Height;
                var dx = Math.Max(0, Math.Max(card.X + radius - x, x - (card.Right - radius)));
                var dy = Math.Max(0, Math.Max(card.Y + radius - y, y - (card.Bottom - radius)));
                if (dx * dx + dy * dy > radius * radius) continue;
                sx += x; sy += y; hits++;
            }
        return hits == 0 ? (new Point(cell.X + cell.Width / 2, cell.Y + cell.Height / 2), 0) : (new Point(sx / hits, sy / hits), hits / (double)(n * n));
    }

    /// <summary>Cuts a picture in squares, cropped the way the cards crop it, following their rounded corners.</summary>
    public static List<Bit> FromPicture(BitmapSource source, Rect area, double radius)
    {
        const int cols = 26, rows = 22;
        var k = Math.Max(area.Width / source.PixelWidth, area.Height / source.PixelHeight);
        double cw = area.Width / k / source.PixelWidth, ch = area.Height / k / source.PixelHeight;
        var small = new FormatConvertedBitmap(new TransformedBitmap(source, new ScaleTransform(cols / cw / source.PixelWidth, rows / ch / source.PixelHeight)), PixelFormats.Bgra32, null, 0);
        int w = small.PixelWidth, h = small.PixelHeight;
        var data = new byte[w * h * 4];
        small.CopyPixels(data, w * 4, 0);
        var bits = new List<Bit>(cols * rows);
        for (var y = 0; y < rows; y++)
            for (var x = 0; x < cols; x++)
            {
                var i = (Math.Clamp(y + (h - rows) / 2, 0, h - 1) * w + Math.Clamp(x + (w - cols) / 2, 0, w - 1)) * 4;
                double w1 = area.Width / cols, h1 = area.Height / rows;
                var (middle, share) = Inside(new Rect(area.X + x * w1, area.Y + y * h1, w1, h1), area, radius);
                // Every square stays in the list, even invisible, so both cards match pixel for pixel.
                bits.Add(new Bit(middle, Math.Min(w1, h1) * 0.86 * Math.Sqrt(share), Color.FromRgb(data[i + 2], data[i + 1], data[i]), share > 0.12 ? 1 : 0));
            }
        return bits;
    }
}
