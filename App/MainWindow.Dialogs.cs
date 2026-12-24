using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using PackSwitch.Core;

namespace PackSwitch;

/// <summary>Questions, progress and messages inside the window.</summary>
public partial class MainWindow
{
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
        // The cards stop above the message instead of running under it.
        Scroller.Margin = new Thickness(0, 0, 4, 90);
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

    void HideToast() { _toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; Scroller.Margin = new Thickness(0, 0, 4, 0); }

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

    /// <summary>One point inside a dialog: an icon, a title, what it means and the files concerned. The title is the first line of a text that has several.</summary>
    Border Note(string icon, string brush, string text, string files = "")
    {
        var parts = text.Split('\n', 2);
        var words = new StackPanel();
        words.Children.Add(new TextBlock { Text = parts[0], TextWrapping = TextWrapping.Wrap, FontWeight = parts.Length > 1 ? FontWeights.SemiBold : FontWeights.Medium });
        foreach (var more in parts.Skip(1).Append(files).Where(x => x.Length > 0))
            words.Children.Add(new TextBlock { Text = more, FontSize = 14, Foreground = (Brush)FindResource("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        var sign = new TextBlock { Style = (Style)FindResource("Icon"), Text = icon, FontSize = 17, Foreground = (Brush)FindResource(brush), Width = 24, Margin = new Thickness(0, 1, 14, 0), VerticalAlignment = VerticalAlignment.Top, TextAlignment = TextAlignment.Center };
        return new Border { Background = (Brush)FindResource("Raised"), CornerRadius = new CornerRadius(20), Padding = new Thickness(16, 13, 18, 14), Margin = new Thickness(0, 10, 4, 0), Child = new DockPanel { Children = { sign, words } } };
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
            // Whatever cannot be read, the window must keep answering.
            try { await Refresh(); }
            catch (Exception e) { Errors.Note(e); PowerText.Text = e.Message; }
            finally { _busy = false; }
        }
    }

    /// <summary>Asks until the name is usable. Null when cancelled.</summary>
    /// <param name="picture">Lets the user choose a picture on the way, and answers with a line that says which.</param>
    async Task<string?> AskName(string title, string text, string suggestion, Func<string?>? picture = null)
    {
        string? error = null;
        while (true)
        {
            var (button, name) = await Ask(title, text, suggestion, picture is null ? [Cancel, "OK"] : [Cancel, T("Choose a picture"), "OK"], error);
            if (button == Cancel) return null;
            if (button != "OK") { text = picture!() ?? text; suggestion = name; error = null; continue; }
            try { return _engine.CheckNewName(name); }
            catch (PackException e) { error = e.Message; suggestion = name; }
        }
    }

}
