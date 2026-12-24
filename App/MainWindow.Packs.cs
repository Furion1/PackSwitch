using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using PackSwitch.Core;

namespace PackSwitch;

/// <summary>What can be done with a pack: switch, parts, menu, share, picture.</summary>
public partial class MainWindow
{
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

    async void OnFavorite(object s, RoutedEventArgs e) { var n = ((PackRow)((FrameworkElement)s).DataContext).Name; await Do(() => Work(T("Saving"), _ => _engine.SetFavorite(n, false))); }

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
        menu.Items.Add(Item(row.Favorite ? "\uE735" : "\uE734", row.Favorite ? T("Remove from favorites") : T("Add to favorites"), () => Work(T("Saving"), _ => _engine.SetFavorite(n, !row.Favorite))));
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

    /// <summary>Which picture to use. The tests answer in place of the Windows dialog.</summary>
    public Func<string?> AskPicture { get; set; } = () =>
    {
        var d = new OpenFileDialog { Title = T("Choose a picture"), Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.webp" };
        return d.ShowDialog() == true ? d.FileName : null;
    };

    async Task PickCover(string pack) { if (AskPicture() is { } f) await SetCover(pack, f); }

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
}
