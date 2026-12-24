// Drives what a scripted click cannot reach: hover, drag and drop, and mid-animation frames.
// Usage: UiTests <FiveM.app copy> <library copy> <picture> <pack folder> <output folder> [main | languages]
// "main" measures smoothness: run nothing else at the same time.
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PackSwitch;
using PackSwitch.Core;

static class P
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    static int _bad;
    static readonly bool OnDesktop = Environment.GetEnvironmentVariable("PACKSWITCH_DESKTOP") is not null;

    static void Check(string what, bool ok) { Console.WriteLine((ok ? "ok    " : "FAIL  ") + what); if (!ok) _bad++; }

    [STAThread]
    static int Main(string[] a)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/PackSwitch;component/Theme.xaml", UriKind.Relative) });
        app.DispatcherUnhandledException += (_, e) => { Check("no exception: " + e.Exception, false); e.Handled = true; };
        app.Dispatcher.BeginInvoke(async () =>
        {
            try { await Run(a); } catch (Exception e) { Check("harness: " + e, false); }
            app.Shutdown();
        });
        app.Run();
        Console.WriteLine("failures: " + _bad);
        return _bad;
    }

    static IEnumerable<T> Find<T>(DependencyObject o) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
        {
            var c = VisualTreeHelper.GetChild(o, i);
            if (c is T t) yield return t;
            foreach (var x in Find<T>(c)) yield return x;
        }
    }

    static T Named<T>(MainWindow w, string n) => (T)w.FindName(n);
    static Grid Card(MainWindow w, string name) => Find<Grid>(w).First(g => g.DataContext is PackRow r && r.Name == name && g.Height == 226);

    static void Shot(Window w, string file)
    {
        var root = (FrameworkElement)w.Content;
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen()) { dc.DrawRectangle(w.Background, null, new Rect(root.RenderSize)); dc.DrawRectangle(new VisualBrush(root), null, new Rect(root.RenderSize)); }
        var b = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        b.Render(v);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(b));
        using var f = File.Create(file); enc.Save(f);
    }

    static DragEventArgs Drag(UIElement target, RoutedEvent ev, string path)
    {
        var e = (DragEventArgs)typeof(DragEventArgs).GetConstructors(Any)[0].Invoke([new DataObject(DataFormats.FileDrop, new[] { path }), DragDropKeyStates.None, DragDropEffects.Copy, target, new Point(10, 10)]);
        e.RoutedEvent = ev;
        target.RaiseEvent(e);
        return e;
    }

    static async Task Until(Func<bool> f) { for (var i = 0; i < 80 && !f(); i++) await Task.Delay(100); }

    /// <summary>A tiny GTA V with its own ENB, plus one pack that brings another ENB and a sound.</summary>
    static string FakeGta(string lib)
    {
        var root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(lib))!, "GTA V");
        void W(string f, string t) { Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, t); }
        foreach (var f in new[] { "GTA5.exe", "d3d11.dll", "x64/audio/sfx/RESIDENT.rpf" }) W(Path.Combine(root, f), "own");
        foreach (var n in new[] { "Pack de Lucas", "Roleplay sombre" })
            foreach (var f in new[] { "d3d11.dll", "enbseries/a.fx", "x64/audio/sfx/RESIDENT.rpf" }) W(Path.Combine(lib, n, "gta", f), "pack");
        return root;
    }

    /// <summary>A pack with two versions, an option, and files in the wrong place.</summary>
    static string Messy(string at)
    {
        foreach (var (f, t) in new[] { ("Low/mods/route.rpf", "low"), ("Ultra/mods/route.rpf", "ultra"), ("Ultra/mods/ciel.rpf", "c"), ("mods/x.asi", "x"), ("mods/a.rpf", "a"), ("GTA V/sang.rpf", "s"), ("Divers/visualsettings.dat", "v"),
            ("Divers/reglage.ini", "1"), ("Divers/outil.dll", "2"), ("Divers/autre.cfg", "3"), ("Divers/tex.ytd", "y"), ("Divers/setup.exe", "e"), ("Divers/pack.oiv", "o"), ("Divers/lisez.txt", "l") })
        { var to = Path.Combine(at, "Pack en vrac", f); Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.WriteAllText(to, t); }
        return Path.Combine(at, "Pack en vrac");
    }

    /// <summary>A tidy pack with parts FiveM will not read or some servers refuse.</summary>
    static string Refused(string at)
    {
        at = Path.Combine(at, "Pack refus"); if (Directory.Exists(at)) return at;
        foreach (var f in new[] { "mods/bon.rpf", "plugins/d3d11.dll", "plugins/enbseries.ini", "plugins/OpenIV.asi", "PACK SON/ONESHOT_AMBIENCE.rpf", "citizen/common/data/relationships.dat" })
        { var to = Path.Combine(at, f); Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.WriteAllText(to, "x"); }
        // Open archive with content.xml only: an add-on for GTA V alone.
        var names = System.Text.Encoding.ASCII.GetBytes("\0content.xml\0"); using var w = new BinaryWriter(File.Create(Path.Combine(at, "mods", "dlc.rpf")));
        w.Write(0x52504637u); w.Write(1u); w.Write((uint)names.Length); w.Write(0x4E45504Fu); w.Write(new byte[16]); w.Write(names);
        return at;
    }

    static async Task Run(string[] a)
    {
        var (fivem, lib, picture, pack, output) = (a[0], a[1], a[2], a[3], a[4]);
        Lang.Use("fr");
        var engine = new Engine(fivem, lib, null, () => false, FakeGta(lib), () => false);
        var full = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(lib))!, "drop2", "Pack complet");
        foreach (var f in new[] { "Mods/route.rpf", "FIVEM/plugins/dxgi.dll", "GTA5/d3d11.dll", "GTA5/enbseries/x.fx", "PACK SON/RESIDENT.rpf", "PACK SON/WEAPONS_PLAYER.rpf" })
        { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(full, f))!); File.WriteAllText(Path.Combine(full, f), "x"); }
        // Settings saved under the app's former name are found, and newer ones win.
        var roaming = Path.Combine(output, "roaming"); if (Directory.Exists(roaming)) Directory.Delete(roaming, true);
        void Saved(string dir, string more) { Directory.CreateDirectory(Path.Combine(roaming, dir)); File.WriteAllText(Path.Combine(roaming, dir, "config.json"), $"{{\"FiveM\":{System.Text.Json.JsonSerializer.Serialize(fivem)},\"Library\":\"L\"{more}}}"); }
        string? Loaded() => typeof(App).GetMethod("Read", Any)!.Invoke(null, [roaming])?.ToString();
        Check("first start: no settings", Loaded() is null);
        Saved("PackFiveM", ""); Check("settings of the former name are kept", Loaded() is { } c1 && c1.Contains("Library = L") && c1.Contains(fivem));
        Saved("PackSwitch", ",\"Language\":\"de\""); Check("newer settings win", Loaded()?.Contains("Language = de") == true);
        File.WriteAllText(Path.Combine(roaming, "PackSwitch", "config.json"), "\0\0"); Check("damaged settings: the former ones are used", Loaded()?.Contains("Library = L") == true);
        File.WriteAllText(Path.Combine(roaming, "PackFiveM", "config.json"), $"{{\"FiveM\":{System.Text.Json.JsonSerializer.Serialize(Path.GetDirectoryName(fivem))},\"Library\":\"L\"}}"); Check("wrong FiveM folder saved by an older version: asked again", Loaded() is null);
        var part = a.Length > 5 ? a[5] : "";
        if (part is "" or "main") await Main(engine, lib, picture, pack, output, full);
        if (part is "" or "extra") await Extra(engine, output);
        if (part is "" or "languages1") await Languages(engine, output, full, Lang.All[..8]);
        if (part is "" or "languages2") await Languages(engine, output, full, Lang.All[8..]);
    }

    static MainWindow Hidden(Engine engine, double width, double height, int guide = -1) =>
        new(engine, guide: guide) { WindowStartupLocation = WindowStartupLocation.Manual, Left = OnDesktop ? 40 : -20000, Top = 40, Width = width, Height = height, ShowActivated = false, ShowInTaskbar = false };
    /// <summary>Everything a dialog says, with its folded parts open.</summary>
    static string Says(MainWindow w)
    {
        var panel = Named<StackPanel>(w, "AskChoices"); foreach (var x in panel.Children.OfType<Expander>()) x.IsExpanded = true; panel.UpdateLayout();
        return string.Join("\n", Find<TextBlock>(panel).Select(t => t.Text).Prepend(Named<TextBlock>(w, "AskText").Text));
    }
    static bool Asks(MainWindow w) => Named<Grid>(w, "Overlay").Visibility == Visibility.Visible && Named<WrapPanel>(w, "AskButtons").Children.Count > 0;
    static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static Button ById(DependencyObject o, string id) => Find<Button>(o).First(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == id);
    static void Press(MainWindow w, string text) => Click(Find<Button>(Named<Grid>(w, "Overlay")).First(b => b.Content as string == text));
    static ContextMenu Open() => PresentationSource.CurrentSources.OfType<PresentationSource>().Select(q => q.RootVisual).OfType<FrameworkElement>().SelectMany(Find<ContextMenu>).First(m => m.IsOpen);
    static bool Inside(MainWindow w, FrameworkElement x, double margin = 0)
    {
        var shell = (FrameworkElement)w.Content;
        var at = shell.PointFromScreen(x.PointToScreen(new Point()));
        return at.X >= margin - 1 && at.Y >= margin - 1 && at.X + x.ActualWidth <= shell.ActualWidth - margin + 1 && at.Y + x.ActualHeight <= shell.ActualHeight - margin + 1;
    }
    static void Save(FrameworkElement x, string file)
    {
        var b = new RenderTargetBitmap((int)x.ActualWidth, (int)x.ActualHeight, 96, 96, PixelFormats.Pbgra32); b.Render(x);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(b)); using var f = File.Create(file); enc.Save(f);
    }

    /// <summary>First-start guide, state of the pack, report, and menus at the edges of the window. Made for a hidden desktop: the windows are really on a screen.</summary>
    static async Task Extra(Engine engine, string output)
    {
        // Guide over a FiveM that already holds a pack.
        Directory.CreateDirectory(Path.Combine(engine.FiveM, "mods")); File.WriteAllText(Path.Combine(engine.FiveM, "mods", "mine.rpf"), "mine");
        var w = Hidden(engine, 960, 540, 0); w.Show(); await Until(() => w.GuideStep == 0); await Task.Delay(400); Shot(w, Path.Combine(output, "guide0a.png")); await Task.Delay(1000); Shot(w, Path.Combine(output, "guide0.png"));
        bool Fits() => new[] { "GuideTitle", "GuideText", "GuideNext", "GuidePicture" }.All(n => Inside(w, Named<FrameworkElement>(w, n), 20));
        Check("guide: opens, rest of the window locked, fits", Named<Grid>(w, "Guide").IsVisible && !Named<FrameworkElement>(w, "Body").IsEnabled && Fits());
        var next = Named<Button>(w, "GuideNext"); Click(next); await Task.Delay(500); Shot(w, Path.Combine(output, "guide1a.png")); await Task.Delay(900); Shot(w, Path.Combine(output, "guide1.png"));
        Check("guide: asks a name for the pack found", w.GuideStep == 1 && Named<TextBox>(w, "GuideName").IsVisible && Fits());
        Named<TextBox>(w, "GuideName").Text = "a/b"; Click(next); await Task.Delay(300); Shot(w, Path.Combine(output, "guide1b.png")); Check("guide: bad name explained", w.GuideStep == 1 && Named<TextBlock>(w, "GuideError").IsVisible && Fits());
        Named<TextBox>(w, "GuideName").Text = "Mon mix"; Click(next); await Until(() => w.GuideStep == 2); await Task.Delay(1500); Shot(w, Path.Combine(output, "guide2.png"));
        Check("guide: pack stored under its name, still installed", engine.Active == "Mon mix" && File.Exists(Path.Combine(engine.FiveM, "mods", "mine.rpf")) && Fits());
        Click(next); await Task.Delay(900);
        Check("guide: closes", w.GuideStep == -1 && !Named<Grid>(w, "Guide").IsVisible && Named<FrameworkElement>(w, "Body").IsEnabled);

        // State of the pack: not known, then a log with problems.
        var health = Named<Button>(w, "HeroHealth");
        Check("pack state: not checked yet", health.IsVisible && health.ToolTip as string == "Pas encore vérifié");
        File.WriteAllText(Path.Combine(engine.FiveM, "mods", "bad.rpf"), "bad"); Directory.CreateDirectory(Path.Combine(engine.FiveM, "logs"));
        File.WriteAllText(Path.Combine(engine.FiveM, "logs", $"CitizenFX_log_{DateTime.UtcNow.AddMinutes(1):yyyy-MM-ddTHHmmss}.log"), "x MainThrd/ Opening packfile cfx:/mods/bad.rpf failed - it didn't pass signing validation!\r\nx MainThrd/ Creating backbuffer.\r\n");
        // As when the game has just been closed.
        typeof(MainWindow).GetField("_wasRunning", Any)!.SetValue(w, true); await (Task)typeof(MainWindow).GetMethod("RefreshStatus", Any)!.Invoke(w, [])!; await Task.Delay(300); Shot(w, Path.Combine(output, "health1.png"));
        var notice = Named<Button>(w, "NoticeButton"); Check("pack state: warns after the game", notice.IsVisible && notice.Content as string == "Voir pourquoi" && health.ToolTip as string == "Ne marche pas dans ce pack : 1 fichier");
        Click(health); await Until(() => Asks(w)); await Task.Delay(400); Shot(w, Path.Combine(output, "health2.png"));
        Check("pack state: names the file and why", Says(w).Contains("bad.rpf\nSa signature est mauvaise") && Inside(w, Named<Border>(w, "Dialog"), 10));
        Press(w, "OK"); await Task.Delay(700); Check("pack state: notice gone once read, icon stays", !(notice.IsVisible && notice.Content as string == "Voir pourquoi") && health.IsVisible);

        // Help and report.
        Click(ById(w, "Help")); await Task.Delay(400); var help = Open(); Save(help, Path.Combine(output, "help.png"));
        Check("help menu: guide, report, version, inside the window", help.Items.Count == 3 && Inside(w, help, 10));
        ((MenuItem)help.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); help.IsOpen = false; await Until(() => Asks(w)); await Task.Delay(400); Shot(w, Path.Combine(output, "report.png"));
        var text = Named<TextBlock>(w, "AskText").Text;
        Check("report: shown before anything, no pack name, inside the window", text.Contains("bad.rpf") && text.Contains("Latest errors") && !text.Contains("Mon mix") && !text.Contains(Environment.UserName) && Inside(w, Named<Border>(w, "Dialog"), 10));
        Press(w, "Annuler"); await Task.Delay(400);

        // Menus at the edges, small and large window.
        foreach (var (width, height) in new[] { (960, 540), (1400, 900) })
        {
            (w.Width, w.Height) = (width, height); await Task.Delay(400);
            Click(ById(w, "Language")); await Task.Delay(400); var menu = Open(); if (width == 960) Save(menu, Path.Combine(output, "menu.png"));
            Check($"{width}x{height} language menu: inside, every language, a flag each", Inside(w, menu, 10) && menu.Items.Count == Lang.All.Length && menu.Items.OfType<MenuItem>().All(m => m.Icon is Image { Source: not null, ActualWidth: 24 }));
            menu.IsOpen = false; await Task.Delay(200);
            var open = typeof(MainWindow).GetMethod("OpenMenu", Any)!; var cards = Find<Grid>(w).Where(g => g.DataContext is PackRow && g.Height == 226 && g.IsVisible).ToList();
            var bad = new List<string>();
            foreach (var c in cards) foreach (var p in new[] { new Point(2, 2), new Point(c.ActualWidth - 2, c.ActualHeight - 2) })
            {
                var m = (ContextMenu)typeof(MainWindow).GetMethod("PackMenu", Any)!.Invoke(w, [c.DataContext])!; open.Invoke(w, [c, m, p]); await Task.Delay(60);
                if (!Inside(w, m, 10)) bad.Add($"{((PackRow)c.DataContext).Name} {p}"); m.IsOpen = false; await Task.Delay(30);
            }
            Check($"{width}x{height} pack menus at every corner of {cards.Count} cards stay inside {string.Join(" | ", bad)}", cards.Count > 2 && bad.Count == 0);
            Click(Named<Button>(w, "HeroMore")); await Task.Delay(300); var hero = Open(); Check($"{width}x{height} menu of the installed pack inside", Inside(w, hero, 10)); if (width == 960) Save(hero, Path.Combine(output, "heromenu.png")); hero.IsOpen = false; await Task.Delay(200);
        }

        // The smallest window: the whole left side fits, and the switch is on the card.
        (w.Width, w.Height) = (960, 540); await Task.Delay(500); Shot(w, Path.Combine(output, "small.png"));
        Check("smallest window: card, switch, launch and space all visible", new[] { "Front", "Power", "PowerText", "Launch", "Storage", "ImportButton", "Count" }.All(n => Inside(w, Named<FrameworkElement>(w, n), 8)));
        (w.Width, w.Height) = (1040, 620); await Task.Delay(300);

        // Favorites come first, and stay after a rename.
        ((ContextMenu)typeof(MainWindow).GetMethod("PackMenu", Any)!.Invoke(w, [Card(w, "FPS Boost").DataContext])!).Items.OfType<MenuItem>().First(m => m.Header as string == "Ajouter aux favoris").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); await Task.Delay(700);
        Check("favorite: first, with a star", Named<ItemsControl>(w, "Packs").Items[0] is PackRow { Name: "FPS Boost", Favorite: true }); Shot(w, Path.Combine(output, "favorite.png"));
        engine.Rename("FPS Boost", "FPS"); Check("favorite: kept by a rename", engine.ListPacks().Single(p => p.Name == "FPS").Favorite); engine.Rename("FPS", "FPS Boost");
        Click(Find<Button>(Card(w, "FPS Boost")).First(b => b.ToolTip as string == "Retirer des favoris")); await Task.Delay(700); Check("favorite: one click on the star removes it", !engine.ListPacks().Any(p => p.Favorite));

        // A closed message stays closed, and is remembered for an old pack.
        var closed = ""; w.NoticeClosed += k => closed = k; var bar = Named<Border>(w, "Notice"); Check("message about the old pack", bar.IsVisible && Named<TextBlock>(w, "NoticeText").Text.Contains("modsa"));
        Click(Named<Button>(w, "NoticeClose")); await Task.Delay(700); Check("message: closed for good", !bar.IsVisible && closed == "disabled modsa + pluginsa"); w.ClosedNotices.Clear();

        // Single-player mods: visible in the import, not ticked.
        var solo = Path.Combine(output, "solo"); foreach (var f in new[] { "mods/a.rpf", "GTA V/d3d11.dll", "GTA V/mods/update/update.rpf" }) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(solo, f))!); File.WriteAllText(Path.Combine(solo, f), "x"); }
        Drag(w, DragDrop.DropEvent, solo); await Until(() => Asks(w)); await Task.Delay(400); Shot(w, Path.Combine(output, "solo.png"));
        var options = Named<StackPanel>(w, "AskChoices").Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Select(o => o.IsChecked == true).ToList();
        Check("import: ENB announced without a choice, single-player mods visible and not ticked", options.SequenceEqual([false]) && Says(w).Contains("Dans GTA V : 1 fichier\n"));
        var photo = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(output))!, "photo.jpg"); w.AskPicture = () => photo;
        Press(w, "Nouveau pack"); await Until(() => Named<TextBlock>(w, "AskTitle").Text == "Nom du nouveau pack" && Asks(w)); Press(w, "Choisis une image"); await Until(() => Named<TextBlock>(w, "AskText").Text.Contains("photo.jpg") && Asks(w)); await Task.Delay(300); Shot(w, Path.Combine(output, "name.png")); Press(w, "OK"); await Task.Delay(1500);
        Check("import: picture chosen on the way", engine.ListPacks().Where(p => p.Solo > 0).All(p => engine.CoverOf(p.Name) is not null));
        Check("import: choice kept", engine.ListPacks().Any(p => p is { Solo: 1, SoloOn: false, Gta: 1, GtaOn: true }));

        // A pack that is not clear: versions first, then places, then the usual summary.
        string Title() => Named<TextBlock>(w, "AskTitle").Text;
        async Task Next(string title) { await Until(() => Asks(w) && Title() == title); await Task.Delay(400); }
        RadioButton Place(string id) => Find<RadioButton>(w).First(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == id);
        var messy = Messy(output);
        Drag(w, DragDrop.DropEvent, messy); await Next("Quelle version ?"); Shot(w, Path.Combine(output, "versions.png"));
        var versions = Named<StackPanel>(w, "AskChoices").Children.OfType<Button>().Select(b => (string)b.Content).ToList();
        Check("unclear pack: versions with their size " + string.Join(" / ", versions), versions.Count == 3 && versions[0].StartsWith("Low  ·") && versions[1].StartsWith("Ultra  ·") && versions[2] == "Tout installer");
        Press(w, "Annuler"); await Task.Delay(500); Check("unclear pack: cancel stores nothing", !Asks(w) && engine.ListPacks().All(p => p.Name != "Pack en vrac"));
        Drag(w, DragDrop.DropEvent, messy); await Next("Quelle version ?"); Press(w, versions[1]);
        await Next("Où vont ces fichiers ?"); Shot(w, Path.Combine(output, "places.png"));
        var radios = Find<RadioButton>(Named<StackPanel>(w, "AskChoices")).ToList();
        Check($"unclear pack: one likely place selected per row ({radios.Count(r => r.IsChecked == true)} rows)", radios.Count(r => r.IsChecked == true) == 5 && radios.Any(r => (string)r.Content == "Laisser de côté"));
        var tools = radios.First(r => (string)r.Content == "GTA V"); var visual = radios.First(r => (string)r.Content == "citizen");
        Check("unclear pack: suggestion for a visual file", visual.IsChecked == true && tools.IsChecked == false);
        tools.IsChecked = true; await Task.Delay(200); Check("unclear pack: one answer per row", radios.Count(r => r.IsChecked == true) == 5); Shot(w, Path.Combine(output, "places2.png"));
        Press(w, "Continuer"); await Next("Importer ce pack ?"); Shot(w, Path.Combine(output, "messy.png"));
        var summary = Says(w); await Task.Delay(100); Shot(w, Path.Combine(output, "messy2.png"));
        Check("unclear pack: says why files are left out", summary.Contains("Les programmes ne sont jamais installés :") && summary.Contains("tex.ytd") && summary.Contains("OpenIV"));
        Press(w, "Nouveau pack"); await Next("Nom du nouveau pack"); Press(w, "OK"); await Until(() => engine.ListPacks().Any(p => p.Name == "Pack en vrac")); await Task.Delay(500);
        string In(string f) => File.ReadAllText(Path.Combine(engine.Library, "Pack en vrac", f));
        Check("unclear pack: files where the answers say", In("mods/route.rpf") == "ultra" && In("plugins/x.asi") == "x" && In("mods/sang.rpf") == "s" && In("citizen/common/data/visualsettings.dat") == "v" && In("gta/outil.dll") == "2" && !File.Exists(Path.Combine(engine.Library, "Pack en vrac", "mods", "x.asi")));
        // Nothing usable: the reason is in the message.
        var useless = Path.Combine(output, "Texture"); Directory.CreateDirectory(useless); File.WriteAllText(Path.Combine(useless, "ciel.ytd"), "x");
        Drag(w, DragDrop.DropEvent, useless); await Next("Impossible"); Check("nothing to install: says why", Named<TextBlock>(w, "AskText").Text.Contains(".rpf :\n") && Named<TextBlock>(w, "AskText").Text.Contains("ciel.ytd")); Shot(w, Path.Combine(output, "useless.png")); Press(w, "OK"); await Task.Delay(300);
        // What FiveM or some servers will not take is said before the import.
        Drag(w, DragDrop.DropEvent, Refused(output)); await Next("Importer ce pack ?"); Shot(w, Path.Combine(output, "refused.png")); summary = Says(w);
        Check("import: unreadable mod, pure mode sound, forbidden plugin and ENB settings announced", summary.Contains("assembly.xml dedans) :\ndlc.rpf") && !summary.Contains("bon.rpf") && summary.Contains("pour y jouer :\nONESHOT_AMBIENCE.rpf") && summary.Contains("OpenIV.asi l'empêche") && summary.Contains("relationships.dat") && summary.Contains("Les réglages ENB de ce pack vont aussi dans GTA V"));
        Press(w, "Annuler"); await Task.Delay(400);
        // Added to a stored pack: the new sound is not wanted, the pack's own answer does not change.
        Drag(w, DragDrop.DropEvent, Refused(output)); await Next("Importer ce pack ?");
        Named<StackPanel>(w, "AskChoices").Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().First().IsChecked = false; Press(w, "Ajouter à un pack existant");
        await Next("Ajouter à quel pack ?"); Press(w, "Roleplay sombre"); await Task.Delay(700); await Until(() => File.Exists(Path.Combine(engine.Library, "Roleplay sombre", "mods", "bon.rpf")) || Asks(w)); if (Asks(w)) Press(w, "Remplacer"); await Until(() => File.Exists(Path.Combine(engine.Library, "Roleplay sombre", "mods", "bon.rpf"))); await Task.Delay(700);
        Check("add to a pack: its sounds stay on, the unwanted one is left out", engine.ListPacks().Single(p => p.Name == "Roleplay sombre") is { SoundOn: true, Sounds: 1 }); if (Asks(w)) Press(w, "OK"); await Task.Delay(300);
        // Something FiveM is still writing: said once, and the window keeps answering.
        var index = Path.Combine(engine.FiveM, "content_index.xml"); var whole = File.ReadAllBytes(index); File.WriteAllText(index, "<R><Ca");
        async Task Nothing() => await (Task)typeof(MainWindow).GetMethod("Do", Any)!.Invoke(w, [(Func<Task>)(() => Task.CompletedTask)])!;
        await Nothing(); var stuck = (bool)typeof(MainWindow).GetField("_busy", Any)!.GetValue(w)!; File.WriteAllBytes(index, whole); await Nothing();
        Check("unreadable file: the window keeps answering", !stuck && !(bool)typeof(MainWindow).GetField("_busy", Any)!.GetValue(w)!);
        // A server that takes no mods: not the pack's fault.
        File.Delete(Path.Combine(engine.FiveM, "mods", "bad.rpf"));
        File.WriteAllText(Path.Combine(engine.FiveM, "logs", $"CitizenFX_log_{DateTime.UtcNow.AddMinutes(5):yyyy-MM-ddTHHmmss}.log"), "x MainThrd/ hello from \"C:\\F\\FiveM.exe\" -b3095  -pure_2 -switchcl:1 \"fivem://connect/x\"\r\nx MainThrd/ Creating backbuffer.\r\n");
        Click(health); await Until(() => Asks(w)); await Task.Delay(400); Shot(w, Path.Combine(output, "pure.png"));
        Check("pack state: a server without mods is explained", Title() == "Le dernier serveur n'accepte pas les mods" && Named<TextBlock>(w, "AskText").Text.Contains("Ça ne vient pas de ton pack.")); Press(w, "OK"); await Task.Delay(400);
        w.Close();

        // Changing the language during the guide keeps the step.
        Lang.Use("ja"); var y = Hidden(engine, 1040, 620, 2); y.Show(); await Until(() => y.GuideStep == 2); await Task.Delay(1300); Shot(y, Path.Combine(output, "guide_ja.png")); Check("guide: goes on at the same step", y.GuideStep == 2); y.Close(); Lang.Use("fr");
    }

    static async Task Main(Engine engine, string lib, string picture, string pack, string output, string full)
    {
        var w = new MainWindow(engine) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, ShowActivated = false, ShowInTaskbar = false };
        w.Show();
        await Until(() => Find<Sphere>(w).Count() > 4); await Task.Delay(1200);
        void Press(string text) => Find<Button>(Named<Grid>(w, "Overlay")).First(b => b.Content as string == text).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool Asking() => Named<Grid>(w, "Overlay").Visibility == Visibility.Visible && Named<WrapPanel>(w, "AskButtons").Children.Count > 0;

        // sound and GTA buttons
        string InGta(string f) => File.ReadAllText(Path.Combine(engine.Gta!, f));
        System.Windows.Controls.Primitives.ToggleButton Chip(string n, string tag) => Find<System.Windows.Controls.Primitives.ToggleButton>(Card(w, n)).First(b => b.Tag as string == tag);
        void Tap(System.Windows.Controls.Primitives.ToggleButton b) => typeof(System.Windows.Controls.Primitives.ToggleButton).GetMethod("OnClick", Any)!.Invoke(b, null);
        bool Free() => !(bool)typeof(MainWindow).GetField("_busy", Any)!.GetValue(w)!;
        Check("buttons only on packs that have these parts", Chip("Pack de Lucas", "sound").IsVisible && !Chip("Pack de Lucas", "gta").IsVisible && !Chip("FPS Boost", "sound").IsVisible && !Chip("FPS Boost", "gta").IsVisible);
        Tap(Chip("Pack de Lucas", "sound")); await Until(Free); await Task.Delay(200);
        Check("sound off for a stored pack", Chip("Pack de Lucas", "sound").IsChecked == false && !Chip("Pack de Lucas", "gta").IsVisible && engine.ListPacks().Single(p => p.Name == "Pack de Lucas") is { SoundOn: false, GtaOn: true });
        Shot(w, Path.Combine(output, "g1.png"));
        Check("message at the bottom: no card behind it", Named<Border>(w, "Toast").IsVisible && Named<ScrollViewer>(w, "Scroller") is var sc && sc.TranslatePoint(new Point(0, sc.ActualHeight), w).Y <= Named<Border>(w, "Toast").TranslatePoint(new Point(), w).Y + 1);

        // picture dropped on a card
        var over = Drag(Card(w, "Roleplay sombre"), DragDrop.DragOverEvent, picture);
        Check("picture over a card is accepted", over.Effects == DragDropEffects.Copy && Named<TextBlock>(w, "DropText").Text.Contains("Roleplay sombre"));
        Drag(Card(w, "Roleplay sombre"), DragDrop.DropEvent, picture);
        await Until(() => engine.CoverOf("Roleplay sombre") is not null); await Task.Delay(500);
        Check("picture became the cover", ((PackRow)Card(w, "Roleplay sombre").DataContext).HasImage);
        Check("drop hint gone", Named<Grid>(w, "DropHint").Visibility == Visibility.Collapsed);
        Shot(w, Path.Combine(output, "h1.png"));

        // hover
        foreach (var n in new[] { "Roleplay sombre", "Clip YouTube" })
            foreach (var ev in new[] { Mouse.MouseEnterEvent, Mouse.MouseMoveEvent }) Card(w, n).RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = ev });
        var tile = Find<Button>(w).First(b => b.DataContext is ImportTile);
        tile.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
        var key = (DependencyPropertyKey)typeof(UIElement).GetField("IsMouseOverPropertyKey", Any)!.GetValue(null)!;
        Named<Button>(w, "Launch").SetValue(key, true);
        await Task.Delay(550);
        Check("card lights up", Card(w, "Clip YouTube").Children.OfType<Border>().First(b => b.Tag as string == "spot").Opacity > 0.9);
        Shot(w, Path.Combine(output, "h2.png"));
        var label = Find<TextBlock>(Named<Button>(w, "Launch")).First(t => t.Text == "Lancer FiveM");
        Check("launch text is dark on ice", ((SolidColorBrush)label.Foreground).Color.R < 40);
        Named<Button>(w, "Launch").SetValue(key, false);
        foreach (var n in new[] { "Roleplay sombre", "Clip YouTube" }) Card(w, n).RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
        tile.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
        await Task.Delay(400);
        Check("card light goes away", Card(w, "Clip YouTube").Children.OfType<Border>().First(b => b.Tag as string == "spot").Opacity < 0.05);

        // pack dropped on the window
        Drag(w, DragDrop.DragOverEvent, pack); await Task.Delay(400);
        Check("pack over the window is accepted", Named<TextBlock>(w, "DropText").Text == "Lâche pour importer"); Shot(w, Path.Combine(output, "h3.png"));
        Drag(w, DragDrop.DragLeaveEvent, pack); await Task.Delay(300);
        Check("hint goes away when leaving", Named<Grid>(w, "DropHint").Visibility == Visibility.Collapsed);
        Drag(w, DragDrop.DropEvent, pack); await Until(Asking);
        Check("drop asks before importing", Named<TextBlock>(w, "AskTitle").Text == "Importer ce pack ?");
        Press("Ajouter à un pack existant"); await Until(() => Find<Button>(Named<StackPanel>(w, "AskChoices")).Any()); await Task.Delay(400);
        Shot(w, Path.Combine(output, "h4.png"));
        Press("FPS Boost"); await Until(() => Named<TextBlock>(w, "ToastText").Text.StartsWith("Ajouté"));
        Check("added to the chosen pack", File.Exists(Path.Combine(lib, "FPS Boost", "mods", "blood.rpf")));

        bool Moving() => (bool)typeof(MainWindow).GetField("_moving", Any)!.GetValue(w)!;
        bool Idle() => !Moving() && !(bool)typeof(MainWindow).GetField("_busy", Any)!.GetValue(w)!;
        double Switch() => Named<RollSwitch>(w, "Roll").Value;
        async Task Film(string tag, int frames)
        {
            // One frame with every pixel in place, just before the impact.
            async void Last() { await Until(() => Named<Flight>(w, "Pixels").Busy); for (var i = 0; i < 400 && Named<Flight>(w, "Pixels").Busy; i++) { if (Landed()) { Shot(w, Path.Combine(output, tag + "_end.png")); return; } await Task.Delay(8); } }
            bool Landed() { var f = Named<Flight>(w, "Pixels"); return typeof(Flight).GetField("_step", Any)!.GetValue(f)!.ToString() == "Fly" && (double)typeof(Flight).GetProperty("Age", Any)!.GetValue(f)! > 0.84; }
            if (frames == 0) Last();
            for (var i = 0; i < frames; i++) { Shot(w, Path.Combine(output, $"{tag}{i:00}.png")); await Task.Delay(30); }
            await Until(Idle); await Task.Delay(700);
        }
        void Activate(string n) => Find<Button>(Card(w, n)).First(b => b.Content as string == "Activer").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Power() => Named<Button>(w, "Power").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        // Smoothness: how long the interface thread needs per frame while pixels fly.
        async Task Smooth(string what, Action go)
        {
            await Until(Idle); await Task.Delay(500);
            var gaps = new List<double>(); var costs = new List<double>(); var last = TimeSpan.Zero; var watch = System.Diagnostics.Stopwatch.StartNew();
            void Tick(object? _, EventArgs e) { var t = ((RenderingEventArgs)e).RenderingTime; if (t != last && Named<Flight>(w, "Pixels").Busy) gaps.Add(watch.Elapsed.TotalMilliseconds); if (t != last) { watch.Restart(); last = t; if (Named<Flight>(w, "Pixels").Busy) { var one = System.Diagnostics.Stopwatch.StartNew(); w.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => costs.Add(one.Elapsed.TotalMilliseconds)); } } }
            CompositionTarget.Rendering += Tick; go(); await Until(Moving); await Until(Idle); CompositionTarget.Rendering -= Tick;
            gaps.Sort(); costs.Sort();
            var (median, p95) = gaps.Count == 0 ? (999, 999) : (gaps[gaps.Count / 2], gaps[(int)(gaps.Count * 0.95)]);
            Check($"{what}: {gaps.Count} frames, median {median:0} ms, 95% under {p95:0} ms; own work per frame: median {costs[costs.Count / 2]:0.0} ms, 95% under {costs[(int)(costs.Count * 0.95)]:0.0} ms", gaps.Count > 10 && costs[costs.Count / 2] < 12 && costs[(int)(costs.Count * 0.95)] < 22);
        }
        await Smooth("photo flight is smooth", () => Activate("Roleplay sombre"));
        await Smooth("sphere flight is smooth", () => Activate("Pack de Lucas"));
        await Task.Delay(500);
        Check("pack installed in GTA without its sound", InGta("d3d11.dll") == "pack" && InGta("x64/audio/sfx/RESIDENT.rpf") == "own");
        Tap(Named<System.Windows.Controls.Primitives.ToggleButton>(w, "HeroSound")); await Until(Free); await Task.Delay(200);
        Check("sound switched on while active", InGta("x64/audio/sfx/RESIDENT.rpf") == "pack" && Named<System.Windows.Controls.Primitives.ToggleButton>(w, "HeroSound").IsChecked == true);
        // The ENB part: only in the menu, with a warning. Its button is on the card only while it is off.
        var heroGta = Named<System.Windows.Controls.Primitives.ToggleButton>(w, "HeroGta");
        void GtaMenu() => ((ContextMenu)typeof(MainWindow).GetMethod("PackMenu", Any)!.Invoke(w, [typeof(MainWindow).GetProperty("ActiveRow", Any)!.GetValue(w)])!).Items.OfType<MenuItem>().First(m => m.Header as string == "Fichiers GTA V (ENB)").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check("no GTA button while everything is on", !heroGta.IsVisible);
        GtaMenu(); await Until(Asking); await Task.Delay(300); Shot(w, Path.Combine(output, "g4.png")); Press("Annuler"); await Until(Free); await Task.Delay(200);
        Check("GTA files: warned, cancel changes nothing", InGta("d3d11.dll") == "pack" && !heroGta.IsVisible);
        GtaMenu(); await Until(Asking); Press("Couper"); await Until(Free); await Task.Delay(300);
        Check("GTA files switched off while active, and the card shows it", InGta("d3d11.dll") == "own" && !File.Exists(Path.Combine(engine.Gta!, "enbseries/a.fx")) && heroGta.IsVisible && heroGta.IsChecked == false);
        Shot(w, Path.Combine(output, "g2.png"));
        Tap(heroGta); await Until(Free); await Task.Delay(300);
        Check("one click puts them back, without a question", InGta("d3d11.dll") == "pack" && !heroGta.IsVisible && !Asking());
        Activate("Clip YouTube"); await Film("s", 0);
        Check("GTA back to its own files", InGta("d3d11.dll") == "own" && InGta("x64/audio/sfx/RESIDENT.rpf") == "own");
        Check("sphere pack landed", engine.Active == "Clip YouTube" && Named<TextBlock>(w, "HeroName").Text == "Clip YouTube" && Named<Grid>(w, "Pack").Clip is null && Switch() > 0.98);
        Activate("Roleplay sombre"); await Film("p", 0);
        Check("photo pack landed", engine.Active == "Roleplay sombre" && Named<Grid>(w, "Pack").Clip is null && Switch() > 0.98);
        Shot(w, Path.Combine(output, "h5.png"));
        // Pixels of a photo must stay inside the card's rounded corners.
        var card = new Rect(100, 50, 372, 276); const double round = 30;
        var outside = Flight.FromPicture((BitmapSource)Cover.Load(picture, 800)!, card, round).Where(b => b.Opacity > 0).Count(b =>
            new[] { -1, 1 }.SelectMany(i => new[] { -1, 1 }.Select(j => new Point(b.At.X + i * b.Size / 2, b.At.Y + j * b.Size / 2))).Any(q =>
            {
                var dx = Math.Max(0, Math.Max(card.X + round - q.X, q.X - card.Right + round)); var dy = Math.Max(0, Math.Max(card.Y + round - q.Y, q.Y - card.Bottom + round));
                return Math.Sqrt(dx * dx + dy * dy) > round + 2.5;
            }));
        Check($"photo pixels follow the rounded corners ({outside} outside)", outside == 0);

        // While pixels fly back, neither card may show the pack.
        var early = 0; var seen = 0;
        void Watch(object? _, EventArgs e)
        {
            if (!Named<Flight>(w, "Pixels").Busy) return;
            // The app never reads this file during a switch: here it can be in the middle of being written.
            try { if (engine.Active is not null) return; } catch (IOException) { return; }
            var small = Find<Grid>(w).FirstOrDefault(g => g.DataContext is PackRow { Name: "Roleplay sombre" } && g.Height == 226);
            if (small is null) return;
            seen++;
            if (small.Children.OfType<FrameworkElement>().Skip(1).Any(x => x.Clip is null || !x.Clip.IsEmpty())) early++;
        }
        CompositionTarget.Rendering += Watch;
        Power(); await Film("o", 0);
        CompositionTarget.Rendering -= Watch;
        Check($"small card stays empty until the pixels land ({seen} frames watched)", seen > 5 && early == 0);
        Check("small card is filled afterwards", Card(w, "Roleplay sombre").Children.OfType<FrameworkElement>().All(x => x.Clip is null));
        Check("switched off", engine.Active is null && Switch() < 0.02 && Named<TextBlock>(w, "HeroName").Text == "FiveM d'origine" && Named<Image>(w, "Leaving").Visibility == Visibility.Collapsed);
        Shot(w, Path.Combine(output, "h6.png"));
        Power(); await Until(() => engine.Active is not null); await Until(Idle); await Task.Delay(700);
        Check("switched back on", engine.Active == "Roleplay sombre" && Switch() > 0.98);
        using (File.Open(Path.Combine(lib, "FPS Boost", "plugins", "dxgi.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Activate("FPS Boost"); await Until(Asking);
            Check("locked file: explained, nothing changed, pixels gone", Named<TextBlock>(w, "AskTitle").Text == "Fichier bloqué" && engine.Active == "Roleplay sombre" && !Named<Flight>(w, "Pixels").Busy);
            Press("OK"); await Until(Idle); await Task.Delay(800);
            Check("small card is filled again after the failure", Card(w, "FPS Boost").Children.OfType<FrameworkElement>().All(x => x.Clip is null));
            Check("switch and card back to the old pack", Switch() > 0.98 && Named<Grid>(w, "Pack").Clip is null && Named<TextBlock>(w, "HeroName").Text == "Roleplay sombre");
        }
        Named<TextBox>(w, "Search").Text = "zzz"; await Task.Delay(100);
        Power(); await Until(() => engine.Active is null); await Until(Idle);
        Check("card hidden by the search: still works", engine.Active is null);
        Named<TextBox>(w, "Search").Text = "";
        foreach (var s in new[] { WindowState.Maximized, WindowState.Normal }) { w.WindowState = s; await Task.Delay(300); }
        Check("maximize and restore", w.WindowState == WindowState.Normal);
        // import dialog with GTA files and sounds, sound left out
        Drag(w, DragDrop.DropEvent, full); await Until(Asking); await Task.Delay(400);
        var options = Named<StackPanel>(w, "AskChoices").Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().ToList();
        Check("import only offers the sound", options.Count == 1 && options[0].IsChecked == true && Says(w).Contains("Dans GTA V : 2 fichiers\n"));
        Tap(options[0]); await Task.Delay(100); Shot(w, Path.Combine(output, "g3.png"));
        Press("Nouveau pack"); await Until(() => Named<TextBlock>(w, "AskTitle").Text == "Nom du nouveau pack" && Asking()); Press("OK"); await Until(Idle); await Task.Delay(300);
        Check("imported without sound, sound kept aside", engine.ListPacks().Single(p => p.Name == "Pack complet") is { SoundOn: false, GtaOn: true, Sounds: 2, Gta: 2, Mods: 1, Plugins: 1 });

        // Share from the pack menu, then drop the file as somebody else would.
        var sent = Path.Combine(output, "sent.zip"); File.Delete(sent); w.AskFile = _ => sent;
        void MenuOf(string n, string item) => ((ContextMenu)typeof(MainWindow).GetMethod("PackMenu", Any)!.Invoke(w, [Card(w, n).DataContext])!).Items.OfType<MenuItem>().First(m => m.Header as string == item).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        MenuOf("Roleplay sombre", "Partager"); await Until(Asking); await Task.Delay(400); Shot(w, Path.Combine(output, "share1.png"));
        Check("share only offers the sound", Named<StackPanel>(w, "AskChoices").Children.Count == 1);
        Press("Créer le fichier"); await Until(() => Named<TextBlock>(w, "ToastText").Text.Contains("prêt à être partagé")); await Until(Free); await Task.Delay(400); Shot(w, Path.Combine(output, "share2.png"));
        Check("file created, with a button to find it", File.Exists(sent) && Named<Button>(w, "ToastButton").Content as string == "Voir le fichier");
        Drag(w, DragDrop.DropEvent, sent); await Until(() => Asking() && Named<TextBlock>(w, "AskTitle").Text == "Importer ce pack ?"); await Task.Delay(300); Shot(w, Path.Combine(output, "share3.png"));
        Press("Nouveau pack"); await Until(() => Named<TextBlock>(w, "AskTitle").Text == "Nom du nouveau pack" && Asking());
        Check("name comes with the file", Named<TextBox>(w, "AskInput").Text == "Roleplay sombre"); Named<TextBox>(w, "AskInput").Text = "Recu"; Press("OK"); await Until(Free); await Task.Delay(300);
        Check("received with its picture and its GTA files", engine.CoverOf("Recu") is not null && engine.ListPacks().Single(p => p.Name == "Recu") is { Sounds: 1, Mods: 2, Gta: 2, GtaOn: true });

        // A PC where ReShade was never accepted.
        var ini = Path.Combine(engine.FiveM, "CitizenFX.ini"); const string game = "[Game]\r\nIVPath=C:\\x\r\n"; File.WriteAllText(ini, game);
        foreach (var n in new[] { "NVE x QuantV été", "Custom Réaliste" }) File.Copy(Path.Combine(AppContext.BaseDirectory, "TestReShade.dll"), Path.Combine(lib, n, "plugins", "dxgi.dll"), true);
        bool Blocked() => Asking() && Named<TextBlock>(w, "AskTitle").Text == "FiveM bloque ReShade";
        Activate("NVE x QuantV été"); await Until(Blocked); await Task.Delay(500); Shot(w, Path.Combine(output, "reshade1.png"));
        Check("blocked ReShade: the pack is on and the app asks", Blocked() && engine.Active == "NVE x QuantV été");
        Press("Plus tard"); await Until(Free); await Task.Delay(500); Shot(w, Path.Combine(output, "reshade2.png"));
        var notice = Named<Button>(w, "NoticeButton");
        Check("later: nothing written, a notice stays", File.ReadAllText(ini) == game && notice.IsVisible && notice.Content as string == "Débloquer");
        notice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Until(Blocked); Press("Accepter et ajouter la ligne"); await Until(() => Named<TextBlock>(w, "ToastText").Text.StartsWith("C'est fait")); await Until(Free); await Task.Delay(400);
        Check("accepted: line added, notice gone", ReShade.IsAccepted(ini) && File.ReadAllText(ini).StartsWith(game) && notice.Content as string != "Débloquer" | !notice.IsVisible);
        Activate("Custom Réaliste"); await Until(() => engine.Active == "Custom Réaliste"); await Until(Idle); await Task.Delay(1200);
        Check("next pack: no question", !Asking() && engine.Active == "Custom Réaliste");
        w.Close();
    }

    static async Task Languages(Engine engine, string output, string full, (string Code, string Name)[] some)
    {
        // Every language at the smallest window: no text may be cut off without a sign.
        foreach (var (code, _) in some)
        {
            Lang.Use(code);
            var x = new MainWindow(engine) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Width = 960, Height = 540, ShowActivated = false, ShowInTaskbar = false };
            x.Show(); await Until(() => Find<Sphere>(x).Count() > 4); await Task.Delay(900);
            List<string> Cut() => Find<TextBlock>(x).Where(t => t.IsVisible && t.Text.Length > 1 && t.TextTrimming == TextTrimming.None).Where(t =>
            {
                var wrap = t.TextWrapping != TextWrapping.NoWrap;
                var free = new TextBlock { Text = t.Text, FontFamily = t.FontFamily, FontSize = t.FontSize, FontWeight = t.FontWeight, TextWrapping = t.TextWrapping, LineHeight = t.LineHeight, Language = t.Language };
                free.Measure(new Size(wrap ? t.ActualWidth + 0.5 : double.PositiveInfinity, double.PositiveInfinity));
                if (wrap ? free.DesiredSize.Height > t.ActualHeight + 1 : free.DesiredSize.Width > t.ActualWidth + 1) return true;
                // Also cut when a parent is narrower than the text.
                return LayoutInformation.GetLayoutClip(t) is { } c && (c.Bounds.Width < t.ActualWidth - 1 || c.Bounds.Height < t.ActualHeight - 1);
            }).Select(t => t.Text).Distinct().ToList();
            var cut = Cut(); Shot(x, Path.Combine(output, $"lang_{code}.png"));
            Drag(x, DragDrop.DropEvent, full); await Until(() => Named<WrapPanel>(x, "AskButtons").Children.Count > 0 && Named<Grid>(x, "Overlay").Visibility == Visibility.Visible); await Task.Delay(350);
            cut.AddRange(Cut()); Shot(x, Path.Combine(output, $"langd_{code}.png"));
            Named<WrapPanel>(x, "AskButtons").Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(300);
            Drag(x, DragDrop.DropEvent, Messy(output));
            for (var q = 0; q < 3; q++)
            {
                var before = q; await Until(() => Asks(x) && (before == 0 ? Named<StackPanel>(x, "AskChoices").Children.OfType<Button>().Any() : before == 1 ? Find<RadioButton>(x).Any() : Find<Expander>(Named<StackPanel>(x, "AskChoices")).Any()));
                await Task.Delay(350); cut.AddRange(Cut()); if (!Inside(x, Named<Border>(x, "Dialog"), 10)) cut.Add($"question {q} outside"); Shot(x, Path.Combine(output, $"langq{q}_{code}.png"));
                Click(q == 0 ? Named<StackPanel>(x, "AskChoices").Children.OfType<Button>().ElementAt(1) : q == 1 ? Named<WrapPanel>(x, "AskButtons").Children.OfType<Button>().Last() : Named<WrapPanel>(x, "AskButtons").Children.OfType<Button>().First());
            }
            await Task.Delay(300);
            Drag(x, DragDrop.DropEvent, Refused(output)); await Until(() => Asks(x)); await Task.Delay(350); cut.AddRange(Cut()); if (!Inside(x, Named<Border>(x, "Dialog"), 10)) cut.Add("refused outside"); Shot(x, Path.Combine(output, $"langf_{code}.png"));
            Click(Named<WrapPanel>(x, "AskButtons").Children.OfType<Button>().First()); await Task.Delay(300);
            var menuRow = Find<Grid>(x).First(g => g.DataContext is PackRow { HasSound: true }).DataContext;
            _ = (Task)typeof(MainWindow).GetMethod("Share", Any)!.Invoke(x, [menuRow])!; await Task.Delay(400); cut.AddRange(Cut()); Shot(x, Path.Combine(output, $"langs_{code}.png"));
            Named<WrapPanel>(x, "AskButtons").Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(300);
            _ = (Task)typeof(MainWindow).GetMethod("UnblockReShade", Any)!.Invoke(x, [])!; await Task.Delay(400); cut.AddRange(Cut()); Shot(x, Path.Combine(output, $"langr_{code}.png"));
            Named<WrapPanel>(x, "AskButtons").Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(300);
            async Task Dialog(Task shown, string tag) { await Until(() => Asks(x)); await Task.Delay(300); cut.AddRange(Cut()); if (!Inside(x, Named<Border>(x, "Dialog"), 10)) cut.Add(tag + " outside"); Shot(x, Path.Combine(output, $"{tag}_{code}.png")); Click(Named<WrapPanel>(x, "AskButtons").Children.OfType<Button>().First()); await shown; await Task.Delay(300); }
            var dialog = typeof(MainWindow).GetMethod("ReportProblem", Any)!; await Dialog((Task)dialog.Invoke(x, [])!, "langp");
            if (engine.Active is not null) await Dialog((Task)typeof(MainWindow).GetMethod("ShowHealth", Any)!.Invoke(x, [])!, "langh");
            for (var step = 0; step < 3; step++)
            {
                typeof(MainWindow).GetField("_unsaved", Any)!.SetValue(x, step == 1);
                typeof(MainWindow).GetMethod("ShowGuide", Any)!.Invoke(x, [step]); await Task.Delay(700); Shot(x, Path.Combine(output, $"langg{step}_{code}.png")); cut.AddRange(Cut().Where(t => Named<TextBlock>(x, "GuideTitle").Text == t || Named<TextBlock>(x, "GuideText").Text == t));
                foreach (var n in new[] { "GuideTitle", "GuideNext", "GuideSkip" }) if (Named<FrameworkElement>(x, n) is { IsVisible: true } g && !Inside(x, g, 10)) cut.Add($"{n} outside at step {step}");
            }
            typeof(MainWindow).GetMethod("CloseGuide", Any)!.Invoke(x, []);
            Check($"{code}: nothing cut off {string.Join(" | ", cut)}", cut.Count == 0);
            if (code == "en")
            {
                Find<Button>(x).First(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Language").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(400);
                var menu = PresentationSource.CurrentSources.OfType<PresentationSource>().Select(q => q.RootVisual).OfType<FrameworkElement>().SelectMany(Find<ContextMenu>).First();
                Check("language menu lists every language", menu.Items.Count == Lang.All.Length);
                var b = new RenderTargetBitmap((int)menu.ActualWidth, (int)menu.ActualHeight, 96, 96, PixelFormats.Pbgra32); b.Render(menu);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(b)); using (var f = File.Create(Path.Combine(output, "menu.png"))) enc.Save(f);
                menu.IsOpen = false;
            }
            x.Close();
        }
    }
}
