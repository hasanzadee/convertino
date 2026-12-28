using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Convertino.Editors;
using Convertino.Overlay;
using Convertino.Services;
using Convertino.Ui;

namespace Convertino.Wayland;

/// <summary>
/// What works in a Wayland session, said once instead of leaving the user to find a dead gesture: the drop tab, the
/// shortcuts (from the desktop, or the commands to bind by hand), the file manager. Later it is behind a button in the panel.
/// </summary>
public sealed class WaylandGuide : HandyWindow
{
    static WaylandGuide? _open;
    public static PortalHotkeys? Shortcuts { get; set; }
    public static Action? TabChanged { get; set; }

    readonly StackPanel _body = new() { Margin = new Thickness(22, 16, 22, 18) };
    string? _said;

    public static void Open()
    {
        if (!Settings.Current.WaylandNoteDone) { Settings.Current.WaylandNoteDone = true; Settings.Current.Save(); }
        if (_open == null) { _open = new WaylandGuide(); _open.Closed += (_, _) => _open = null; _open.Show(); }
        _open.Activate();
    }

    public static void Refresh() => _open?.Build();

    WaylandGuide() : base(L.T("Convertino on Wayland"), 460, 590)
    {
        MinWidth = 320;
        MinHeight = 260;
        CanMaximize = false;
        Content = new ScrollViewer { Content = _body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        if (Shortcuts is { } s) { s.Changed += Build; Closed += (_, _) => s.Changed -= Build; }
        Build();
    }

    static TextBlock Line(string text, bool dim = true, double size = 12.5) => new() { Text = text, FontSize = size, Foreground = B(dim ? T.SubText : T.Text), TextWrapping = TextWrapping.Wrap };

    void Part(string icon, string title, string text, params Control[] below)
    {
        var words = new StackPanel { Spacing = 3 };
        words.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeight.SemiBold, Foreground = B(T.Text), TextWrapping = TextWrapping.Wrap });
        words.Children.Add(Line(text));
        foreach (var c in below) { c.Margin = new Thickness(0, 7, 0, 0); words.Children.Add(c); }
        var row = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var mark = new IconView { Key = icon, Width = 18, Height = 18, Brush = B(T.AccentA), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 12, 0) };
        DockPanel.SetDock(mark, Dock.Left);
        row.Children.Add(mark);
        row.Children.Add(words);
        _body.Children.Add(row);
    }

    Control Command(string command)
    {
        var box = Box(command);
        box.IsReadOnly = true;
        box.FontSize = 11.5;
        box.MaxLength = 0;
        var copy = Kit.Btn(L.T("Copy"), () => _ = Clipboard is { } c ? Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(c, command) : Task.CompletedTask);
        copy.Margin = new Thickness(6, 0, 0, 0);
        var row = new DockPanel();
        DockPanel.SetDock(copy, Dock.Right);
        row.Children.Add(copy);
        row.Children.Add(box);
        return row;
    }

    static Control Pressable(Button b) { b.HorizontalAlignment = HorizontalAlignment.Left; return b; }

    void Build()
    {
        var s = Settings.Current;
        _body.Children.Clear();
        _body.Children.Add(Line(L.T("Wayland doesn't let an app watch a drag or the keys in other windows, so “drag and {0}” only works over older (X11) apps here. These ways work everywhere:", s.TriggerKey.KeyName()), dim: false));

        var tab = Kit.Toggle(L.T("Show the drop tab"), s.DropTab, on => { s.DropTab = on; s.Save(); TabChanged?.Invoke(); });
        tab.HorizontalAlignment = HorizontalAlignment.Left;
        Part("download", L.T("Drag files onto the tab"), L.T("A small tab at the right edge of the screen. The flower opens beside it while you hold the files."), tab);

        var clip = L.T("Copy a file or a picture, press the first keys, and the flower opens for it. The second ones capture an area, the third ones record it.");
        if (Shortcuts is not { Version: > 0 } keys)
            Part("keyboard", L.T("Shortcuts"), clip + " " + L.T("This desktop gives apps no global keys: bind these commands in its settings."),
                Command(Package.Command + " menu --clipboard"), Command(Package.Command + " menu --capture"), Command(Package.Command + " menu --record"));
        else if (Session.Kind == Session.Desktop.Wlroots && Environment.GetEnvironmentVariable("HYPRLAND_INSTANCE_SIGNATURE") != null)
            Part("keyboard", L.T("Shortcuts"), clip + " " + L.T("Hyprland reads its keys from hyprland.conf: add these lines."),
                Command(Hypr(s.ClipboardKey, "clipboard")), Command(Hypr(s.CaptureKey, "capture")), Command(Hypr(s.RecordKey, "record")));
        else if (keys.Bound)
        {
            var list = new List<Control> { Line(L.T("Flower for the clipboard") + ": " + Said(keys.Shown("clipboard")), dim: false), Line(L.T("Capture an area") + ": " + Said(keys.Shown("capture")), dim: false), Line(L.T("Record an area") + ": " + Said(keys.Shown("record")), dim: false) };
            if (keys.Version > 1) list.Add(Pressable(Kit.Btn(L.T("Change the keys…"), async () => { if (!await keys.Configure()) { _said = L.T("Change them in your desktop's keyboard settings"); Build(); } })));
            else list.Add(Line(L.T("Change them in your desktop's keyboard settings")));
            Part("keyboard", L.T("Shortcuts"), clip, [.. list]);
        }
        else
        {
            var set = Pressable(Kit.Btn(L.T("Set up shortcuts…"), async () =>
            {
                s.PortalShortcuts = true;
                var problem = await keys.Bind();
                if (!keys.Bound) s.PortalShortcuts = false; // or every start would ask again
                s.Save();
                _said = problem == null || L.Saved(problem) is not { Length: > 0 } why ? null : char.ToUpper(why[0], L.Culture) + why[1..];
                Hotkey.Changed();
                Build();
            }));
            Part("keyboard", L.T("Shortcuts"), clip + " " + L.T("Your desktop asks you first and shows the keys."), set);
        }
        if (_said != null) _body.Children.Add(new TextBlock { Text = _said, FontSize = 12, Foreground = B(T.Danger), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(30, 6, 0, 0) });

        Part("folder", L.T("In the file manager"), Package.Flatpak
            ? L.T("Right-click a file → Open with, and pick Convertino from the list of all apps. Some file managers then keep to it for such files; the same list changes that.")
            : L.T("Right-click files → Convertino. In GNOME Files it can be under Scripts, in Thunar it is under Send To."));
        Part("star", L.T("No icon in the bar?"), L.T("Start Convertino once more and its panel opens."));
        var done = Accent(L.T("Got it"), Close);
        done.HorizontalAlignment = HorizontalAlignment.Center;
        done.Margin = new Thickness(0, 18, 0, 0);
        _body.Children.Add(done);
    }

    static string Hypr(Hotkey k, string what) => "bind = " + string.Join(" ", new[] { (HotMods.Super, "SUPER"), (HotMods.Ctrl, "CTRL"), (HotMods.Alt, "ALT"), (HotMods.Shift, "SHIFT") }.Where(m => k.Mods.HasFlag(m.Item1)).Select(m => m.Item2))
        + $", {k.Key}, exec, {Package.Command} menu --{what}";

    static string Said(string? keys) => keys is { Length: > 0 } ? keys : L.T("no keys yet");

    /// <summary>Dev (CONVERTINO_WAYLAND_SNAPSHOT=folder): the window in its states, drawn into PNGs, also in a small size.</summary>
    internal static async Task DevShots(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var (name, w, h) in new[] { ("guide", 460, 590), ("guide-small", 320, 300) })
        {
            var g = new WaylandGuide { Width = w, Height = h };
            g.Show();
            await g.Snapshot(Path.Combine(dir, name + ".png"));
            g.Close();
        }
        // everything, however long the words are
        var all = new WaylandGuide { Width = 320, Height = 1000 };
        all.Show();
        await all.Snapshot(Path.Combine(dir, "guide-narrow.png"));
        all.Close();
    }
}
