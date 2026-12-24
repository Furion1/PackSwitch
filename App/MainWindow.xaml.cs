using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using PackSwitch.Core;

namespace PackSwitch;

public partial class MainWindow : Window
{
    readonly Engine _engine;
    readonly Updates? _updates;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly DispatcherTimer _toastTimer = new();
    readonly DispatcherTimer _dragTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    Func<Task>? _notice, _toast;
    List<PackRow> _rows = [];
    bool _busy, _working, _entrance = true, _unsaved, _moving;
    bool? _powered;
    string? _shown;
    /// <summary>Pack whose small card stays empty until its pixels arrive.</summary>
    string? _awaited;

    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(nameof(Columns), typeof(int), typeof(MainWindow), new PropertyMetadata(3));
    public int Columns { get => (int)GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }
    public static readonly DependencyProperty CanSwitchProperty = DependencyProperty.Register(nameof(CanSwitch), typeof(bool), typeof(MainWindow), new PropertyMetadata(true));
    public bool CanSwitch { get => (bool)GetValue(CanSwitchProperty); set => SetValue(CanSwitchProperty, value); }

    /// <summary>The user showed where GTA V is.</summary>
    public event Action<string>? GtaChosen;
    public event Action<string>? LanguageChosen;

    PackRow? ActiveRow => _rows.FirstOrDefault(r => r.IsActive);

    /// <param name="guide">Step of the first-start guide to begin with, -1 for none.</param>
    /// <param name="resumed">The window replaces another one of the same session, after a change of language.</param>
    public MainWindow(Engine engine, string? import = null, Updates? updates = null, bool resumed = false, int guide = -1)
    {
        _engine = engine;
        Errors = new Report(Path.Combine(engine.Library, "_errors.log"));
        _updates = updates;
        // Also picks the right shapes for characters that Chinese and Japanese share.
        Language = XmlLanguage.GetLanguage(Culture.IetfLanguageTag);
        // Urbanist has no Cyrillic, Chinese or Japanese: the next fonts fill in.
        var fill = Current switch { "zh" => ", Microsoft YaHei UI", "ja" => ", Yu Gothic UI, Meiryo UI", _ => ", Segoe UI" };
        Application.Current.Resources["BodyFont"] = new FontFamily(new Uri("pack://application:,,,/"), "/PackSwitch;component/Fonts/#Urbanist" + fill);
        InitializeComponent();
        _timer.Tick += async (_, _) => { if (!_busy) await RefreshStatus(); };
        _toastTimer.Tick += (_, _) => { if (!Toast.IsMouseOver && !Toast.IsKeyboardFocusWithin) HideToast(); };
        _dragTimer.Tick += (_, _) => { _dragTimer.Stop(); DropHint.Visibility = Visibility.Collapsed; };
        Activated += (_, _) => Idle(true);
        // Nothing keeps moving while the user plays.
        Deactivated += (_, _) => Idle(false);
        SourceInitialized += (_, _) =>
        {
            var dark = 1;
            _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, sizeof(int));
        };
        Loaded += async (_, _) =>
        {
            if (guide >= 0) Guide.Visibility = Visibility.Visible;
            await Do(async () =>
            {
                await Refresh();
                if (_engine.RecoveredAtStart && !resumed)
                    await Ask(T("Switch undone"), T("The last pack switch was interrupted. Everything has been put back as it was."), null, "OK");
            });
            _entrance = false;
            if (guide >= 0) ShowGuide(guide);
            _timer.Start();
            if (_updates is { Applied: true } && !resumed) ShowToast(T($"PackSwitch is now version {Updates.Current}."));
            _ = WatchUpdates();
            if (import is not null) await Do(() => Import([import]));
        };
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    // ---- window frame and motion

    void OnMinimize(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void OnMaximize(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void OnCloseWindow(object s, RoutedEventArgs e) => Close();

    void OnStateChanged(object? s, EventArgs e)
    {
        var max = WindowState == WindowState.Maximized;
        // A maximized window with a custom frame hangs over the screen edges by the frame's size.
        Shell.Margin = max ? new Thickness(7) : new Thickness(0);
        MaxButton.Content = max ? "\uE923" : "\uE922";
        AutomationProperties.SetName(MaxButton, max ? T("Restore") : T("Maximize"));
    }

    void OnSizeChanged(object s, SizeChangedEventArgs e)
    {
        Columns = Math.Max(1, (int)((ActualWidth - 480) / 226));
        SearchBox.Width = ActualWidth < 1140 ? 150 : 190;
        Storage.Visibility = ActualHeight < 740 ? Visibility.Collapsed : Visibility.Visible;
    }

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

    void ShowOverlay()
    {
        Guide.IsEnabled = false;
        if (Overlay.Visibility != Visibility.Visible && Motion)
        {
            Overlay.BeginAnimation(OpacityProperty, Anim(0, 1, 160));
            var scale = (ScaleTransform)Dialog.RenderTransform;
            var pop = new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = Spring };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        }
        Overlay.Visibility = Visibility.Visible;
        Body.IsEnabled = false;
        HideToast();
    }

    void HideOverlay()
    {
        Overlay.Visibility = Visibility.Collapsed;
        Body.IsEnabled = GuideStep < 0;
        Guide.IsEnabled = true;
        AskProgress.BeginAnimation(DotBar.PhaseProperty, null);
    }

    void ShowToast(string text, string? button = null, Func<Task>? action = null)
    {
        ToastText.Text = text;
        _toast = action;
        ToastButton.Content = button;
        ToastButton.Visibility = button is null ? Visibility.Collapsed : Visibility.Visible;
        Toast.Visibility = Visibility.Visible;
        if (Motion)
        {
            Toast.BeginAnimation(OpacityProperty, Anim(0, 1, 200));
            Toast.RenderTransform.BeginAnimation(TranslateTransform.YProperty, Anim(16, 0, 240));
        }
        _toastTimer.Stop();
        // Longer when there is something to click.
        _toastTimer.Interval = TimeSpan.FromSeconds(button is null ? 4 : 10);
        _toastTimer.Start();
    }

    void HideToast() { _toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; }

    async void OnToast(object s, RoutedEventArgs e) { HideToast(); if (_toast is { } t) await Do(t); }

    // ---- dialogs inside the window

    Button DialogButton(string label, string style, string id, TaskCompletionSource<string> done)
    {
        var b = new Button { Content = label, Style = (Style)FindResource(style), IsCancel = label == Cancel };
        AutomationProperties.SetAutomationId(b, id);
        b.Click += (_, _) => done.TrySetResult(label);
        return b;
    }

    /// <summary>The last button is the main one. Choices are shown as a list and answer with their own label.</summary>
    async Task<(string Button, string Text)> Ask(string title, string text, string? input, string[] buttons, string? error = null, string[]? choices = null, UIElement[]? options = null)
    {
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        AskTitle.Text = title;
        AskText.Text = text;
        AskText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        AskProgress.Visibility = Visibility.Collapsed;
        AskField.Visibility = input is null ? Visibility.Collapsed : Visibility.Visible;
        AskInput.Text = input ?? "";
        AskError.Text = error ?? "";
        AskError.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        AskButtons.Children.Clear();
        AskChoices.Children.Clear();
        for (var i = 0; i < buttons.Length; i++)
        {
            var main = i == buttons.Length - 1 && choices is null;
            var b = DialogButton(buttons[i], main ? "Main" : "Btn", "Ask" + i, done);
            b.Margin = new Thickness(8, 0, 0, 0);
            b.IsDefault = main;
            AskButtons.Children.Add(b);
        }
        foreach (var c in choices ?? [])
        {
            var b = DialogButton(c, "Btn", "Choice" + AskChoices.Children.Count, done);
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.Margin = new Thickness(0, text.Length > 0 && AskChoices.Children.Count == 0 ? 14 : 0, 0, 8);
            AskChoices.Children.Add(b);
        }
        foreach (var o in options ?? []) AskChoices.Children.Add(o);
        ShowOverlay();
        if (input is not null) { AskInput.Focus(); AskInput.SelectAll(); }
        else ((Button)(choices is null ? AskButtons.Children[^1] : AskChoices.Children[0])).Focus();
        var result = await done.Task;
        HideOverlay();
        return (result, AskInput.Text);
    }

    Task<(string Button, string Text)> Ask(string title, string text, string? input, params string[] buttons) => Ask(title, text, input, buttons, null);

    async Task Work(string title, Action<IProgress<double>> work, bool measured = false, bool quiet = false)
    {
        AskTitle.Text = title;
        AskText.Text = T("Do not close the app.");
        AskText.Visibility = Visibility.Visible;
        AskField.Visibility = Visibility.Collapsed;
        AskButtons.Children.Clear();
        AskChoices.Children.Clear();
        AskProgress.Measured = measured;
        AskProgress.Value = 0;
        AskProgress.Visibility = Visibility.Visible;
        var progress = new Progress<double>(v => AskProgress.Value = v);
        var task = Task.Run(() => work(progress));
        // Most operations are instant: no dialog flash for those.
        // The pixels already show that something happens: the dialog then only comes for long operations.
        if (!quiet) Body.IsEnabled = false;
        _working = true;
        await Task.WhenAny(task, Task.Delay(quiet ? 3000 : 180));
        if (!task.IsCompleted) { ShowOverlay(); AskProgress.BeginAnimation(DotBar.PhaseProperty, Loop(0, 1, 1.6)); }
        try { await task; }
        finally { _working = false; HideOverlay(); }
    }

    async Task Do(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        try { await action(); }
        catch (PackException e) { Errors.Note(e); await Ask(T("Not possible"), e.Message, null, "OK"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Errors.Note(e);
            await Ask(T("File in use"), T("Nothing was changed. Another program may be using one of the pack's files (OpenIV, File Explorer, antivirus).\n\n") + e.Message, null, "OK");
        }
        catch (Exception e)
        {
            Errors.Note(e);
            var (choice, _) = await Ask(T("Something went wrong"), T("This should not happen. A report helps to fix it.\n\n") + e.Message, null, "OK", T("Report a problem"));
            if (choice != "OK") await ReportProblem();
        }
        finally
        {
            try { await Refresh(); }
            catch (Exception e) when (e is PackException or IOException or UnauthorizedAccessException) { PowerText.Text = e.Message; }
            _busy = false;
        }
    }

    /// <summary>Asks until the name is usable. Null when cancelled.</summary>
    async Task<string?> AskName(string title, string text, string suggestion)
    {
        string? error = null;
        while (true)
        {
            var (button, name) = await Ask(title, text, suggestion, [Cancel, "OK"], error);
            if (button == Cancel) return null;
            try { return _engine.CheckNewName(name); }
            catch (PackException e) { error = e.Message; suggestion = name; }
        }
    }

    // ---- display

    async Task Refresh()
    {
        _rows = await Task.Run(() => _engine.ListPacks()
            .Select(p => new PackRow(p, Cover.Load(_engine.CoverOf(p.Name), 800))).ToList());
        var (unsaved, disabled, overwritten, free, reshade, health) = await Task.Run(() => (_engine.HasUnsavedSetup(), _engine.FindDisabled(), _engine.OverwrittenCount(), _engine.FreeBytes, _engine.InstalledReShade, _engine.CheckHealth()));
        _unsaved = unsaved;
        _health = health;
        ShowRows();
        ShowDeck();
        ShowStorage(free);
        await RefreshStatus();

        if (unsaved) ShowNotice(T("FiveM already contains a pack that is not stored here yet."), T("Name it"), SaveCurrent);
        else if (overwritten > 0)
            ShowNotice(T($"A FiveM update replaced {Many(overwritten, "file")} of your pack."), T("Reapply"),
                () => Work(T("Reapplying the pack"), _ => _engine.Reapply()));
        else if (reshade == ReShadeState.Blocked) ShowNotice(T("FiveM is blocking this pack's ReShade."), T("Unblock"), UnblockReShade);
        else if (health is { State: HealthState.Bad, Seen: false, Played: not null }) ShowNotice(HealthTitle(health), T("See why"), ShowHealth);
        else if (disabled.Count > 0)
            ShowNotice(T($"Old disabled pack found in FiveM: {disabled[0].Label} ({Files.FormatSize(disabled[0].Bytes)})."), T("Store it here"), () => Adopt(disabled[0]));
        else if (_updates?.Ready is { } version)
            ShowNotice(T($"PackSwitch {version} is ready to install."), T("Restart"), () => { _updates.Restart(); return Task.CompletedTask; }, true);
        else Notice.Visibility = Visibility.Collapsed;
    }

    /// <summary>Downloads a new version in the background. It is only installed when the user asks, or at the next start.</summary>
    async Task WatchUpdates()
    {
        while (_updates is not null && _timer.IsEnabled)
        {
            if (await _updates.Fetch())
            {
                // When something is running, its end refreshes the window anyway.
                if (!_busy && _timer.IsEnabled) await Do(() => Task.CompletedTask);
                return;
            }
            await Task.Delay(TimeSpan.FromHours(4));
        }
    }

    void ShowRows()
    {
        var stored = _rows.Where(r => !r.IsActive).ToList();
        var filter = Search.Text.Trim();
        var shown = stored.Where(r => r.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToList();
        Packs.ItemsSource = filter.Length == 0 ? [.. shown, new ImportTile()] : shown.Cast<object>().ToList();
        if (_rows.FirstOrDefault(r => r.Name == _awaited) is { } awaited && CardOf(awaited) is { } empty)
            foreach (var el in Skin(empty)) el.Clip = Geometry.Empty;
        Count.Text = filter.Length == 0 ? stored.Count.ToString() : T($"{shown.Count} of {stored.Count}");
        SearchBox.Visibility = stored.Count > 3 || filter.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnSearch(object s, TextChangedEventArgs e) { if (IsLoaded) ShowRows(); }

    PackRow? LastUsed => _rows.Where(r => !r.IsActive).OrderByDescending(r => r.LastUsed ?? DateTime.MinValue).FirstOrDefault();

    void ShowDeck()
    {
        var row = ActiveRow;
        var title = row?.Name ?? (_unsaved ? T("Unnamed pack") : T("Original FiveM"));
        var changed = _shown != title;
        var old = changed && _shown is not null && Motion && row is not null ? Snapshot() : null;
        // While pixels are in the air, the card shows an empty FiveM.
        Pack.Clip = _moving && row is not null ? Geometry.Empty : null;
        SocketText.Text = T($"receiving {row?.Name}");
        _shown = title;

        var light = row is { HasImage: false };
        Front.Resources["CardBg"] = FindResource(light ? "Ice" : "Raised");
        Front.Resources["CardOn"] = FindResource(light ? "Ice" : "Ink");
        Front.Resources["CardInk"] = FindResource(light ? "Ink" : "Text");
        Front.Resources["CardDim"] = light ? new SolidColorBrush(Color.FromRgb(0x3C, 0x50, 0x53)) : row is null ? FindResource("Dim") : new SolidColorBrush(Color.FromRgb(0xD5, 0xD7, 0xDC));
        FrontImage.ImageSource = row?.Image;
        FrontScrim.Visibility = row is { HasImage: true } ? Visibility.Visible : Visibility.Collapsed;
        FrontSphere.Visibility = row is { HasImage: true } ? Visibility.Collapsed : Visibility.Visible;
        FrontSphere.Seed = title;
        FrontSphere.Invert = light;
        HeroName.Text = title;
        HeroName.ToolTip = title;
        HeroName.FontSize = title.Length > 34 ? 19 : title.Length > 18 ? 24 : 30;
        HeroName.MaxHeight = title.Length > 34 ? 48 : 62;
        HeroHint.Text = _unsaved ? T("Name it to be able to switch packs.") : _rows.Count == 0 ? T("Drop a pack into this window to start.") : T("No pack installed.");
        HeroHint.Visibility = row is null ? Visibility.Visible : Visibility.Collapsed;
        Stats.Visibility = HeroMore.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
        if (row is not null)
        {
            StatPlugins.Text = row.PluginsSize;
            HeroGta.IsChecked = row.GtaOn;
            HeroGta.ToolTip = row.GtaTip;
            HeroSound.IsChecked = row.SoundOn;
            HeroSound.ToolTip = row.SoundTip;
            if (!_moving) ShowCounts(row);
        }
        ShowHealthIcon();
        HeroGta.Visibility = row is { GtaOff: true } ? Visibility.Visible : Visibility.Collapsed;
        HeroSound.Visibility = row is { HasSound: true } ? Visibility.Visible : Visibility.Collapsed;
        var stored = _rows.Count(r => !r.IsActive);
        Ghost1.Visibility = stored > 0 ? Visibility.Visible : Visibility.Hidden;
        Ghost2.Visibility = stored > 1 ? Visibility.Visible : Visibility.Hidden;
        Ghost3.Visibility = stored > 2 ? Visibility.Visible : Visibility.Hidden;
        if (old is not null) Shuffle(old);
    }

    void ShowStorage(long free)
    {
        var used = _rows.Sum(r => r.Bytes);
        StorageUsed.Text = used == 0 ? $"0 {T("GB")}" : Files.FormatSize(used);
        StorageText.Text = T($"used by your packs\n{Files.FormatSize(free)} free");
        var share = used / (double)Math.Max(1, used + free);
        StorageGauge.BeginAnimation(Gauge.ValueProperty, new DoubleAnimation(share, TimeSpan.FromMilliseconds(Motion ? 900 : 0)) { EasingFunction = Spring });
    }

    async Task RefreshStatus()
    {
        var running = await Task.Run(() => _engine.IsRunning);
        var active = ActiveRow;
        if (!_moving) ShowPower(active is not null || _unsaved);
        Roll.Seed = active?.Name ?? LastUsed?.Name ?? "FiveM";
        PowerTitle.Text = active is not null || _unsaved ? T("Pack on") : T("Pack off");
        PowerText.Text = running ? T("Close FiveM to switch.")
            : active is not null ? T("Turn it off to play without it.")
            : _unsaved ? T("Name it first.")
            : LastUsed is { } last ? T($"Turn on {last.Name}") : T("Import your first pack.");
        PowerText.Foreground = (Brush)FindResource(running ? "Warn" : "Dim");
        AutomationProperties.SetName(Power, active is not null ? T($"Turn off pack {active.Name}") : LastUsed is { } l ? T($"Turn on pack {l.Name}") : T("No pack"));
        CanSwitch = !running;
        Power.IsEnabled = !running && !_unsaved && (active is not null || LastUsed is not null);
        Launch.Content = running ? T("FiveM is running") : T("Launch FiveM");
        Launch.IsEnabled = !running && _engine.Launcher is not null;
        // A game just ended: its log tells what worked.
        var ended = _wasRunning && !running;
        _wasRunning = running;
        if (ended && !_busy && active is not null)
        {
            await Do(() => Task.CompletedTask);
            if (_health is { State: HealthState.Good }) ShowToast(HealthTitle(_health));
        }
    }

    async void OnPower(object s, RoutedEventArgs e)
    {
        var target = ActiveRow is null ? LastUsed?.Name : null;
        await Do(() => Activate(target));
    }

    void ShowNotice(string text, string button, Func<Task> action, bool good = false)
    {
        NoticeIcon.Text = good ? "\uE896" : "\uE7BA";
        NoticeIcon.Foreground = (Brush)FindResource(good ? "Ice" : "Warn");
        NoticeText.Text = text;
        NoticeButton.Content = button;
        _notice = action;
        Notice.Visibility = Visibility.Visible;
    }

    async void OnNotice(object s, RoutedEventArgs e) { if (_notice is { } n) await Do(n); }

    // ---- actions

    async Task SaveCurrent() => await SaveCurrentAsked();

    async Task<bool> SaveCurrentAsked()
    {
        var name = await AskName(T("Name the current pack"), T("What is installed in FiveM will be kept under this name."), T("My current pack"));
        if (name is null) return false;
        await Work(T("Saving"), _ => _engine.SaveCurrentAs(name));
        return true;
    }

    async Task Adopt(DisabledSetup d)
    {
        var name = await AskName(T("Name this old pack"), T($"{d.Label} will be moved to your packs."), T("Old pack"));
        if (name is not null) await Work(T("Storing"), _ => _engine.AdoptDisabled(d, name));
    }

    async Task Activate(string? name)
    {
        if (_engine.IsRunning) throw new PackException(T("FiveM is running. Close it, then try again."));
        if (await Task.Run(_engine.HasUnsavedSetup) && !await SaveCurrentAsked()) return;
        if (name is not null && !await FindGta(name)) return;
        var previous = _engine.Active;
        List<string> warnings = [];
        HideToast();
        var before = ActiveRow;
        var coming = name is null ? null : _rows.FirstOrDefault(r => r.Name == name);
        var drain = Task.CompletedTask;
        if (Motion && (coming ?? before) is { } traveller)
        {
            _moving = true;
            _awaited = previous;
            Pixels.Lift(coming is null ? FrontPixels(traveller) : CardPixels(traveller));
            // The pixels are the pack now: the card they leave empties at once.
            SocketText.Text = T($"storing {previous}");
            drain = coming is null ? Circle(Pack, FrontCenter(traveller), 470, 0, 260, true) : CardCircle(CardOf(traveller), traveller, false);
            ShowPower(false);
        }
        try
        {
            await Work(name is null ? T("Removing the pack") : T($"Activating {name}"), _ => warnings = _engine.Activate(name), quiet: _moving);
            await drain;
            await Refresh();
            Scroller.ScrollToTop();
            if (_moving && ActiveRow is { } arrived) await Land(arrived);
            else if (_moving && _rows.FirstOrDefault(r => r.Name == previous) is { } stored) await TakeOff(stored);
        }
        catch
        {
            // Nothing was installed, so the pixels go back where they came from.
            if (_moving)
            {
                _awaited = null;
                await drain;
                await Pixels.Return();
                Pixels.Stop();
                if (coming is not null) await CardCircle(CardOf(coming), coming, true);
                else if (before is not null) await Circle(Pack, FrontCenter(before), 0, 470, 300);
            }
            throw;
        }
        finally { _moving = false; _awaited = null; }
        if (previous is null) ShowToast(T($"{name} is installed."));
        else ShowToast(name is null ? T($"{previous} is stored.") : T($"{name} is installed."), name is null ? T("Turn it back on") : T($"Back to {previous}"), () => Activate(previous));
        if (name is not null)
        {
            var reshade = await Task.Run(() => _engine.InstalledReShade);
            if (reshade == ReShadeState.Refused) warnings.Add(T("FiveM always refuses this pack's version of ReShade or ENB, so its effects will not show. Ask the pack's author for another version."));
            await ShowWarnings(warnings);
            if (reshade == ReShadeState.Blocked) await UnblockReShade();
        }
        else await ShowWarnings(warnings);
    }

    /// <summary>FiveM wants the player to accept its warning first. Only the player can: nothing is written before the click.</summary>
    async Task UnblockReShade()
    {
        var (choice, _) = await Ask(T("FiveM is blocking ReShade"), string.Join("\n\n",
            T("This pack uses ReShade for its filters. FiveM does not load it on this PC until you accept its warning: ReShade has a bug that can crash the game, and FiveM gives no help with it."),
            T("A line is missing in CitizenFX.ini. If you accept, PackSwitch adds it for you, once for all your packs:"),
            "ReShade5=" + ReShade.Accepted()), null, T("Later"), T("Accept and add the line"));
        if (choice == T("Later")) return;
        await Work(T("Unblocking ReShade"), _ => _engine.AcceptReShade());
        ShowToast(T("Done. ReShade will load the next time FiveM starts."));
    }

    /// <summary>Asks for the GTA V folder when a pack needs it and FiveM does not tell where it is. False when cancelled.</summary>
    async Task<bool> FindGta(string pack)
    {
        if (_engine.Gta is not null || !await Task.Run(() => _engine.NeedsGta(pack))) return true;
        var (choice, _) = await Ask(T("Where is GTA V?"), T($"{pack} contains files for the GTA V folder, the one with GTA5.exe."), null, Cancel, T("Continue without"), T("Choose folder"));
        if (choice != T("Choose folder")) return choice == T("Continue without");
        var d = new OpenFolderDialog { Title = T("Choose the GTA V folder") };
        if (d.ShowDialog(this) != true) return false;
        _engine.Gta = d.FolderName;
        GtaChosen?.Invoke(d.FolderName);
        return true;
    }

    /// <summary>Sound or GTA V files of one pack, on or off.</summary>
    async void OnPart(object s, RoutedEventArgs e)
    {
        var b = (ToggleButton)s;
        // Shows the new state only once it is really applied.
        b.SetCurrentValue(ToggleButton.IsCheckedProperty, b.IsChecked != true);
        if ((b.DataContext as PackRow ?? ActiveRow) is not { } row) return;
        var isSound = (string)b.Tag == "sound";
        await Do(() => SetPart(row, isSound, !(isSound ? row.SoundOn : row.GtaOn)));
    }

    async Task SetPart(PackRow row, bool isSound, bool on)
    {
        if (!isSound && !on)
        {
            var (choice, _) = await Ask(T("Turn off the GTA V files?"), T("An ENB reads its settings there, even in FiveM: without them, this pack can look different.\n\nThis is only useful to keep your own ENB settings, or when Windows blocks the GTA V folder."), null, Cancel, T("Turn off"));
            if (choice == Cancel) return;
        }
        if (row.IsActive && on && !await FindGta(row.Name)) return;
        List<string> warnings = [];
        await Work(row.IsActive ? T("Updating GTA V") : T("Saving"), _ => warnings = _engine.SetGtaParts(row.Name, isSound ? on : row.SoundOn, isSound ? row.GtaOn : on));
        ShowToast(row.IsActive ? (isSound, on) switch { (true, true) => T("Pack sounds installed."), (true, false) => T("Your previous sounds are back."), (false, true) => T("Pack GTA files installed."), _ => T("Your GTA is back to how it was.") } : (isSound, on) switch
        {
            (true, true) => T($"{row.Name} will activate with its sounds."),
            (true, false) => T($"{row.Name} will activate without its sounds."),
            (false, true) => T($"{row.Name} will activate with its GTA files."),
            _ => T($"{row.Name} will activate without its GTA files."),
        });
        await ShowWarnings(warnings);
    }

    async Task ShowWarnings(List<string> warnings)
    {
        if (warnings.Count > 0) await Ask(T("Done, with a note"), string.Join("\n", warnings.Take(15)), null, "OK");
    }

    ToggleButton Option(string id, string title, string hint, bool on = true)
    {
        var o = new ToggleButton { Style = (Style)FindResource("Option"), Content = title, Tag = hint, IsChecked = on };
        AutomationProperties.SetAutomationId(o, id);
        AutomationProperties.SetName(o, title);
        return o;
    }

    static string Cancel => T("Cancel");

    async Task Import(string[] paths)
    {
        ImportPlan? plan = null;
        try
        {
            await Work(T("Reading the pack"), _ => plan = ImportPlan.Create(paths, _engine.LoadIndex(), _engine.Library, _engine.Gta));
            var p = plan!;
            if (!await AskVersions(p) || !await AskPlaces(p)) return;
            if (p.Found.Count == 0) throw new PackException(T("No pack files found (mods, plugins, citizen, ReShade, ENB, sounds).") + "\n" + LeftOut(p, p.Ignored.Where(f => p.WhyIgnored(f) is not null)));

            var inFiveM = new[] { (p.Count("mods"), "mod"), (p.Count("plugins"), "plugin"), (p.Count("citizen"), "citizen") }.Where(x => x.Item1 > 0)
                .Select(x => x.Item2 == "citizen" ? Many(x.Item1, "citizen file") : Many(x.Item1, x.Item2)).ToList();
            var lines = new List<string>();
            if (inFiveM.Count > 0) lines.Add(T("In FiveM: ") + string.Join(", ", inFiveM) + ".");
            var game = p.Count("gta") - p.Sounds - p.Solo;
            ToggleButton? sound = null, solo = null;
            // Not a choice: an ENB reads its settings there, even in FiveM.
            if (game > 0) lines.Add(T($"In GTA V: {Many(game, "file")}. What is already there is kept and comes back when you turn the pack off."));
            if (p.EnbCopied > 0) lines.Add(T("This pack's ENB settings also go to GTA V, because FiveM reads them there."));
            if (p.Sounds > 0) sound = Option("OptionSound", Many(p.Sounds, "game sound") + $" ({Files.FormatSize(p.BytesOf(f => f.Kind == "gta" && Gta.IsSound(f.Rel)))})", T("They replace GTA V's own. Your current sounds are kept and come back afterwards."));
            if (p.Solo > 0) solo = Option("OptionSolo", T("Single-player mods") + $" ({Files.FormatSize(p.BytesOf(f => f.Kind == "gta" && Gta.IsSolo(f.Rel)))})", T("FiveM does not read them. Tick only if you also play GTA V without FiveM."), false);
            if (p.Count("gta") > 0) lines.Add(T("\nTurn the pack off before GTA Online: playing with modified files can get you banned."));
            var open = p.OpenSounds.ToList();
            if (open.Count > 0) lines.Add(T("\nFiveM may refuse to start with these sounds, because they were not prepared with ArchiveFix (“Detected modified game files” error):\n") + Short(open));
            var pure = p.PureSounds.ToList();
            if (pure.Count > 0) lines.Add(T("\nSome servers (“pure mode”) refuse these sounds, and FiveM cannot join them. Turn off this pack's sounds to play there:\n") + Short(pure));
            var unread = await Task.Run(() => p.Unreadable.ToList());
            if (unread.Count > 0) lines.Add(T("\nFiveM will skip these mods. They were made for GTA V without FiveM (no assembly.xml inside):\n") + Short(unread));
            var exe = p.Executables.ToList();
            if (exe.Count > 0) lines.Add(T($"\nThis pack runs code on your PC ({Many(exe.Count, "file")}). Continue only if you trust the source:\n") + Short(exe));
            if (p.Conflicts.Count > 0) lines.Add(T("\nThis pack contains several versions of the same files. The first one is used, not these. To choose another one, import only its folder:\n") + Short(p.Conflicts));
            var ignored = p.Ignored.Where(f => p.Cover is null || !p.Cover.EndsWith("\\" + f, StringComparison.OrdinalIgnoreCase)).ToList();
            if (p.Cover is not null) lines.Add(T("\nCover picture: ") + Path.GetFileName(p.Cover));
            if (ignored.Count > 0) lines.Add(T($"\nLeft out ({Many(ignored.Count, "file")}):\n") + LeftOut(p, ignored));

            var canAdd = _rows.Count > 0;
            var (choice, _) = await Ask(T("Import this pack?"), string.Join("\n", lines), null,
                canAdd ? [Cancel, T("Add to an existing pack"), T("New pack")] : [Cancel, T("New pack")],
                options: new[] { sound, solo }.OfType<ToggleButton>().ToArray());
            var withSolo = solo?.IsChecked == true;
            var withSound = sound?.IsChecked != false;
            if (choice == Cancel) return;
            if (choice == T("New pack"))
            {
                var name = await AskName(T("Name the new pack"), T("It will be stored with your packs, but not activated."), p.SuggestedName);
                if (name is null) return;
                await Work(T($"Importing {name}"), pr =>
                {
                    _engine.Import(p, name, pr, withSound, solo: withSolo);
                    if (p.Cover is not null && Cover.ToJpeg(p.Cover) is { } jpeg) _engine.SetCover(name, jpeg);
                }, true);
                ShowToast(T($"{name} is stored."), T("Activate it"), () => Activate(name));
                return;
            }
            var (target, _) = await Ask(T("Add to which pack?"), "", null, [Cancel], choices: _rows.Select(r => r.Name).ToArray());
            if (target == Cancel) return;
            List<string> replaced = [];
            await Work(T("Comparing"), _ => replaced = _engine.Replaced(p, target));
            var keep = false;
            if (replaced.Count > 0)
            {
                var (ok, _) = await Ask(T($"Replace {Many(replaced.Count, "file")} in {target}?"), T("This pack already has these files in another version. If you replace them, the old ones are lost. “Keep mine” only adds what is missing.\n\n") + Short(replaced), null, Cancel, T("Keep mine"), T("Replace"));
                if (ok == Cancel) return;
                keep = ok == T("Keep mine");
            }
            var row = _rows.First(r => r.Name == target);
            List<string> warnings = [];
            await Work(T($"Adding to {target}"), _ =>
            {
                warnings = _engine.SetGtaParts(target, sound is null ? row.SoundOn : withSound, row.GtaOn, solo is null ? null : withSolo);
                warnings.AddRange(_engine.AddTo(p, target, keep));
            });
            ShowToast(T($"Added to {target}."));
            await ShowWarnings(warnings);
        }
        finally { plan?.Dispose(); }
    }

    /// <summary>Files without a reason first, then each reason with its files.</summary>
    static string LeftOut(ImportPlan p, IEnumerable<string> files) => string.Join("\n\n", files.GroupBy(p.WhyIgnored).OrderBy(g => g.Key is not null)
        .Select(g => (g.Key is null ? "" : g.Key + "\n") + Short([.. g])));

    /// <summary>One question for each group of folders that hold the same files. False when cancelled.</summary>
    async Task<bool> AskVersions(ImportPlan p)
    {
        while (p.Versions is { } q)
        {
            var where = q.Parent.Length == 0 ? p.SuggestedName : Path.GetFileName(q.Parent);
            var text = q.HasBase ? T($"“{where}” has options that replace some of its files. Choose one, or keep the pack as it is.")
                : q.Alike ? T($"“{where}” contains several versions. Only the one you choose is installed.")
                : T($"In “{where}”, several folders contain the same files. Install everything, or only one folder.");
            if (q.Doubles.Count > 0) text += "\n\n" + T("Files found in several versions:\n") + Short(q.Doubles);
            var answers = q.Names.Select(n => (Label: $"{n}  ·  {Files.FormatSize(p.SizeOf(q, n))}", Keep: new[] { n })).ToList();
            if (q.HasBase) answers.Add((T("Keep the pack as it is"), []));
            // Everything at once is the likely answer only when the folders have little in common.
            answers.Insert(q.Alike ? answers.Count : 0, (T("Install everything"), [.. q.Names]));
            var (choice, _) = await Ask(T("Which version?"), text, null, [Cancel], choices: answers.Select(a => a.Label).ToArray());
            if (choice == Cancel) return false;
            await Work(T("Comparing"), _ => p.Pick(q, answers.First(a => a.Label == choice).Keep));
        }
        return true;
    }

    static string PlaceName(string kind) => kind switch { "gta" => "GTA V", "" => T("Leave out"), _ => kind };

    /// <summary>One row for each unclear group of files, with the likely place already selected. False when cancelled.</summary>
    async Task<bool> AskPlaces(ImportPlan p)
    {
        if (p.Doubts.Count == 0) return true;
        var answers = p.Doubts.ToDictionary(d => d, d => d.Suggested);
        var rows = p.Doubts.Select((d, i) => PlaceRow(d, i, kind => answers[d] = kind)).ToArray();
        var (choice, _) = await Ask(T("Where do these files go?"), T("They are not clearly sorted in this pack. The likely place is already selected. If you are not sure, leave it as it is."), null, [Cancel, T("Continue")], options: rows);
        if (choice == Cancel) return false;
        await Work(T("Comparing"), _ => p.Answer(answers.Select(a => (a.Key, a.Value))));
        return true;
    }

    UIElement PlaceRow(Doubt d, int row, Action<string> chosen)
    {
        var names = d.Files.Select(f => Path.GetFileName(f)!).ToList();
        var title = names.Count <= 2 ? string.Join(", ", names) : $"{names[0]} + {Many(names.Count - 1, "file")}";
        var places = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var kind in d.Kinds.Append(""))
        {
            var b = new RadioButton { Style = (Style)FindResource("Place"), Content = PlaceName(kind), IsChecked = kind == d.Suggested };
            AutomationProperties.SetAutomationId(b, $"Place{row}-{(kind.Length == 0 ? "none" : kind)}");
            AutomationProperties.SetName(b, $"{title}: {PlaceName(kind)}");
            b.Checked += (_, _) => chosen(kind);
            places.Children.Add(b);
        }
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 16, TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock { Text = d.Why, FontSize = 14, Foreground = (Brush)FindResource("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        text.Children.Add(places);
        return new Border
        {
            Background = (Brush)FindResource("Raised"), CornerRadius = new CornerRadius(20), Padding = new Thickness(16, 13, 16, 9), Margin = new Thickness(0, 10, 4, 0), Child = text,
            ToolTip = string.Join("\n", d.Files.Take(20)) + (d.Files.Count > 20 ? "\n…" : ""),
        };
    }

    static string Short(List<string> l) => string.Join("\n", l.Take(8)) + (l.Count > 8 ? T($"\n... and {l.Count - 8} more") : "");

    async void OnActivate(object s, RoutedEventArgs e) { var n = ((PackRow)((FrameworkElement)s).DataContext).Name; await Do(() => Activate(n)); }

    async void OnLaunch(object s, RoutedEventArgs e) => await Do(() =>
    {
        if (_engine.Launcher is { } exe)
        {
            try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) })?.Dispose(); }
            catch (Win32Exception ex) { throw new PackException(T("FiveM could not start. ") + ex.Message); }
            Launch.IsEnabled = false;
            ShowToast(T("FiveM is starting."));
        }
        return Task.CompletedTask;
    });

    // ---- pack menu

    void OnMore(object s, RoutedEventArgs e)
    {
        var b = (Button)s;
        if ((b.DataContext as PackRow ?? ActiveRow) is not { } row) return;
        OpenMenu(b, PackMenu(row));
    }

    void OnCardMenu(object s, ContextMenuEventArgs e)
    {
        e.Handled = true;
        var card = (FrameworkElement)s;
        OpenMenu(card, PackMenu((PackRow)card.DataContext), e.CursorLeft >= 0 ? Mouse.GetPosition(card) : new Point(20, 20));
    }

    MenuItem Item(string icon, string label, Func<Task> action)
    {
        var m = new MenuItem { Header = label, Tag = icon };
        m.Click += async (_, _) => await Do(action);
        return m;
    }

    ContextMenu PackMenu(PackRow row)
    {
        var n = row.Name;
        var menu = new ContextMenu();
        if (row.IsActive) menu.Items.Add(Item("\uE9D9", T("Does this pack work?"), ShowHealth));
        menu.Items.Add(Item("\uEB9F", T("Change picture"), () => PickCover(n)));
        if (row.Image is not null) menu.Items.Add(Item("\uE7A7", T("Remove picture"), () => Work(T("Picture"), _ => _engine.SetCover(n, null))));
        menu.Items.Add(Item("\uE8C8", T("Duplicate"), async () =>
        {
            if (await AskName(T($"Duplicate {n}"), T("The copy takes as much space as the original."), Next(n)) is not { } x) return;
            await Work(T($"Copying {n}"), p => _engine.Duplicate(n, x, p), true);
            ShowToast(T($"{x} is ready."));
        }));
        if (row.HasGta) menu.Items.Add(Item(row.GtaOn ? "\uE73E" : "", T("GTA V files (ENB)"), () => SetPart(row, false, !row.GtaOn)));
        if (row.HasSolo) menu.Items.Add(Item(row.SoloOn ? "\uE73E" : "", T("Single-player mods"), async () =>
        {
            if (row.IsActive && !row.SoloOn && !await FindGta(n)) return;
            List<string> warnings = [];
            await Work(row.IsActive ? T("Updating GTA V") : T("Saving"), _ => warnings = _engine.SetGtaParts(n, row.SoundOn, row.GtaOn, !row.SoloOn));
            ShowToast(row.SoloOn ? T($"{n}: single-player mods are off.") : T($"{n}: single-player mods are on."));
            await ShowWarnings(warnings);
        }));
        menu.Items.Add(Item("\uE72D", T("Share"), () => Share(row)));
        menu.Items.Add(Item("\uE8AC", T("Rename"), async () =>
        {
            if (await AskName(T($"Rename {n}"), "", n) is { } x) await Work(T("Renaming"), _ => _engine.Rename(n, x));
        }));
        menu.Items.Add(Item("\uE838", T("Open folder"), () => { Open(row.IsActive ? _engine.FiveM : _engine.FolderOf(n)); return Task.CompletedTask; }));
        if (!row.IsActive)
        {
            var del = Item("\uE74D", T("Delete"), async () =>
            {
                var (b, _) = await Ask(T($"Delete {n}?"), T($"The pack goes to the {Engine.TrashName} folder of your packs. Empty that folder yourself to free the space."), null, Cancel, T("Delete"));
                if (b != T("Delete")) return;
                await Work(T("Deleting"), _ => _engine.Remove(n));
                ShowToast(T($"{n} is in the trash."));
            });
            del.Foreground = (Brush)FindResource("Danger");
            menu.Items.Add(del);
        }
        return menu;
    }

    /// <summary>Where to save a file. The tests answer in place of the Windows dialog.</summary>
    public Func<string, string?> AskFile { get; set; } = name =>
    {
        var d = new SaveFileDialog { Title = T("Choose where to save the file"), FileName = name, DefaultExt = ".zip", Filter = "PackSwitch|*.zip" };
        return d.ShowDialog() == true ? d.FileName : null;
    };

    async Task Share(PackRow row)
    {
        var n = row.Name;
        var sound = row.HasSound ? Option("OptionSound", row.SoundLabel, Files.FormatSize(row.SoundBytes), row.SoundOn) : null;
        var (button, _) = await Ask(T($"Share {n}"), string.Join("\n\n",
            T("Creates one file with the pack, its name and its picture. Others just drop it into PackSwitch."),
            T("Your graphics settings, your logs and your Windows user name are left out."),
            T("Many packs are paid or must not be passed on. Only share what the authors allow.")),
            null, [Cancel, T("Create the file")], options: sound is null ? null : [sound]);
        if (button == Cancel) return;
        if (AskFile(n + ".zip") is not { } file) return;
        var withSound = sound?.IsChecked != false;
        await Work(T($"Preparing {n}"), p => _engine.Share(n, file, withSound, true, p), true);
        ShowToast(T($"{n} is ready to share ({Files.FormatSize(new FileInfo(file).Length)})."), T("Show the file"), () =>
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\""))?.Dispose();
            return Task.CompletedTask;
        });
    }

    string Next(string name)
    {
        for (var i = 2; ; i++)
        {
            var x = $"{(name.Length > 54 ? name[..54] : name)} v{i}";
            if (_rows.All(r => !r.Name.Equals(x, StringComparison.OrdinalIgnoreCase))) return x;
        }
    }

    // ---- covers

    async Task PickCover(string pack)
    {
        var d = new OpenFileDialog { Title = T("Choose a picture"), Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.webp" };
        if (d.ShowDialog(this) == true) await SetCover(pack, d.FileName);
    }

    Task SetCover(string pack, string file) => Work(T($"Picture for {pack}"), _ =>
        _engine.SetCover(pack, Cover.ToJpeg(file) ?? throw new PackException(T("This picture cannot be read."))));

    static bool IsPicture(string f) => Path.GetExtension(f).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".webp";

    static string? DroppedPicture(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } f && IsPicture(f[0]) ? f[0] : null;

    void OnCardDragOver(object s, DragEventArgs e) => PictureOver(e, ((PackRow)((FrameworkElement)s).DataContext).Name);
    void OnHeroDragOver(object s, DragEventArgs e) => PictureOver(e, ActiveRow?.Name);

    void PictureOver(DragEventArgs e, string? pack)
    {
        if (_busy || pack is null || DroppedPicture(e) is null) return;
        ShowDrop(T($"Picture for {pack}"), T("Drop it to use it as the cover"));
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    async void OnCardDrop(object s, DragEventArgs e) => await PictureDrop(e, ((PackRow)((FrameworkElement)s).DataContext).Name);
    async void OnHeroDrop(object s, DragEventArgs e) => await PictureDrop(e, ActiveRow?.Name);

    async Task PictureDrop(DragEventArgs e, string? pack)
    {
        if (pack is null || DroppedPicture(e) is not { } f) return;
        e.Handled = true;
        DropHint.Visibility = Visibility.Collapsed;
        await Do(() => SetCover(pack, f));
    }

    // ---- language

    void OnLanguage(object s, RoutedEventArgs e)
    {
        var columns = new FrameworkElementFactory(typeof(UniformGrid));
        columns.SetValue(UniformGrid.ColumnsProperty, 2);
        var menu = new ContextMenu { ItemsPanel = new ItemsPanelTemplate(columns) };
        foreach (var (code, name) in Lang.All)
        {
            var m = new MenuItem { Header = name, Tag = code == Current ? "\uE73E" : "", Icon = new Image { Source = Flags.Of(code), Width = 24, Height = 16 } };
            m.Click += (_, _) => { if (!_busy && code != Current) LanguageChosen?.Invoke(code); };
            menu.Items.Add(m);
        }
        OpenMenu((UIElement)s, menu);
    }

    // ---- import sources

    void OnOpenLibrary(object s, RoutedEventArgs e) => Open(_engine.Library);
    static void Open(string dir) => Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { dir } })?.Dispose();

    void OnImportMenu(object s, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("\uE8B7", T("A folder"), async () =>
        {
            var d = new OpenFolderDialog { Title = T("Choose the pack folder") };
            if (d.ShowDialog(this) == true) await Import([d.FolderName]);
        }));
        menu.Items.Add(Item("\uE8A5", T("A file (.zip, .rar, .7z, .rpf)"), async () =>
        {
            var d = new OpenFileDialog { Title = T("Choose the pack"), Filter = $"Packs|*.zip;*.rar;*.7z;*.rpf;*.asi|{T("All files")}|*.*", Multiselect = true };
            if (d.ShowDialog(this) == true) await Import(d.FileNames);
        }));
        OpenMenu((UIElement)s, menu);
    }

    void ShowDrop(string title, string sub)
    {
        DropText.Text = title;
        DropSub.Text = sub;
        if (DropHint.Visibility != Visibility.Visible && Motion)
        {
            DropHint.BeginAnimation(OpacityProperty, Anim(0, 1, 160));
            DropIcon.BeginAnimation(DropArrow.PhaseProperty, Loop(0, 1, 1.1));
        }
        DropHint.Visibility = Visibility.Visible;
        // DragLeave also fires between child elements: the hint only goes away when no DragOver follows.
        _dragTimer.Stop();
    }

    void OnDragOver(object s, DragEventArgs e)
    {
        var ok = !_busy && e.Data.GetDataPresent(DataFormats.FileDrop) && DroppedPicture(e) is null;
        if (ok) ShowDrop(T("Drop to import"), T("Nothing is installed until you agree"));
        else DropHint.Visibility = Visibility.Collapsed;
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void OnDragLeave(object s, DragEventArgs e) { _dragTimer.Stop(); _dragTimer.Start(); }

    async void OnDrop(object s, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        if (DroppedPicture(e) is not null || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        CloseGuide();
        await Do(() => Import(paths));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Closing during file moves would be recovered at next start, but there is no reason to allow it.
        if (_working) e.Cancel = true;
        else _timer.Stop();
        base.OnClosing(e);
    }
}
