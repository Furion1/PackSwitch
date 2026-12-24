using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using PackSwitch.Core;
using Velopack;

namespace PackSwitch;

public partial class App : Application
{
    sealed record Config(string FiveM, string Library, string? Gta = null, string? Language = null, string[]? Closed = null);

    /// <summary>PACKSWITCH_ROAMING moves the settings elsewhere, to test installing and uninstalling without the real ones.</summary>
    static readonly string Roaming = Environment.GetEnvironmentVariable("PACKSWITCH_ROAMING") ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    static readonly string ConfigFile = Path.Combine(Roaming, "PackSwitch", "config.json");
    static bool _updated;
    Mutex? _mutex;

    [STAThread]
    static void Main()
    {
        // Must come first: the installer and the updater start the app to run their own steps.
        VelopackApp.Build().OnRestarted(_ => _updated = true).OnBeforeUninstallFastCallback(_ => Leave()).Run();
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }

    /// <summary>
    /// The app is being uninstalled: FiveM and GTA V go back to how they were, the packs stay in their folder.
    /// Windows allows 30 seconds and no window. If it stops halfway, the next start of the app undoes it.
    /// </summary>
    static void Leave()
    {
        try
        {
            if ((Read(Roaming) ?? Usual()) is not { } config || !Directory.Exists(config.Library)) return;
            Use(config.Language ?? OfWindows);
            var engine = new Engine(config.FiveM, config.Library, Path.Combine(Roaming, "CitizenFX", "gta5_settings.xml"), gta: Gta.IsGame(config.Gta) ? config.Gta : Gta.Find(config.FiveM));
            // Written first: if Windows cuts the work short, the user still finds out how to put things back.
            var note = Path.Combine(config.Library, "PackSwitch.txt");
            void Tell(string reason) => File.WriteAllText(note, T($"PackSwitch was uninstalled, but the pack “{engine.Active}” is still in FiveM.") + "\r\n\r\n" + reason
                + T("To put everything back: install PackSwitch again, turn the pack off, then uninstall it."));
            if (engine.Active is not null) Tell("");
            if (engine.Leave() is not { } reason)
            {
                foreach (var f in new[] { note, ConfigFile, Path.Combine(config.Library, "_errors.log") }) File.Delete(f);
                return;
            }
            Tell(reason + "\r\n\r\n");
            // Not started from the app's folder, which is about to be deleted.
            Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { note }, WorkingDirectory = config.Library })?.Dispose();
        }
        catch (Exception e) when (e is PackException or IOException or UnauthorizedAccessException or JsonException) { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // --fivem, --library, --settings, --gta, --lang and --updates point the app at a copy, for testing.
        string? Arg(string n) { var i = Array.IndexOf(e.Args, n); return i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null; }
        var test = Arg("--fivem") is not null;
        try
        {
            var saved = test ? new Config(Arg("--fivem")!, Arg("--library")!, Arg("--gta"), Arg("--lang")) : Read(Roaming);
            Use(saved?.Language ?? OfWindows);
            if (!test)
            {
                _mutex = new Mutex(true, "PackSwitch-single-instance", out var first);
                if (!first) { MessageBox.Show(T("PackSwitch is already open."), "PackSwitch"); Shutdown(); return; }
            }
            if ((saved ?? Setup()) is not { } config) { Shutdown(); return; }
            void Save(Config changed)
            {
                config = changed;
                if (test) return;
                Directory.CreateDirectory(Path.GetDirectoryName(ConfigFile)!);
                Files.ReplaceText(ConfigFile, JsonSerializer.Serialize(config));
            }
            var settings = test ? Arg("--settings") : Path.Combine(Roaming, "CitizenFX", "gta5_settings.xml");
            // A test copy never touches the real GTA V.
            var gta = test ? config.Gta : Gta.Find(config.FiveM) ?? (Gta.IsGame(config.Gta) ? config.Gta : null);
            var engine = new Engine(config.FiveM, config.Library, settings, gta: gta);
            // Only once the engine accepts it: a wrong folder would come back at every start.
            Save(config);
            var updates = test && Arg("--updates") is null ? null : new Updates(Arg("--updates"), e.Args, _updated);
            DispatcherUnhandledException += (_, x) =>
            {
                new Report(Path.Combine(config.Library, "_errors.log")).Note(x.Exception);
                x.Handled = true;
                MessageBox.Show(T("Something went wrong") + "\n\n" + x.Exception.Message, "PackSwitch", MessageBoxButton.OK, MessageBoxImage.Error);
            };
            Open(null);

            void Open(MainWindow? before)
            {
                var window = new MainWindow(engine, before is null ? Arg("--import") : null, updates, before is not null, before?.GuideStep ?? (saved is null || e.Args.Contains("--guide") ? 0 : -1)) { ClosedNotices = before?.ClosedNotices ?? [.. config.Closed ?? []] };
                window.NoticeClosed += key => Save(config with { Closed = [.. (config.Closed ?? []).Append(key).Distinct()] });
                window.GtaChosen += dir => Save(config with { Gta = dir });
                // Every text is read when the window is built, so a new language means a new window at the same place.
                window.LanguageChosen += code => { Use(code); Save(config with { Language = code }); Open(window); };
                if (before is not null)
                {
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    (window.Left, window.Top, window.Width, window.Height) = (before.RestoreBounds.Left, before.RestoreBounds.Top, before.RestoreBounds.Width, before.RestoreBounds.Height);
                    window.WindowState = before.WindowState;
                }
                if (e.Args.Contains("--offscreen"))
                {
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    window.Left = -20000; window.ShowActivated = false; window.ShowInTaskbar = false;
                }
                window.Show();
                before?.Close();
            }
        }
        catch (Exception ex) when (ex is PackException or IOException or UnauthorizedAccessException or JsonException)
        {
            MessageBox.Show(ex.Message, "PackSwitch", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    /// <summary>Settings of the last run, also those made when the app was called Pack FiveM. Null when they are missing, damaged or lead nowhere.</summary>
    static Config? Read(string roaming)
    {
        foreach (var file in new[] { "PackSwitch", "PackFiveM" }.Select(d => Path.Combine(roaming, d, "config.json")).Where(File.Exists))
            try
            {
                if (JsonSerializer.Deserialize<Config>(File.ReadAllText(file)) is { FiveM: not null, Library: not null } c && Directory.Exists(Path.Combine(c.FiveM, "citizen"))) return c;
            }
            catch (JsonException) { }
        return null;
    }

    /// <summary>What most people have: FiveM where its installer puts it.</summary>
    static Config? Usual() => Engine.FindFiveM(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiveM")) is { } app ? For(app) : null;

    static Config For(string app)
    {
        // Next to FiveM's drive: packs are moved, not copied.
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var root = Path.GetPathRoot(app)!;
        if (string.Equals(Path.GetPathRoot(home), root, StringComparison.OrdinalIgnoreCase)) root = home;
        var former = Path.Combine(root, "Mes Packs FiveM");
        return new Config(app, Directory.Exists(former) ? former : Path.Combine(root, "FiveM Packs"));
    }

    static Config? Setup()
    {
        if (Usual() is { } usual) return usual;
        MessageBox.Show(T("FiveM is not in its usual place. Choose its FiveM.app folder, also shown as “FiveM Application Data”.\n\nPackSwitch works with FiveM for GTA V Legacy. FiveM for GTA V Enhanced does not accept graphics mods yet."), "PackSwitch");
        while (true)
        {
            var pick = new OpenFolderDialog { Title = T("Choose the FiveM.app folder") };
            if (pick.ShowDialog() != true) return null;
            if (Engine.FindFiveM(pick.FolderName) is { } app) return For(app);
            MessageBox.Show(T("This is not a valid FiveM.app folder."), "PackSwitch");
        }
    }
}
