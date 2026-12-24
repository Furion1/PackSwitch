using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PackSwitch;

/// <summary>Animations: cards, the deck, and the pack that travels as pixels.</summary>
public partial class MainWindow
{
    static bool Motion => SystemParameters.ClientAreaAnimation;
    static readonly IEasingFunction Ease = new QuarticEase { EasingMode = EasingMode.EaseOut };

    static DoubleAnimation Anim(double from, double to, int ms, int delay = 0) =>
        new(from, to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Ease, BeginTime = TimeSpan.FromMilliseconds(delay) };

    static DoubleAnimation Loop(double from, double to, double seconds)
    {
        var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(a, 30);
        return a;
    }

    /// <summary>Day and night slowly turn on the installed pack's sphere while the window is in use.</summary>
    void Idle(bool on)
    {
        var now = FrontSphere.Light % 1;
        FrontSphere.BeginAnimation(Sphere.LightProperty, on && Motion ? Loop(now, now + 1, 16) : null);
        if (!on) FrontSphere.Light = now;
        Roll.BeginAnimation(RollSwitch.PhaseProperty, on && Motion ? Loop(0, 1, 3.2) : null);
    }

    void OnCardLoaded(object s, RoutedEventArgs e)
    {
        if (!_entrance || !Motion) return;
        var card = (FrameworkElement)s;
        var index = Math.Min(8, _rows.Where(r => !r.IsActive).ToList().IndexOf((PackRow)card.DataContext));
        var move = new TranslateTransform(0, 40);
        card.RenderTransform = move;
        card.Opacity = 0;
        card.BeginAnimation(OpacityProperty, Anim(0, 1, 380, 120 + index * 55));
        move.BeginAnimation(TranslateTransform.YProperty, Anim(40, 0, 520, 120 + index * 55));
    }

    static IEnumerable<T> Find<T>(DependencyObject root) where T : FrameworkElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var x in Find<T>(c)) yield return x;
        }
    }

    static Border Layer(object card, string tag) => ((Grid)card).Children.OfType<Border>().First(b => b.Tag as string == tag);

    // The border lights up around the mouse, and the pack's sphere does one full day.
    void OnCardEnter(object s, MouseEventArgs e)
    {
        var spot = Layer(s, "spot");
        spot.BorderBrush = new RadialGradientBrush(Color.FromRgb(0xCD, 0xEF, 0xF1), Color.FromArgb(0x18, 0xCD, 0xEF, 0xF1))
        { MappingMode = BrushMappingMode.Absolute, RadiusX = 190, RadiusY = 190 };
        OnCardMove(s, e);
        spot.BeginAnimation(OpacityProperty, Anim(spot.Opacity, 1, 200));
        var color = Layer(s, "color");
        color.BeginAnimation(OpacityProperty, Anim(color.Opacity, 1, 350));
        if (Motion && Find<Sphere>((Grid)s).FirstOrDefault() is { } ball)
            ball.BeginAnimation(Sphere.LightProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(1.5)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop });
    }

    void OnCardMove(object s, MouseEventArgs e)
    {
        if (Layer(s, "spot").BorderBrush is RadialGradientBrush { IsFrozen: false } b) b.Center = b.GradientOrigin = e.GetPosition((Grid)s);
    }

    void OnCardLeave(object s, MouseEventArgs e)
    {
        foreach (var tag in new[] { "spot", "color" }) Layer(s, tag).BeginAnimation(OpacityProperty, Anim(Layer(s, tag).Opacity, 0, 220));
    }

    void OnTileEnter(object s, MouseEventArgs e)
    {
        if (Motion) Find<DropArrow>((Button)s).First().BeginAnimation(DropArrow.PhaseProperty, Loop(0, 1, 1.1));
    }

    void OnTileLeave(object s, MouseEventArgs e) => Find<DropArrow>((Button)s).First().BeginAnimation(DropArrow.PhaseProperty, null);

    // ---- the deck

    static TransformGroup Pose(double x, double y, double scale, double angle) =>
        new() { Children = { new ScaleTransform(scale, scale), new RotateTransform(angle), new TranslateTransform(x, y) } };

    static void Glide(FrameworkElement el, (double X, double Y, double Scale, double Angle) from, (double X, double Y, double Scale, double Angle) to, int ms, int delay, IEasingFunction ease)
    {
        var g = Pose(from.X, from.Y, from.Scale, from.Angle);
        el.RenderTransform = g;
        void Go(int i, DependencyProperty p, double a, double b) =>
            g.Children[i].BeginAnimation(p, new DoubleAnimation(a, b, TimeSpan.FromMilliseconds(ms)) { BeginTime = TimeSpan.FromMilliseconds(delay), EasingFunction = ease });
        Go(0, ScaleTransform.ScaleXProperty, from.Scale, to.Scale);
        Go(0, ScaleTransform.ScaleYProperty, from.Scale, to.Scale);
        Go(1, RotateTransform.AngleProperty, from.Angle, to.Angle);
        Go(2, TranslateTransform.XProperty, from.X, to.X);
        Go(2, TranslateTransform.YProperty, from.Y, to.Y);
    }

    static readonly IEasingFunction Spring = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut };
    static readonly IEasingFunction Smooth = new CubicEase { EasingMode = EasingMode.EaseInOut };

    ImageSource Snapshot()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        double w = Front.ActualWidth, h = Front.ActualHeight;
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen()) dc.DrawRectangle(new VisualBrush(Front), null, new Rect(0, 0, w, h));
        var bmp = new RenderTargetBitmap((int)(w * dpi.DpiScaleX), (int)(h * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(v);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>The old card slides out and goes to the back; the next one rises to the front.</summary>
    void Shuffle(ImageSource old)
    {
        Leaving.Source = old;
        Leaving.Visibility = Visibility.Visible;
        Panel.SetZIndex(Leaving, 5);
        Glide(Leaving, (0, 0, 1, 0), (70, -34, 0.96, 9), 260, 0, Ease);
        var fade = Anim(1, 0, 260, 420);
        fade.Completed += (_, _) => Leaving.Visibility = Visibility.Collapsed;
        var turn = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        turn.Tick += (_, _) =>
        {
            turn.Stop();
            Panel.SetZIndex(Leaving, -1);
            Glide(Leaving, (70, -34, 0.96, 9), (0, 48, 0.78, 0), 420, 0, Smooth);
        };
        turn.Start();
        // A delayed animation keeps showing the previous one's last value, so that one is cleared first.
        Leaving.BeginAnimation(OpacityProperty, null);
        Leaving.BeginAnimation(OpacityProperty, fade);

        Glide(Front, (0, 16, 0.925, 0), (0, 0, 1, 0), 520, 200, Spring);
        FrontShade.BeginAnimation(OpacityProperty, null);
        FrontShade.Opacity = _moving ? 0 : 1;
        if (!_moving) FrontShade.BeginAnimation(OpacityProperty, Anim(1, 0, 420, 240));
        var i = 0;
        foreach (var g in new[] { Ghost1, Ghost2, Ghost3 }) Glide(g, (0, 14, 0.96, 0), (0, 0, 1, 0), 460, 240 + 60 * i++, Spring);
    }

    static void CountUp(TextBlock t, int to)
    {
        if (t.Tag is int shown && shown == to) return;
        t.Tag = to;
        if (!Motion || to == 0) { t.Text = to.ToString(); return; }
        var watch = Stopwatch.StartNew();
        t.Text = "0";
        void Tick(object? s, EventArgs e)
        {
            var k = Math.Min(1, watch.ElapsedMilliseconds / 700.0);
            t.Text = Math.Round(to * (1 - Math.Pow(1 - k, 3))).ToString();
            if (k >= 1) CompositionTarget.Rendering -= Tick;
        }
        CompositionTarget.Rendering += Tick;
    }

    /// <summary>Rolls the switch. Nothing happens when it already shows this state.</summary>
    void ShowPower(bool on)
    {
        if (_powered == on) return;
        var ms = _powered is null || !Motion ? 0 : 620;
        _powered = on;
        Roll.BeginAnimation(RollSwitch.ValueProperty, new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Spring });
    }

    // ---- the pack travels as pixels

    Rect Area(FrameworkElement el) => el.TransformToVisual(Pixels).TransformBounds(new Rect(el.RenderSize));

    static readonly Color White = Color.FromRgb(0xF5, 0xF6, 0xF7), IceColor = Color.FromRgb(0xCD, 0xEF, 0xF1);

    /// <summary>Pixels of a stored pack's card. When the card is not on screen, they come from the switch.</summary>
    List<Flight.Bit> CardPixels(PackRow row)
    {
        Packs.UpdateLayout();
        var view = Area(Scroller);
        if (Packs.ItemContainerGenerator.ContainerFromItem(row) is ContentPresenter { IsVisible: true } cell && view.IntersectsWith(Area(cell)))
        {
            if (row.Image is BitmapSource picture) return Flight.FromPicture(picture, Area(Layer(VisualTreeHelper.GetChild(cell, 0), "color")), 26);
            if (Find<Sphere>(cell).FirstOrDefault() is { } ball) return Flight.FromSphere(row.Name, Area(ball), White);
        }
        var r = Area(Roll);
        return Flight.FromSphere(row.Name, new Rect(r.X + 9, r.Y + 9, r.Height - 18, r.Height - 18), White);
    }

    List<Flight.Bit> FrontPixels(PackRow row)
    {
        Front.UpdateLayout();
        // Measured without the deck's own movement, which ends at rest.
        var card = Area(Deck);
        if (row.Image is BitmapSource picture) return Flight.FromPicture(picture, new Rect(card.X, card.Y, Front.ActualWidth, Front.ActualHeight), 30);
        return Flight.FromSphere(row.Name, new Rect(card.X + 26, card.Y + 24, 66, 66), IceColor);
    }

    static Point Middle(List<Flight.Bit> bits) => new(bits.Average(b => b.At.X), bits.Average(b => b.At.Y));

    /// <summary>Opens or closes a round window on an element. With hide, it stays invisible afterwards.</summary>
    static Task Circle(UIElement el, Point center, double from, double to, int ms, bool hide = false)
    {
        var g = new EllipseGeometry(center, from, from);
        el.Clip = g;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = Anim(from, to, ms);
        a.Completed += (_, _) => { el.Clip = hide ? Geometry.Empty : null; done.TrySetResult(); };
        g.BeginAnimation(EllipseGeometry.RadiusXProperty, a);
        g.BeginAnimation(EllipseGeometry.RadiusYProperty, Anim(from, to, ms));
        return done.Task;
    }

    Grid? CardOf(PackRow row)
    {
        Packs.UpdateLayout();
        return Packs.ItemContainerGenerator.ContainerFromItem(row) is ContentPresenter cell && VisualTreeHelper.GetChildrenCount(cell) > 0
            ? VisualTreeHelper.GetChild(cell, 0) as Grid : null;
    }

    /// <summary>Everything on a small card except its background.</summary>
    static IEnumerable<FrameworkElement> Skin(Grid card) => card.Children.OfType<FrameworkElement>().Skip(1);

    /// <summary>Fills a small card from the point of impact, or empties it when its pixels leave.</summary>
    static Task CardCircle(Grid? card, PackRow row, bool fill)
    {
        if (card is null) return Task.CompletedTask;
        var center = row.HasImage ? new Point(card.ActualWidth / 2, card.ActualHeight / 2) : new Point(49, 47);
        if (fill && row.HasImage)
        {
            // The pixels are in color: the photo starts in color too, then fades to black and white.
            var fade = new DoubleAnimationUsingKeyFrames { KeyFrames = { new DiscreteDoubleKeyFrame(1, TimeSpan.Zero), new DiscreteDoubleKeyFrame(1, TimeSpan.FromMilliseconds(380)), new LinearDoubleKeyFrame(0, TimeSpan.FromMilliseconds(900)) } };
            Layer(card, "color").BeginAnimation(OpacityProperty, fade);
        }
        return Task.WhenAll(Skin(card).Select(el => Circle(el, new Point(center.X - el.Margin.Left, center.Y - el.Margin.Top), fill ? 0 : 320, fill ? 320 : 0, fill ? 380 : 220, !fill)));
    }

    Task FillAwaited()
    {
        var row = _rows.FirstOrDefault(r => r.Name == _awaited);
        _awaited = null;
        return row is null ? Task.CompletedTask : CardCircle(CardOf(row), row, true);
    }

    Point FrontCenter(PackRow row) => row.HasImage ? new Point(Front.ActualWidth / 2, Front.ActualHeight / 2) : new Point(59, 57);

    /// <summary>FiveM receives the pack: pixels land, the color spreads from the impact, the switch rolls on.</summary>
    async Task Land(PackRow row)
    {
        var target = FrontPixels(row);
        await Pixels.FlyTo(target);
        var hit = Middle(target);
        var card = Area(Deck);
        Pixels.Wave(hit);
        ShowPower(true);
        ShowCounts(row);
        var bump = Pose(0, 0, 1, 0);
        Front.RenderTransform = bump;
        foreach (var p in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
            bump.Children[0].BeginAnimation(p, new DoubleAnimation(1.045, 1, TimeSpan.FromMilliseconds(520)) { EasingFunction = new ElasticEase { Oscillations = 2, Springiness = 5 } });
        await Task.WhenAll(Circle(Pack, new Point(hit.X - card.X, hit.Y - card.Y), 0, 470, 420), FillAwaited());
    }

    /// <summary>The pack is back in its small card, which only fills when the pixels touch it.</summary>
    async Task TakeOff(PackRow row)
    {
        var target = CardPixels(row);
        await Pixels.FlyTo(target);
        Pixels.Wave(Middle(target));
        var fill = FillAwaited();
        if (CardOf(row) is { } card)
        {
            var bump = new ScaleTransform();
            card.RenderTransformOrigin = new Point(0.5, 0.5);
            card.RenderTransform = bump;
            foreach (var p in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
                bump.BeginAnimation(p, new DoubleAnimation(1.06, 1, TimeSpan.FromMilliseconds(520)) { EasingFunction = new ElasticEase { Oscillations = 2, Springiness = 5 } });
        }
        await Task.WhenAll(fill, Task.Delay(620));
    }

    void ShowCounts(PackRow row) { CountUp(StatMods, row.Mods); CountUp(StatCitizen, row.Citizen); }
}
