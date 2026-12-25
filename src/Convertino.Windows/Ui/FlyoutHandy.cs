using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Convertino.Services;

namespace Convertino.Ui;

/// <summary>The panel's cards for the shelf and the phone, your own petals, plugins, and the downloaded AI models.</summary>
public sealed partial class Flyout
{
    // ---------- shelf, phone, undo ----------

    string? _undoSaid;
    bool _undoBad;

    UIElement FilesCard()
    {
        var body = new StackPanel();
        body.Children.Add(FooterButton(Ui.Icons.Glyph("shelf") ?? "", L.T("Open the shelf") + (Shelf.Count > 0 ? $" ({Shelf.Count})" : ""), () => { HideAnimated(); ShelfWindow.Open(); }));
        body.Children.Add(FooterButton(Ui.Icons.Glyph("phone") ?? "", L.T("Receive from a phone…"), () => { HideAnimated(); HandyHost.Receive(); }));
        if (HandyText.Undo() is { } undo)
            body.Children.Add(FooterButton("\uE7A7", undo, async () => { (_undoSaid, _undoBad) = await Task.Run(HandyText.DoUndo); Build(); }));
        if (_undoSaid != null) body.Children.Add(Note(_undoBad ? GlyphWarn : "\uE73E", _undoSaid, _undoBad ? T.Danger : T.SubText));
        return Card(body, new Thickness(0));
    }

    /// <summary>A card's first row: what it is, what's in it, and a chevron. A click folds the card open or shut.</summary>
    UIElement FoldHead(string icon, string title, string sub, bool open, Action toggle)
    {
        var chevron = new TextBlock { Text = open ? GlyphUp : GlyphDown, FontFamily = Icons, FontSize = 11, Foreground = B(T.SubText), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 2, 0) };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontFamily = TextF, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Foreground = B(T.Text), TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock { Text = sub, FontFamily = TextF, FontSize = 11, Foreground = B(T.SubText), TextWrapping = TextWrapping.Wrap });
        var head = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, 4, 0, 4) };
        DockPanel.SetDock(chevron, Dock.Right);
        head.Children.Add(chevron);
        head.Children.Add(Beside(IconBox(icon, accent: true), text));
        head.MouseLeftButtonUp += (_, e) => { toggle(); Build(); e.Handled = true; };
        return head;
    }

    // ---------- own petals ----------

    bool _petalsOpen;
    Kind _petalKind = Kind.Image;
    string? _petal;      // the one whose buttons are showing
    string? _petalSaid;

    UIElement PetalsCard()
    {
        var body = new StackPanel();
        var kinds = Layouts.EditorKinds();
        static string Cap(string s) => char.ToUpper(s[0], L.Culture) + s[1..];
        var changed = kinds.Where(k => Layouts.Changed(k.Kind)).Select(k => k.Name).ToList();
        body.Children.Add(FoldHead("grid", L.T("Order, hide, favourites"), changed.Count == 0 ? L.T("as they come") : L.T("changed: {0}", string.Join(", ", changed)), _petalsOpen, () => { _petalsOpen = !_petalsOpen; _petal = null; }));
        if (!_petalsOpen) return Card(body, new Thickness(0));

        var pick = new WrapPanel { Margin = new Thickness(-2, 2, -2, 2) };
        foreach (var (kind, name) in kinds) pick.Children.Add(Pill(Cap(name), kind == _petalKind, () => { _petalKind = kind; _petal = _petalSaid = null; Build(); }));
        body.Children.Add(pick);
        body.Children.Add(Caption(L.T("Click a petal to move, hide or star it. Favourites come first in the flower."), new Thickness(2, 4, 0, 2)));

        foreach (var ring in Layouts.Items(_petalKind).GroupBy(i => i.Favourite ? "Favourites" : i.Ring))
        {
            body.Children.Add(Caption(L.T(ring.Key), new Thickness(2, 6, 0, 0)));
            var chips = new WrapPanel { Margin = new Thickness(-2, 0, -2, 0) };
            foreach (var i in ring)
            {
                var chip = Pill((i.Favourite ? "★ " : "") + i.Petal.Label, i.Petal.Id == _petal, () => { _petal = _petal == i.Petal.Id ? null : i.Petal.Id; _petalSaid = null; Build(); });
                chip.ToolTip = i.Petal.Verb;
                if (i.Hidden) { chip.Opacity = .45; ((TextBlock)chip.Child).TextDecorations = TextDecorations.Strikethrough; }
                chips.Children.Add(chip);
            }
            body.Children.Add(chips);
            if (ring.FirstOrDefault(i => i.Petal.Id == _petal) is not { } me) continue;
            var id = me.Petal.Id;
            var does = new WrapPanel { Margin = new Thickness(-8, 0, 0, 2) };
            void Do(string glyph, string text, Action act, string? tip = null)
            {
                var b = (FrameworkElement)FooterButton(glyph, text, () => { _petalSaid = null; act(); Build(); });
                b.ToolTip = tip;
                does.Children.Add(b);
            }
            Do("\uE76B", "", () => Layouts.Move(_petalKind, id, -1), L.T("Earlier"));
            Do("\uE76C", "", () => Layouts.Move(_petalKind, id, +1), L.T("Later"));
            Do(me.Favourite ? "\uE735" : "\uE734", me.Favourite ? L.T("Not a favourite") : L.T("Favourite"), () => Layouts.SetFavourite(_petalKind, id, !me.Favourite));
            Do(me.Hidden ? "\uE7B3" : "\uED1A", me.Hidden ? L.T("Show") : L.T("Hide"), () => { if (!Layouts.SetHidden(_petalKind, id, !me.Hidden)) _petalSaid = L.T("It's the last petal showing: the flower can't be empty"); });
            body.Children.Add(does);
            if (_petalSaid != null) body.Children.Add(Note(GlyphWarn, _petalSaid, T.Danger));
        }
        if (Layouts.Changed(_petalKind)) body.Children.Add(FooterButton("\uE7A7", L.T("Back to the usual order"), () => { Layouts.Reset(_petalKind); _petal = null; Build(); }));
        return Card(body, new Thickness(0));
    }

    // ---------- plugins ----------

    bool _pluginsOpen;
    Plugins.Staged? _staged; // the card is asking about this one
    string? _pluginSaid;

    UIElement PluginsCard()
    {
        var body = new StackPanel();
        var all = Plugins.All();
        body.Children.Add(FoldHead("plugin", all.Count == 0 ? L.T("Petals made by others") : L.N(all.Count, "{0} plugin", "{0} plugins"),
            all.Count == 0 ? PluginCatalogue.Offered ? L.T("from the catalogue, a .zip or a folder") : L.T("from a .zip or a folder") : string.Join(" · ", all.Select(p => p.Manifest?.Name ?? p.Id)), _pluginsOpen, () => { _pluginsOpen = !_pluginsOpen; Unstage(); }));
        if (!_pluginsOpen) return Card(body, new Thickness(0));

        if (_staged is { } s) { body.Children.Add(s == _accepting ? Caption(L.T("One moment…"), new Thickness(2, 6, 0, 6)) : Consent(s)); return Card(body, new Thickness(0)); }
        if (Desk.Open) { body.Children.Add(Catalogue()); return Card(body, new Thickness(0)); }
        if (Desk.Said is { } said) body.Children.Add(Note(GlyphWarn, said, T.Danger));
        foreach (var p in all) body.Children.Add(PluginRow(p));
        if (_pluginSaid != null) body.Children.Add(Note(GlyphWarn, _pluginSaid, T.Danger));
        var buttons = new WrapPanel { Margin = new Thickness(-8, 2, 0, 0) };
        if (PluginCatalogue.Offered) buttons.Children.Add(FooterButton(Ui.Icons.Glyph("search") ?? "", L.T("Browse plugins…"), Desk.Show));
        buttons.Children.Add(FooterButton(GlyphAdd, L.T("Add a .zip…"), () => PickPlugin(folder: false)));
        buttons.Children.Add(FooterButton(Ui.Icons.Glyph("folder") ?? "", L.T("Add a folder…"), () => PickPlugin(folder: true)));
        body.Children.Add(buttons);
        return Card(body, new Thickness(0));
    }

    Plugins.Staged? _accepting; // the user said yes, and it's on its way in: its folder isn't ours to delete then

    void Unstage() { if (_staged != _accepting) _staged?.Dispose(); _staged = null; _pluginSaid = null; Desk.Said = null; }

    UIElement PluginRow(Plugins.Installed p)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = p.Manifest is { } m ? $"{m.Name} {m.Version}" : p.Id, FontFamily = TextF, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Foreground = B(T.Text), TextTrimming = TextTrimming.CharacterEllipsis });
        bool bad = p.State is Plugins.State.Changed or Plugins.State.Broken;
        text.Children.Add(new TextBlock
        {
            Text = p.State switch
            {
                Plugins.State.Changed => L.T("Its files have changed: off until you look at it again"),
                Plugins.State.Broken => p.Problem ?? "",
                _ => string.Join(", ", p.Manifest!.Petals.Select(x => x.Name).Distinct()) + (p.State == Plugins.State.Off ? " · " + L.T("off") : ""),
            },
            FontFamily = TextF, FontSize = 11, Foreground = B(bad ? T.Danger : T.SubText), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0),
        });
        if (p.State == Plugins.State.Changed)
        {
            var look = Pill(L.T("Look at it"), false, () => { try { _staged = Plugins.Review(p.Id); } catch (Exception ex) { _pluginSaid = L.Saved(ex.Message); } Build(); });
            look.HorizontalAlignment = HorizontalAlignment.Left;
            text.Children.Add(look);
        }
        else if (p.State != Plugins.State.Broken && Desk.Busy != p.Id)
        {
            var on = Pill(p.State == Plugins.State.On ? L.T("Turn off") : L.T("Turn on"), false, () => Desk.Do(p.Id, () => Plugins.Enable(p.Id, p.State != Plugins.State.On)));
            on.HorizontalAlignment = HorizontalAlignment.Left;
            on.Margin = new Thickness(0, 4, 0, 0);
            text.Children.Add(on);
        }
        if (Desk.Busy == p.Id) text.Children.Add(Caption(L.T("One moment…"), new Thickness(0, 4, 0, 0)));
        else CatalogueNews(p, text);
        return Removable(Beside(IconBox(p.Manifest?.Petals.FirstOrDefault()?.Icon is { } i && Ui.Icons.Glyph(i) != null ? i : "plugin"), text), L.T("Remove the plugin"), () => { Desk.Do(p.Id, () => Plugins.Remove(p.Id)); return true; });
    }

    /// <summary>The question before somebody else's program may run: who made it, what exactly it runs, what that means.</summary>
    UIElement Consent(Plugins.Staged s)
    {
        var m = s.Manifest;
        var sp = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
        TextBlock Line(string text, double size, bool strong = false, bool dim = false) => new()
        {
            Text = text, FontFamily = TextF, FontSize = size, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, Foreground = B(dim ? T.SubText : T.Text), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 2, 0, 0),
        };
        sp.Children.Add(Line($"{m.Name} {m.Version}", 13.5, strong: true));
        sp.Children.Add(Line(L.T("by {0}, as it says itself · licence {1}", m.Author, m.Licence), 11, dim: true));
        if (m.Description is { Length: > 0 } d) sp.Children.Add(Line(d, 12));
        if (s.Replaces is { } old) sp.Children.Add(Line(L.T("replaces version {0}", old), 11, dim: true));
        if (PluginCatalogue.TestNote is { } test) sp.Children.Add(Note(GlyphWarn, test, T.Danger));
        if (s.Origin is { } origin) sp.Children.Add(Line(origin, 11.5));
        if (s.Requires is { } needs) { if (s.Lacks) sp.Children.Add(Note(GlyphWarn, needs, T.Danger)); else sp.Children.Add(Line(needs, 11.5)); }
        if (m.Online is { } net) sp.Children.Add(Note(GlyphWarn, net, T.Danger));
        sp.Children.Add(Note(GlyphWarn, s.Warning, T.Danger));
        if (s.Difference is { } diff) sp.Children.Add(Line(diff, 11.5));
        sp.Children.Add(Caption(L.T("What it runs:"), new Thickness(2, 8, 0, 0)));
        int at = 0;
        foreach (var (petal, what, command) in s.Commands)
        {
            var change = s.Change(at++);
            sp.Children.Add(Line($"{petal} · {L.T("for {0}", what)}", 11.5, strong: true));
            if (change != null) sp.Children.Add(Note(GlyphWarn, change, T.Danger));
            sp.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(7), Background = B(A(T.SubText, .1)), Padding = new Thickness(8, 5, 8, 6), Margin = new Thickness(0, 3, 0, 3),
                Child = new TextBlock { Text = command, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 10.5, Foreground = B(T.Text), TextWrapping = TextWrapping.Wrap },
            });
        }
        if (s.Gone is { } gone) sp.Children.Add(Line(gone, 11.5));
        sp.Children.Add(Caption(L.N(s.FileCount, "{0} file in it. If it changes later, Convertino asks again.", "{0} files in it. If one changes later, Convertino asks again."), new Thickness(2, 4, 0, 0)));
        if (_pluginSaid != null) sp.Children.Add(Note(GlyphWarn, _pluginSaid, T.Danger));
        var buttons = new WrapPanel { Margin = new Thickness(-2, 8, 0, 0) };
        // "No" is the one that stands out
        void No() { Unstage(); Build(); }
        void Yes()
        {
            if (Desk.Busy != null) return;
            _accepting = s;
            Desk.Do(m.Id, () => s.Accept(), () =>
            {
                _accepting = null;
                if (_staged == s) Unstage(); else s.Dispose();
            });
        }
        var no = Keyed(Pill(L.T("Don't add it"), true, No), No);
        var yes = Keyed(Pill(L.T("I trust it, allow"), false, Yes), Yes);
        // the keyboard starts at the name: Tab goes on to "No", and a small panel shows the card from its top, not its buttons
        var top = (FrameworkElement)sp.Children[0];
        top.Focusable = true;
        top.FocusVisualStyle = null;
        top.Loaded += (_, _) => top.Focus();
        no.Padding = yes.Padding = new Thickness(12, 5, 12, 6);
        buttons.Children.Add(no);
        buttons.Children.Add(yes);
        sp.Children.Add(buttons);
        return sp;
    }

    async void PickPlugin(bool folder)
    {
        HideAnimated();
        string? path = null;
        try
        {
            if (folder)
            {
                using var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = L.T("The plugin's folder, with plugin.json in it"), UseDescriptionForTitle = true };
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) path = dlg.SelectedPath;
            }
            else
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Title = L.T("Add a plugin"), Filter = "ZIP (*.zip)|*.zip" };
                if (dlg.ShowDialog() == true) path = dlg.FileName;
            }
        }
        catch (Exception ex) { Log.Error("plugin picker", ex); }
        if (path != null)
        {
            Unstage();
            try { _staged = await Task.Run(() => Plugins.Stage(path)); }
            catch (Exception ex) { Log.Error("plugin", ex); _pluginSaid = Jobs.Friendly(ex); }
        }
        _hiddenAt = DateTime.MinValue;
        Dispatcher.BeginInvoke(() => { if (!IsVisible || _hiding) { _hideTimer.Stop(); FinishHide(); Toggle(); } }, System.Windows.Threading.DispatcherPriority.Background);
    }

    // ---------- AI models ----------

    /// <summary>Under the "AI petals" switch: what has been downloaded, how big it is, and a ✕ that deletes it.</summary>
    IEnumerable<UIElement> ModelRows()
    {
        foreach (var m in Models.All.Where(m => m.Installed))
        {
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = L.T(m.For), FontFamily = TextF, FontSize = 12, Foreground = B(T.Text) });
            text.Children.Add(new TextBlock { Text = $"{m.Name} · {Paths.HumanSize(Paths.SizeOf(m.Path))}", FontFamily = TextF, FontSize = 11, Foreground = B(T.SubText), TextWrapping = TextWrapping.Wrap });
            var row = (FrameworkElement)Removable(text, L.T("Delete the model (it can be downloaded again)"), () => { Models.Remove(m); return true; });
            row.Margin = new Thickness(12, 0, 0, 4);
            yield return row;
        }
    }

    /// <summary>Dev: which card a snapshot unfolds.</summary>
    void DevOpen(string? card, string? plugin)
    {
        if (card == "petals") { _petalsOpen = true; _petal = "to-webp"; }
        if (card != "plugins") return;
        _pluginsOpen = true;
        if (plugin?.StartsWith("catalogue") == true) Desk.Pretend(plugin);
        else if (plugin != null) _staged = Plugins.Stage(plugin);
    }
}
