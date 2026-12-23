using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Convertino.Services;
using Convertino.Ui;

namespace Convertino.Editors;

/// <summary>
/// The Translate window: a searchable list of languages, the engine with its key or address, and the format of the result.
/// What it knows is in <see cref="TranslateForm"/>; the WPF twin is in Convertino.Windows/Editors.
/// </summary>
sealed class TranslateEditor : ChoiceEditor
{
    readonly TranslateForm _form;
    readonly TextBox _search;
    readonly RadioButton _from, _to;
    TextBox _key = PdfEditors.Secret();
    TextBlock? _keyLabel;
    readonly WrapPanel _list = new() { Margin = new Thickness(16, 4, 8, 10) };
    readonly StackPanel _account = new();
    readonly TextBlock _note = Text("", 12, sub: true), _none = Text(L.T("No such language here"), sub: true);
    readonly Task _ready;

    public TranslateEditor(IReadOnlyList<string> files)
    {
        _form = new(files);
        _search = PdfEditors.Box("");
        _search.Width = 220;
        _search.TextChanged += (_, _) => Fill();
        // one language left in the list: that is the one
        OnEnter(_search, () =>
        {
            if (string.IsNullOrEmpty(_search.Text)) Shell?.Confirm();
            else if (_list.Children.Count == (_form.PickFrom ? 2 : 1) && _list.Children[^1] is RadioButton only) only.IsChecked = true;
        });
        (_from, _to) = (Kit.Chip("", "way", false, () => Way(true)), Kit.Chip("", "way", true, () => Way(false)));
        _none.Margin = new Thickness(20, 8, 0, 0);
        var top = Row(_from, _to, new Border { Width = 10 }, Kit.Label(L.T("Search")), _search);
        top.Margin = new Thickness(16, 12, 8, 4);
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_none, Dock.Top);
        Preview = new DockPanel { Children = { top, _none, new ScrollViewer { Content = _list } } };

        var engines = new List<Control> { Beside(L.T("Translate with")) };
        foreach (var (id, name, _, _) in TranslateEngines.All) engines.Add(Spaced(Kit.Chip(L.T(name), "engine", id == _form.Engine, () => { _form.Use(id); Account(); _ = Load(); })));
        var formats = new List<Control> { Beside(L.T("Save as")) };
        foreach (var (id, label) in _form.Formats) formats.Add(Spaced(Kit.Chip(label, "as", id == _form.As, () => _form.As = id)));
        _note.Margin = new Thickness(0, 0, 0, 4);
        _note.MinHeight = 34; // two lines in the longer languages, so nothing jumps
        Controls = new StackPanel { Children = { Row([.. engines]), _account, Row([.. formats]), _note } };
        Account();
        Fill();
        _ready = Load();
    }

    /// <summary>A label level with chips that keep room below them.</summary>
    static TextBlock Beside(string text) { var l = Kit.Label(text); l.Margin = new Thickness(0, 0, 10, 6); return l; }
    static Control Spaced(Control e) { e.Margin = new Thickness(0, 0, 8, 6); return e; }

    static void OnEnter(Control box, Action then) => box.AddHandler(InputElement.KeyDownEvent, (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; then(); } }, RoutingStrategies.Tunnel);

    async Task Load()
    {
        try { await _form.Load(Stop.Token); Fill(); }
        catch (OperationCanceledException) { }
    }

    void Way(bool from) { _form.PickFrom = from; Fill(); }

    /// <summary>The key, the address and the model, where the engine takes them.</summary>
    void Account()
    {
        _account.Children.Clear();
        _key = PdfEditors.Secret();
        TextBlock Line(string label, Control box)
        {
            var l = Kit.Label(label, 190);
            l.TextWrapping = TextWrapping.Wrap;
            l.MaxWidth = 260;
            box.Width = 330;
            OnEnter(box, () => Shell?.Confirm());
            _account.Children.Add(Row(l, box));
            return l;
        }
        if (_form.NeedsUrl)
        {
            var url = PdfEditors.Box(_form.Url);
            url.TextChanged += (_, _) => { if (_form.Url == (url.Text ?? "")) return; _form.Url = url.Text ?? ""; _ = Kept(typing: true); };
            Line(L.T("Address of the server"), url);
        }
        if (_form.Engine == "llm")
        {
            var model = PdfEditors.Box(_form.Model);
            model.TextChanged += (_, _) => _form.Model = model.Text ?? "";
            Line(L.T("Model (empty: the first one there)"), model);
        }
        _keyLabel = _form.NeedsKey ? Line(_form.KeyLabel, _key) : null;
        _ = Kept();
        Show();
    }

    /// <summary>Says so when there is a key for this server already.</summary>
    async Task Kept(bool typing = false)
    {
        try
        {
            await _form.LookForKey(Stop.Token, typing);
            if (_keyLabel != null) _keyLabel.Text = _form.KeyLabel;
        }
        catch (OperationCanceledException) { }
    }

    void Fill()
    {
        var all = _form.List(_search.Text ?? "");
        _list.Children.Clear();
        if (_form.PickFrom) _list.Children.Add(One(null, L.T("Find out"), "", _form.From == null));
        foreach (var (code, name, tip) in all) _list.Children.Add(One(code, name, tip, code == (_form.PickFrom ? _form.From : _form.To)));
        _none.IsVisible = all.Count == 0;
        Show();
    }

    Control One(string? code, string name, string tip, bool on)
    {
        var c = Kit.Chip(name, "language", on, () => { _form.Pick(code); Show(); });
        c.MinWidth = 176;
        if (tip.Length > 0) ToolTip.SetTip(c, tip);
        return Spaced(c);
    }

    void Show()
    {
        _from.Content = _form.FromLabel;
        _to.Content = _form.ToLabel;
        _note.Text = _form.Note;
    }

    public override string Title => L.T("Translate into another language");
    public override string SaveLabel => L.T("Translate");
    public override Control Preview { get; }
    public override Control Controls { get; }
    public override void Reset() { _form.PickFrom = true; _form.Pick(null); _to.IsChecked = true; _form.PickFrom = false; _search.Text = ""; Fill(); }
    internal override Task Ready() => _ready;
    /// <summary>For the snapshots: the engine with the most to fill in.</summary>
    internal void DevServer() { _form.Use("llm"); Account(); }

    protected override Task<PetalAction> Chosen() => _form.Choose(_key.Text ?? "", Stop.Token);
}
