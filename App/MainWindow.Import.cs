using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using PackSwitch.Core;

namespace PackSwitch;

/// <summary>From a dropped file to a stored pack.</summary>
public partial class MainWindow
{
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
            bool? newSound = sound is null ? null : withSound, newSolo = solo is null ? null : withSolo;
            List<string> replaced = [];
            await Work(T("Comparing"), _ => replaced = _engine.Replaced(p, target, newSound, newSolo));
            var keep = false;
            if (replaced.Count > 0)
            {
                var (ok, _) = await Ask(T($"Replace {Many(replaced.Count, "file")} in {target}?"), T("This pack already has these files in another version. If you replace them, the old ones are lost. “Keep mine” only adds what is missing.\n\n") + Short(replaced), null, Cancel, T("Keep mine"), T("Replace"));
                if (ok == Cancel) return;
                keep = ok == T("Keep mine");
            }
            List<string> warnings = [];
            await Work(T($"Adding to {target}"), _ => warnings = _engine.AddTo(p, target, keep, newSound, newSolo));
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
}
