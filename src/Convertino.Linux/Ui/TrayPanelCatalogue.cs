using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Convertino.Ui;

/// <summary>The plugin catalogue inside the panel's Plugins card. It ends at that card: nothing is installed from here.</summary>
public sealed partial class TrayPanel
{
    PluginDesk? _desk;
    PluginDesk Desk
    {
        get
        {
            if (_desk != null) return _desk;
            _desk = new(() => { if (IsVisible) Rebuild(); }, s => { Unstage(); _staged = s; _pluginsOpen = true; if (IsVisible) Rebuild(); });
            if (DevCard?.StartsWith("catalogue") == true) _desk.Pretend(DevCard);
            return _desk;
        }
    }

    Control Catalogue()
    {
        var sp = new StackPanel { Margin = new Thickness(0, 2, 0, 4) };
        var top = new WrapPanel { Margin = new Thickness(-8, 0, 0, 0) };
        top.Children.Add(FooterButton("undo", L.T("Back to your plugins"), Desk.Close));
        if (PluginCatalogue.Allowed && !Desk.Asking) top.Children.Add(FooterButton("update", L.T("Refresh"), Desk.Refresh));
        sp.Children.Add(top);
        if (PluginCatalogue.TestNote is { } test) sp.Children.Add(Note("alert", test, T.Danger));
        if (!PluginCatalogue.Allowed)
        {
            sp.Children.Add(Caption(PluginCatalogue.AskText, new Thickness(2, 6, 0, 6)));
            if (Desk.Said is { } wrong) sp.Children.Add(Note("alert", wrong, T.Danger));
            var yes = Keyed(Pill(L.T("Get the list from GitHub"), true, Desk.Agree), Desk.Agree);
            var no = Keyed(Pill(L.T("Not now"), false, Desk.Close), Desk.Close);
            no.Padding = yes.Padding = new Thickness(12, 5, 12, 6);
            sp.Children.Add(new WrapPanel { Margin = new Thickness(-2, 2, 0, 0), Children = { yes, no } });
            return sp;
        }
        sp.Children.Add(Caption(PluginCatalogue.AboutText, new Thickness(2, 4, 0, 0)));
        if (Desk.Said != null) sp.Children.Add(Note("alert", Desk.Said, T.Danger));
        var list = Desk.List;
        if (Desk.Asking) sp.Children.Add(Caption(L.T("Asking GitHub…"), new Thickness(2, 8, 0, 4)));
        else if (list?.Problem is { } problem)
        {
            sp.Children.Add(Note("alert", L.Saved(problem), T.Danger));
            if (list.Plugins.Count > 0) sp.Children.Add(Caption(L.T("This is the list from {0}.", list.Fetched.ToLocalTime().ToString("g", L.Culture)), new Thickness(2, 2, 0, 2)));
            var again = Keyed(Pill(L.T("Try again"), false, Desk.Refresh), Desk.Refresh);
            again.HorizontalAlignment = HorizontalAlignment.Left;
            sp.Children.Add(again);
        }
        if (list is not { Plugins.Count: > 0 }) return sp;
        var box = Field(Desk.Words, L.T("Search plugins"));
        box.Margin = new Thickness(0, 8, 0, 4);
        sp.Children.Add(box);
        var rows = new StackPanel();
        void Fill()
        {
            rows.Children.Clear();
            var found = PluginCatalogue.Search(list.Plugins, Desk.Words);
            var installed = Plugins.All();
            foreach (var p in found.Take(PluginDesk.Most)) rows.Children.Add(CatalogueRow(p, PluginCatalogue.StateOf(p, installed), installed.Find(i => i.Id == p.Id)));
            if (found.Count == 0) rows.Children.Add(Caption(L.T("Nothing matches"), new Thickness(2, 6, 0, 4)));
            if (found.Count > PluginDesk.Most) rows.Children.Add(Caption(L.T("{0} more: search to find them", found.Count - PluginDesk.Most), new Thickness(2, 6, 0, 4)));
        }
        box.TextChanged += (_, _) => { if (Desk.Words == (box.Text ?? "")) return; Desk.Words = box.Text ?? ""; Fill(); }; // only the rows: a rebuilt box would lose the cursor
        Fill();
        sp.Children.Add(rows);
        return sp;
    }

    Control CatalogueRow(PluginCatalogue.Listed p, PluginCatalogue.Here here, Plugins.Installed? have)
    {
        var text = new StackPanel();
        void Line(string s, double size, Color color, bool strong = false) => text.Children.Add(new TextBlock
        {
            Text = s, FontSize = size, FontWeight = strong ? FontWeight.SemiBold : FontWeight.Normal, Foreground = B(color), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, strong ? 0 : 2, 0, 0),
        });
        Line($"{p.Name} {p.Version}", 12.5, T.Text, strong: true);
        Line(PluginDesk.Maker(p), 11, p.Ours ? T.SubText : T.Danger);
        Line(p.Description, 11.5, T.Text);
        Line(PluginDesk.Facts(p), 11, T.SubText);
        if (here != PluginCatalogue.Here.NotForThisSystem && Plugins.Requires(p.Needs) is { } needs) Line(needs, 11, Plugins.Missing(p.Needs).Count > 0 ? T.Danger : T.SubText);
        var (state, act) = here switch
        {
            PluginCatalogue.Here.New => (null, L.T("Install…")),
            PluginCatalogue.Here.Update => (L.T("You have {0}", have?.Manifest?.Version ?? "?"), L.T("Update…")),
            PluginCatalogue.Here.Changed => (L.T("Its files here have changed"), L.T("Install again…")),
            PluginCatalogue.Here.FromFile => (L.T("You have one with this name from a file"), L.T("Replace it…")),
            PluginCatalogue.Here.NotForThisSystem => (L.T("Not made for this system"), null),
            PluginCatalogue.Here.Newer => (L.T("Installed, and newer than here"), null),
            _ => (L.T("Installed"), (string?)null),
        };
        if (state != null) Line(state, 11, T.SubText);
        var pills = new WrapPanel { Margin = new Thickness(-2, 4, 0, 0) };
        if (Desk.Busy == p.Id) Line(L.T("One moment…"), 11, T.SubText);
        else if (Desk.Getting == p.Id) Line(L.T("Getting it…"), 11, T.SubText);
        else if (act != null && Desk.Getting == null) pills.Children.Add(Keyed(Pill(act, here is PluginCatalogue.Here.New or PluginCatalogue.Here.Update, () => Desk.Get(p)), () => Desk.Get(p)));
        if (have != null && Desk.Getting == null && Desk.Busy != p.Id)
        {
            void Remove() => Desk.Do(p.Id, () => Plugins.Remove(p.Id));
            pills.Children.Add(Keyed(Pill(L.T("Remove"), false, Remove), Remove));
        }
        text.Children.Add(pills);
        var row = Beside(IconBox("plugin"), text);
        row.Margin = new Thickness(0, 7, 0, 5);
        return row;
    }

    /// <summary>For an installed one, what the list from last time says about it; nothing is asked for this.</summary>
    void CatalogueNews(Plugins.Installed p, StackPanel text)
    {
        if (PluginCatalogue.Withdrawn(p)) text.Children.Add(Note("alert", L.T("No longer in the catalogue: look whether you still trust it"), T.Danger));
        if (PluginCatalogue.UpdateFor(p) is not { } next) return;
        if (Desk.Getting == p.Id) { text.Children.Add(Caption(L.T("Getting it…"), new Thickness(0, 4, 0, 0))); return; }
        var pill = Keyed(Pill(L.T("Update to {0}…", next.Version), true, () => Desk.Get(next)), () => Desk.Get(next));
        pill.HorizontalAlignment = HorizontalAlignment.Left;
        pill.Margin = new Thickness(0, 4, 0, 0);
        text.Children.Add(pill);
    }

    /// <summary>A pill for the keyboard too: Tab reaches it, Enter and Space press it.</summary>
    Border Keyed(Border pill, Action click)
    {
        pill.Focusable = true;
        pill.BorderThickness = new Thickness(1);
        pill.BorderBrush = Brushes.Transparent;
        pill.FocusAdorner = null;
        pill.GotFocus += (_, _) => pill.BorderBrush = B(T.AccentA);
        pill.LostFocus += (_, _) => pill.BorderBrush = Brushes.Transparent;
        pill.KeyDown += (_, e) => { if (e.Key is Avalonia.Input.Key.Enter or Avalonia.Input.Key.Space) { e.Handled = true; click(); } };
        return pill;
    }
}
