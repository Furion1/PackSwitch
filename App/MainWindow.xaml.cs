using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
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
    /// <summary>The installed pack's card grows with the window, so its picture shows better.</summary>
    public static readonly DependencyProperty CardHeightProperty = DependencyProperty.Register(nameof(CardHeight), typeof(double), typeof(MainWindow), new PropertyMetadata(276.0));
    public double CardHeight { get => (double)GetValue(CardHeightProperty); set => SetValue(CardHeightProperty, value); }
    public static readonly DependencyProperty CanSwitchProperty = DependencyProperty.Register(nameof(CanSwitch), typeof(bool), typeof(MainWindow), new PropertyMetadata(true));
    public bool CanSwitch { get => (bool)GetValue(CanSwitchProperty); set => SetValue(CanSwitchProperty, value); }

    /// <summary>The user showed where GTA V is.</summary>
    public event Action<string>? GtaChosen;
    public event Action<string>? LanguageChosen;
    /// <summary>Messages the user has closed. Those about old packs stay closed at the next start.</summary>
    public HashSet<string> ClosedNotices { get; init; } = [];
    public event Action<string>? NoticeClosed;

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
        var screen = SystemParameters.WorkArea.Size;
        (MinWidth, MinHeight) = (Math.Min(MinWidth, screen.Width), Math.Min(MinHeight, screen.Height));
        // A small laptop with enlarged text has less room than the usual size.
        (Width, Height) = (Math.Min(Width, screen.Width), Math.Min(Height, screen.Height));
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
        CardHeight = Math.Clamp(ActualHeight - 264, 276, 350);
        SearchBox.Width = ActualWidth < 1140 ? 150 : 190;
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

        Notice.Visibility = Visibility.Collapsed;
        if (unsaved) ShowNotice("unsaved", T("FiveM already contains a pack that is not stored here yet."), T("Name it"), SaveCurrent);
        if (overwritten > 0)
            ShowNotice("overwritten", T($"A FiveM update replaced {Many(overwritten, "file")} of your pack."), T("Reapply"),
                () => Work(T("Reapplying the pack"), _ => _engine.Reapply()));
        if (reshade == ReShadeState.Blocked) ShowNotice("reshade", T("FiveM is blocking this pack's ReShade."), T("Unblock"), UnblockReShade);
        if (health is { State: HealthState.Bad, Seen: false, Played: { } played }) ShowNotice($"health {played:s}", HealthTitle(health), T("See why"), ShowHealth);
        foreach (var d in disabled)
            ShowNotice(OldPack + d.Label, T($"Old disabled pack found in FiveM: {d.Label} ({Files.FormatSize(d.Bytes)})."), T("Store it here"), () => Adopt(d));
        if (_updates?.Ready is { } version)
            ShowNotice("update", T($"PackSwitch {version} is ready to install."), T("Restart"), () => { _updates.Restart(); return Task.CompletedTask; }, true);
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
        Front.Resources["CardBg"] = light ? row!.Tint : FindResource("Raised");
        Front.Resources["CardOn"] = light ? row!.Tint : FindResource("Ink");
        Front.Resources["CardInk"] = FindResource(light ? "Ink" : "Text");
        Front.Resources["CardDim"] = light ? new SolidColorBrush(Color.FromRgb(0x3C, 0x50, 0x53)) : row is null ? FindResource("Dim") : new SolidColorBrush(Color.FromRgb(0xD5, 0xD7, 0xDC));
        FrontImage.ImageSource = row?.Image;
        FrontScrim.Visibility = row is { HasImage: true } ? Visibility.Visible : Visibility.Collapsed;
        FrontSphere.Visibility = row is { HasImage: true } ? Visibility.Collapsed : Visibility.Visible;
        FrontSphere.Seed = row?.Name ?? "FiveM";
        FrontSphere.Invert = light;
        HeroName.Text = title;
        HeroName.ToolTip = title;
        HeroName.FontSize = title.Length > 34 ? 19 : title.Length > 18 ? 23 : 30;
        HeroName.MaxHeight = title.Length > 34 ? 48 : 58;
        HeroHint.Text = _unsaved ? T("Name it to be able to switch packs.") : _rows.Count == 0 ? T("Drop a pack into this window to start.") : T("No pack installed.");
        HeroHint.Visibility = row is null ? Visibility.Visible : Visibility.Collapsed;
        HeroParts.Visibility = HeroMore.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
        if (row is not null)
        {
            HeroParts.ToolTip = row.Details;
            PartNames.Children.Clear();
            foreach (var part in row.Parts) PartNames.Children.Add(PartName(part));
            HeroGta.IsChecked = row.GtaOn;
            HeroGta.ToolTip = row.GtaTip;
            HeroSound.IsChecked = row.SoundOn;
            HeroSound.ToolTip = row.SoundTip;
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

    /// <summary>A small label on the installed pack's card.</summary>
    static Grid PartName(string text)
    {
        var fill = new Border { CornerRadius = new CornerRadius(15), Opacity = 0.13 };
        fill.SetResourceReference(Border.BackgroundProperty, "CardInk");
        var word = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(11, 0, 11, 0), VerticalAlignment = VerticalAlignment.Center };
        word.SetResourceReference(TextBlock.ForegroundProperty, "CardInk");
        return new Grid { Margin = new Thickness(0, 0, 6, 0), Children = { fill, word } };
    }

    void ShowStorage(long free)
    {
        var used = _rows.Sum(r => r.Bytes);
        StorageText.Text = T($"{(used == 0 ? $"0 {T("GB")}" : Files.FormatSize(used))} used by your packs · {Files.FormatSize(free)} free");
        StorageBar.Width = 352 * (used / (double)Math.Max(1, used + free));
    }

    async Task RefreshStatus()
    {
        var running = await Task.Run(() => _engine.IsRunning);
        var active = ActiveRow;
        if (!_moving) ShowPower(active is not null || _unsaved);
        Roll.Seed = (active ?? LastUsed)?.Name ?? "FiveM";
        Roll.Lit = (active ?? LastUsed)?.Tint ?? (Brush)FindResource("Ice");
        PowerTitle.Text = active is not null || _unsaved ? T("Pack on") : T("Pack off");
        PowerText.Text = running ? T("Close FiveM to switch.")
            : active is not null ? T("Turn it off to play without it.")
            : _unsaved ? T("Name it first.")
            : LastUsed is { } last ? T($"Turn on {last.Name}") : T("Import your first pack.");
        PowerText.SetResourceReference(TextBlock.ForegroundProperty, running ? "CardInk" : "CardDim");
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

    const string OldPack = "disabled ";
    string _noticeKey = "";

    /// <summary>One message at a time: the first that the user has not closed.</summary>
    void ShowNotice(string key, string text, string button, Func<Task> action, bool good = false)
    {
        if (Notice.Visibility == Visibility.Visible || ClosedNotices.Contains(key)) return;
        _noticeKey = key;
        NoticeIcon.Text = good ? "\uE896" : "\uE7BA";
        NoticeIcon.Foreground = (Brush)FindResource(good ? "Ice" : "Warn");
        NoticeText.Text = text;
        NoticeButton.Content = button;
        _notice = action;
        Notice.Visibility = Visibility.Visible;
    }

    async void OnNoticeClose(object s, RoutedEventArgs e)
    {
        if (_busy) return;
        ClosedNotices.Add(_noticeKey);
        if (_noticeKey.StartsWith(OldPack)) NoticeClosed?.Invoke(_noticeKey);
        await Do(() => Task.CompletedTask);
    }

    async void OnNotice(object s, RoutedEventArgs e) { if (_notice is { } n) await Do(n); }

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

    protected override void OnClosing(CancelEventArgs e)
    {
        // Closing during file moves would be recovered at next start, but there is no reason to allow it.
        if (_working) e.Cancel = true;
        else _timer.Stop();
        base.OnClosing(e);
    }
}
