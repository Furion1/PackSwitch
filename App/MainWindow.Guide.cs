using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using PackSwitch.Core;

namespace PackSwitch;

/// <summary>First-start guide, state of the installed pack, help and problem report.</summary>
public partial class MainWindow
{
    // ---- guide

    /// <summary>Step on screen, -1 when the guide is closed.</summary>
    public int GuideStep { get; private set; } = -1;

    void ShowGuide(int step)
    {
        var first = GuideStep < 0;
        GuideStep = step;
        Guide.Visibility = Visibility.Visible;
        Body.IsEnabled = false;
        Body.Visibility = Visibility.Hidden;
        var naming = step == 1 && _unsaved;
        (GuideTitle.Text, GuideText.Text) = step switch
        {
            0 => (T("Welcome to PackSwitch"), T("FiveM was found on this PC. From now on you change graphics packs in one click, without moving files yourself.")),
            1 when naming => (T("Your current pack is safe"), T("FiveM already contains a pack. Give it a name: it stays installed, and you can come back to it whenever you want.")),
            1 => (T("Every pack has its place"), T("When you change packs, the old one is stored under its name. You can go back to it in one click.")),
            _ => (T("Drop your packs here"), T("Drop a .zip, .rar, .7z or folder anywhere in this window. PackSwitch sorts the files by itself, and nothing is installed until you agree.")),
        };
        GuideName.Visibility = naming ? Visibility.Visible : Visibility.Collapsed;
        if (naming && GuideName.Text.Length == 0) GuideName.Text = T("My current pack");
        GuideError.Text = "";
        GuideError.Visibility = Visibility.Collapsed;
        GuideSkip.Content = naming ? T("Later") : T("Skip");
        GuideSkip.Visibility = step == 2 ? Visibility.Collapsed : Visibility.Visible;
        GuideNext.Content = step == 2 ? T("Start") : T("Next");
        for (var i = 0; i < 3; i++)
        {
            var dot = (Border)GuideSteps.Children[i];
            dot.Opacity = i == step ? 1 : 0.28;
            if (Motion) dot.BeginAnimation(WidthProperty, Anim(dot.Width, i == step ? 26 : 8, 320)); else dot.Width = i == step ? 26 : 8;
        }
        (GuidePicture.From, GuidePicture.To) = (first ? 0 : GuidePicture.To, step + 1);
        if (Motion)
        {
            GuidePicture.BeginAnimation(Morph.ProgressProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(1100)));
            GuidePicture.BeginAnimation(Morph.PhaseProperty, Loop(0, 1, step switch { 0 => 9, 1 => 4.2, _ => 1.5 }));
            GuideWords.BeginAnimation(OpacityProperty, Anim(0, 1, 420, 160));
            GuideWords.RenderTransform.BeginAnimation(TranslateTransform.YProperty, Anim(18, 0, 520, 160));
        }
        else { GuidePicture.Progress = 1; GuidePicture.Phase = 0.2; }
        if (naming) { GuideName.Focus(); GuideName.SelectAll(); } else GuideNext.Focus();
        GuideNext.IsDefault = true;
        (GuideSkip.IsCancel, GuideNext.IsCancel) = (step < 2, step == 2);
    }

    async void OnGuideNext(object s, RoutedEventArgs e)
    {
        if (_busy) return;
        if (GuideName.IsVisible)
        {
            _busy = true;
            try
            {
                var name = _engine.CheckNewName(GuideName.Text);
                GuideNext.IsEnabled = false;
                await Task.Run(() => _engine.SaveCurrentAs(name));
                await Refresh();
            }
            catch (Exception x) when (x is PackException or IOException or UnauthorizedAccessException)
            {
                Errors.Note(x);
                GuideError.Text = x.Message;
                GuideError.Visibility = Visibility.Visible;
                return;
            }
            finally { _busy = false; GuideNext.IsEnabled = true; }
        }
        if (GuideStep == 2) CloseGuide(); else ShowGuide(GuideStep + 1);
    }

    void OnGuideSkip(object s, RoutedEventArgs e)
    {
        if (_busy) return;
        if (GuideName.IsVisible) ShowGuide(2); else CloseGuide();
    }

    void CloseGuide()
    {
        if (GuideStep < 0) return;
        GuideStep = -1;
        GuideNext.IsDefault = GuideNext.IsCancel = GuideSkip.IsCancel = false;
        Body.IsEnabled = true;
        Body.Visibility = Visibility.Visible;
        void Gone() { Guide.Visibility = Visibility.Collapsed; Guide.BeginAnimation(OpacityProperty, null); GuidePicture.BeginAnimation(Morph.PhaseProperty, null); }
        if (!Motion) { Gone(); return; }
        var center = GuidePicture.TransformToVisual(Pixels).Transform(new Point(GuidePicture.ActualWidth / 2, GuidePicture.ActualHeight / 2));
        var fade = Anim(1, 0, 320);
        fade.Completed += (_, _) => { if (GuideStep < 0) Gone(); };
        Guide.BeginAnimation(OpacityProperty, fade);
        Pixels.Wave(center);
    }

    // ---- does the pack work?

    Health? _health;
    bool _wasRunning;

    void ShowHealthIcon()
    {
        HeroHealth.Visibility = _health is null ? Visibility.Collapsed : Visibility.Visible;
        if (_health is null) return;
        HeroHealth.Tag = _health.State switch { HealthState.Good => "\uE73E", HealthState.Bad => "\uE7BA", _ => "\uE9CE" };
        HeroHealth.Content = _health.State switch { HealthState.Good => T("No problem"), HealthState.Bad => Many(_health.Issues.Count, "problem"), _ => T("Not checked") };
        var text = HealthTitle(_health);
        HeroHealth.ToolTip = text;
        AutomationProperties.SetName(HeroHealth, text);
    }

    static string HealthTitle(Health h) => h.State switch
    {
        HealthState.Good => T("FiveM reported no problem with this pack"),
        HealthState.Bad => T($"Not working in this pack: {Many(h.Issues.Count, "file")}"),
        _ => h.NoModsThere ? T("The last server does not accept mods") : T("Not checked yet"),
    };

    async void OnHealth(object s, RoutedEventArgs e) => await Do(ShowHealth);

    async Task ShowHealth()
    {
        if (await Task.Run(_engine.CheckHealth) is not { } h) return;
        var lines = new List<string>();
        if (h.Played is { } t) lines.Add(T($"Last game with this pack: {t.ToString("g", Culture)}"));
        if (h.Loaded.Count > 0) lines.Add(T("Loaded: ") + string.Join(", ", h.Loaded.Select(Known)));
        var notes = h.Issues.Take(12).Select(i => Note("\uE7BA", "Warn", i.File + "\n" + i.Why)).ToList();
        if (h.Issues.Count > 12) notes.Add(Note("\uE712", "Dim", T($"... and {h.Issues.Count - 12} more").Trim()));
        if (h.NoModsThere) lines.Add(T("That server is in “pure mode”: FiveM skips the mods folder and the .asi plugins there. This does not come from your pack."));
        else if (h.State == HealthState.Unknown) lines.Add(T("Start FiveM once with this pack and enter a server. PackSwitch then reads FiveM's log and shows here what did not load."));
        else notes.Add(Note("\uE946", "Dim", T("FiveM only reports what it refuses. If a mod is not listed but you do not see it in game, another mod may replace the same thing.")));
        var blocked = _engine.InstalledReShade == ReShadeState.Blocked;
        var (choice, _) = await Ask(HealthTitle(h), string.Join("\n\n", lines), null, blocked ? ["OK", T("Unblock")] : ["OK"], options: [.. notes]);
        if (h.Played is { } p) await Task.Run(() => _engine.MarkSeen(p));
        if (choice == T("Unblock")) await UnblockReShade();
    }

    string Known(string dll)
    {
        try
        {
            var name = FileVersionInfo.GetVersionInfo(Path.Combine(_engine.FiveM, "plugins", dll)).ProductName;
            return name is "ReShade" ? $"ReShade ({dll})" : name is "ENBSeries" ? $"ENB ({dll})" : dll;
        }
        catch (IOException) { return dll; }
    }

    // ---- help

    void OnHelp(object s, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("\uE736", T("Show the guide"), () => { ShowGuide(0); return Task.CompletedTask; }));
        menu.Items.Add(Item("\uE939", T("Report a problem"), ReportProblem));
        menu.Items.Add(new MenuItem { Header = T($"Version {Updates.Current}"), IsEnabled = false });
        OpenMenu((UIElement)s, menu);
    }

    /// <summary>Errors of this app, next to the packs.</summary>
    public Report Errors { get; }

    async Task ReportProblem()
    {
        var text = await Task.Run(() => Errors.Write(_engine, Updates.Current));
        var (choice, _) = await Ask(T("Report a problem"), T("Nothing is sent by itself. Read this text, copy it, then send it to whoever gave you PackSwitch and say what happened.") + "\n\n" + text, null, Cancel, T("Copy"));
        if (choice != T("Copy")) return;
        try { Clipboard.SetDataObject(text, true); }
        catch (ExternalException) { throw new PackException(T("Another program is using the clipboard. Try again.")); }
        ShowToast(T("Copied. You can now paste it in a message."));
    }

    // ---- menus stay inside the window

    /// <summary>Opens the menu under an element, or at a point of it, moved as needed to stay inside the window.</summary>
    void OpenMenu(UIElement target, ContextMenu menu, Point? at = null)
    {
        const double margin = 10;
        menu.MaxHeight = Shell.ActualHeight - 2 * margin;
        menu.Measure(new Size(double.PositiveInfinity, menu.MaxHeight));
        var size = menu.DesiredSize;
        var spot = target.TranslatePoint(at ?? new Point(0, target.RenderSize.Height + 6), Shell);
        // No room below: above the button.
        if (at is null && spot.Y + size.Height > Shell.ActualHeight - margin && target.TranslatePoint(new Point(), Shell).Y - 6 - size.Height is var above && above >= margin) spot.Y = above;
        menu.PlacementTarget = Shell;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Relative;
        menu.HorizontalOffset = Math.Max(margin, Math.Min(spot.X, Shell.ActualWidth - margin - size.Width)) + (SystemParameters.MenuDropAlignment ? size.Width : 0);
        menu.VerticalOffset = Math.Max(margin, Math.Min(spot.Y, Shell.ActualHeight - margin - size.Height));
        menu.IsOpen = true;
    }
}
