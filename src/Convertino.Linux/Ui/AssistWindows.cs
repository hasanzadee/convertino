using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Convertino.Editors;
using Convertino.Services;
using FontWeight = Avalonia.Media.FontWeight;
using Orientation = Avalonia.Layout.Orientation;

namespace Convertino.Ui;

/// <summary>
/// What "Do it" and "Ask" have in common: which model, a question inside the window (download, sending), progress with a Stop.
/// What it knows is in <see cref="AssistForm"/>; the WPF twin is in Convertino.Windows/Ui.
/// </summary>
public abstract class AssistWindow : HandyWindow
{
    protected readonly AssistForm Form;
    protected readonly TextBlock Status = Wrapped("", 12.5, dim: true);
    readonly StackPanel _setup = new() { Margin = new Thickness(16, 0, 16, 0) }, _account = new();
    readonly TextBlock _note = Wrapped("", 12, dim: true);
    readonly Border _question = new() { Margin = new Thickness(16, 4, 16, 4), Padding = new Thickness(12, 10, 12, 10), CornerRadius = new CornerRadius(9), IsVisible = false };
    readonly ProgressBar _bar = new() { MinHeight = 4, Height = 4, Maximum = 1, Margin = new Thickness(0, 6, 0, 0), IsVisible = false };
    readonly Button _stop;
    TextBox _key = new();
    protected CancellationTokenSource? Working;

    protected AssistWindow(Sent what, string title, string subtitle, double width, double height) : base(title + " — " + subtitle, width, height)
    {
        Form = new(what);
        MinWidth = 460;
        MinHeight = 420;
        _question.Background = B(T.Surface);
        _stop = Kit.Btn(L.T("Stop"), () => Working?.Cancel());
        _stop.IsVisible = false;
        Closed += (_, _) => Working?.Cancel();
        Setup();
    }

    protected static TextBlock Wrapped(string text, double size, bool dim = false) { var t = Text(text, size, dim); t.TextWrapping = TextWrapping.Wrap; return t; }

    /// <summary>The choice of the model, unfolded; the owner puts it where it belongs.</summary>
    protected StackPanel SetupPanel => _setup;
    protected Border Question => _question;
    protected Control Foot(params Control[] buttons)
    {
        var line = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        line.Children.Add(_stop);
        foreach (var b in buttons) { b.Margin = new Thickness(6, 6, 0, 0); line.Children.Add(b); }
        return new StackPanel { Margin = new Thickness(16, 6, 16, 14), Children = { Status, _bar, line } };
    }

    void Setup()
    {
        _setup.Children.Clear();
        var engines = new WrapPanel { Children = { Beside(L.T("Model")) } };
        foreach (var e in AssistForm.Engines) engines.Children.Add(Spaced(Kit.Chip(e.Label, "assist-engine", e.Id == Form.Engine, () => { if (Form.Engine == e.Id) return; Form.Engine = e.Id; Dispatcher.UIThread.Post(() => { Setup(); Chosen(); }); })));
        _setup.Children.Add(engines);
        _account.Children.Clear();
        _setup.Children.Add(_account);
        _key = PdfEditors.Secret();
        if (Form.Engine == "local")
        {
            var row = new WrapPanel();
            foreach (var (id, label) in AssistForm.Sizes) row.Children.Add(Spaced(Kit.Chip(label, "assist-size", id == Form.Model, () => { Form.Model = id; Note(); Chosen(); })));
            var graphics = Kit.Toggle(L.T("Use the graphics card"), Form.Graphics, on => Form.Graphics = on);
            ToolTip.SetTip(graphics, L.T("Several times faster. Turn it off if answers are garbled or the screen flickers."));
            row.Children.Add(Spaced(graphics));
            _account.Children.Add(row);
        }
        else
        {
            var url = PdfEditors.Box(Form.Url);
            url.TextChanged += (_, _) => { Form.Url = url.Text ?? ""; _ = Key(); };
            Line(L.T("Address of the server"), url);
            var model = PdfEditors.Box(Form.LlmModel);
            model.TextChanged += (_, _) => Form.LlmModel = model.Text ?? "";
            Line(L.T("Model (empty: the first one there)"), model);
            _keyLabel = Line(L.T("API key, if it needs one"), _key);
            _ = Key();
        }
        _setup.Children.Add(_note);
        Note();
    }

    TextBlock? _keyLabel;

    async Task Key()
    {
        var now = Form.Url;
        await Task.Delay(300);
        if (now != Form.Url || _keyLabel is not { } label) return;
        bool has = await Form.HasKey(CancellationToken.None);
        if (now == Form.Url) label.Text = has ? L.T("API key (kept; type to change it)") : L.T("API key, if it needs one");
    }

    TextBlock Line(string label, TextBox box)
    {
        var l = Wrapped(label, 12.5, dim: true);
        l.VerticalAlignment = VerticalAlignment.Center;
        l.Margin = new Thickness(0, 0, 10, 0);
        var g = new Grid { Margin = new Thickness(0, 0, 0, 6), ColumnDefinitions = [new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MaxWidth = 240 }, new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) }] };
        Grid.SetColumn(box, 1);
        g.Children.Add(l);
        g.Children.Add(box);
        _account.Children.Add(g);
        return l;
    }

    internal void DevEngine(string id) { Form.Engine = id; Setup(); Chosen(); }

    void Note() { _note.Text = Form.Note; }
    /// <summary>Another engine or model: the owner's button may say something else.</summary>
    protected virtual void Chosen() { }

    protected static TextBlock Beside(string text) { var l = Kit.Label(text); l.Margin = new Thickness(0, 0, 10, 6); return l; }
    protected static Control Spaced(Control e) { e.Margin = new Thickness(0, 0, 8, 6); return e; }

    protected void Say(string text, bool bad = false)
    {
        Status.Text = text;
        Status.Foreground = B(bad ? T.Danger : T.SubText);
    }

    /// <summary>A question in the window itself, answered with two buttons.</summary>
    protected Task<bool> Ask(string title, string text, string yes, string no, string? tip)
    {
        var done = new TaskCompletionSource<bool>();
        var head = Wrapped(title, 13);
        head.FontWeight = FontWeight.SemiBold;
        var body = Wrapped(text, 12.5, dim: true);
        body.Margin = new Thickness(0, 4, 0, 8);
        void Answer(bool ok) { _question.IsVisible = false; _question.Child = null; done.TrySetResult(ok); }
        var go = Accent(yes, () => Answer(true));
        var not = Kit.Btn(no, () => Answer(false));
        not.Margin = new Thickness(8, 0, 0, 0);
        _question.Child = new StackPanel { Children = { head, body, new WrapPanel { Children = { go, not } } } };
        _question.IsVisible = true;
        // nothing is agreed to by a key meant for the text box: the safe answer has the focus
        not.Focus();
        Working?.Token.Register(() => Dispatcher.UIThread.Post(() => Answer(false)));
        return done.Task;
    }

    /// <summary>Something slow with the model, one at a time: progress, Stop, and what went wrong in words.</summary>
    protected async Task Work(string doing, Func<Chat, Action<double>, CancellationToken, Task> what)
    {
        if (Working != null) return;
        using var cts = new CancellationTokenSource();
        Working = cts;
        Busy(true);
        void Progress(double p) => Dispatcher.UIThread.Post(() => { if (Working == cts) { _bar.IsIndeterminate = p <= 0; _bar.Value = p; } });
        try
        {
            Say(Form.Engine == "local" && !AssistForm.Ready ? L.T("Getting the model…") : L.T("Starting the model…"));
            Progress(0);
            var chat = await Form.Open(_key.Text ?? "", Ask, Progress, cts.Token);
            Setup();
            Chosen();
            Say(doing);
            Progress(0);
            await what(chat, Progress, cts.Token);
        }
        catch (OperationCanceledException) { Say(L.T("Stopped")); }
        catch (Exception ex) { Log.Error("assistant", ex); Say(Jobs.Friendly(ex), true); }
        finally { Working = null; Busy(false); }
    }

    protected virtual void Busy(bool on)
    {
        _bar.IsVisible = _stop.IsVisible = on;
        _setup.IsEnabled = !on;
    }
}

/// <summary>"Do it": what to do in one's own words, the steps it comes to, and nothing runs before the button.</summary>
public sealed class DoWindow : AssistWindow
{
    readonly IReadOnlyList<string> _files;
    readonly TextBox _words = PdfEditors.Box(""), _name = Box("", 200);
    readonly StackPanel _steps = new() { Margin = new Thickness(12, 8, 12, 8) };
    readonly StackPanel _help = new() { IsVisible = false };
    readonly Button _run, _change, _save, _model;
    readonly DispatcherTimer _soon = new() { Interval = TimeSpan.FromMilliseconds(250) };
    static string Named(IReadOnlyList<string> files) => files.Count == 1 ? Path.GetFileName(files[0]) : L.N(files.Count, "{0} file", "{0} files");
    DoIt.Plan? _plan;
    bool _changing;

    /// <summary>What to run; null when the window was closed.</summary>
    public DoIt.Plan? Result { get; private set; }

    public DoWindow(IReadOnlyList<string> files) : base(Sent.Request, L.T("Do it"), Named(files), 640, 560)
    {
        _files = files;
        _words.TextWrapping = TextWrapping.Wrap;
        _words.MaxHeight = 90;
        var hint = Wrapped(L.T("Say what to do, for example: under 5 MB, without the GPS, as a PDF"), 12.5, dim: true);
        hint.Margin = new Thickness(0, 0, 0, 6);
        var top = new StackPanel { Margin = new Thickness(16, 12, 16, 8), Children = { hint, _words } };

        _run = Accent(L.T("Run"), Run);
        _change = Kit.Btn(L.T("Change"), () => { _changing = !_changing; Fill(); });
        _save = Kit.Btn(L.T("Save as recipe"), Save);
        _name.MaxLength = 40;
        _name.IsVisible = false;
        _name.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Save(); } };
        _model = Accent(L.T("Ask the model"), () => _ = AskModel());
        _model.HorizontalAlignment = HorizontalAlignment.Left;
        _model.Margin = new Thickness(16, 8, 16, 0);
        var why = Wrapped(L.T("A model can work out the rest. It only chooses from the petals that fit these files."), 12.5);
        why.Margin = new Thickness(16, 4, 16, 8);
        _help.Children.Add(why);
        _help.Children.Add(SetupPanel);
        _help.Children.Add(_model);

        var all = new DockPanel();
        void Add(Control e, Dock d) { DockPanel.SetDock(e, d); all.Children.Add(e); }
        Add(top, Dock.Top);
        Add(Foot(_name, _save, _change, _run), Dock.Bottom);
        Add(Question, Dock.Bottom);
        var box = new Border { Child = _steps, Margin = new Thickness(16, 0, 16, 6), CornerRadius = new CornerRadius(10) };
        box.Background = Well;
        all.Children.Add(new ScrollViewer { Content = new StackPanel { Children = { box, _help } }, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Content = all;

        _soon.Tick += (_, _) => { _soon.Stop(); Parse(); };
        _words.TextChanged += (_, _) => { if (Working != null) return; _run.IsEnabled = false; _soon.Stop(); _soon.Start(); };
        _words.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers.HasFlag(KeyModifiers.Shift)) return;
            e.Handled = true;
            if (Working != null) return;
            if (_soon.IsEnabled) { _soon.Stop(); Parse(); } // the first Enter shows the steps, never runs what hasn't been seen
            else if (_plan?.Runs == true) Run();
        }, RoutingStrategies.Tunnel);
        Opened += (_, _) => _words.Focus();
        Closed += (_, _) => _soon.Stop();
        Parse();
    }

    string Words => _words.Text ?? "";

    void Parse()
    {
        _changing = false;
        _name.IsVisible = false;
        Say("");
        _plan = Words.Trim().Length == 0 ? null : DoIt.Parse(Words, _files);
        Fill();
    }

    void Fill()
    {
        _steps.Children.Clear();
        if (_plan == null) _steps.Children.Add(Wrapped(L.T("The steps show up here first. Nothing runs before you press Run."), 12.5, dim: true));
        else
        {
            for (int i = 0; i < _plan.Steps.Count; i++) _steps.Children.Add(Step(i));
            foreach (var h in _plan.ByHand) _steps.Children.Add(Low("• " + h));
            if (_plan.Problem != null) { var p = Low(_plan.Problem); if (_plan.Unknown.Length == 0) p.Foreground = B(T.Danger); _steps.Children.Add(p); }
            if (_plan is { By: { } by, Steps.Count: > 0 }) _steps.Children.Add(Low(L.T("Steps chosen by {0}", by)));
        }
        bool idle = Working == null;
        _run.IsEnabled = idle && _plan?.Runs == true;
        _change.IsVisible = _save.IsVisible = _plan is { Steps.Count: > 0 };
        _save.IsEnabled = _run.IsEnabled;
        _change.IsEnabled = idle;
        // only for what the built-in words don't cover, and not with AI turned off
        _help.IsVisible = _plan is { Unknown.Length: > 0 } && Assistant.Offered;
    }

    static TextBlock Low(string text) { var t = Wrapped(text, 12.5, dim: true); t.Margin = new Thickness(0, 6, 0, 0); return t; }

    Control Step(int i)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        if (_changing)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            if (i > 0) buttons.Children.Add(Kit.Icon("up", L.T("Earlier"), () => Move(i, i - 1)));
            buttons.Children.Add(Kit.Icon("x", L.T("Leave out"), () => Move(i, -1)));
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);
        }
        var t = Wrapped($"{i + 1}. {_plan!.Words[i]}", 14);
        t.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(t);
        return row;
    }

    void Move(int from, int to)
    {
        var steps = _plan!.Steps.ToList();
        var id = steps[from];
        steps.RemoveAt(from);
        if (to >= 0) steps.Insert(to, id);
        _plan = DoIt.Change(_plan, steps, _files);
        Fill();
    }

    Task AskModel() => Work(L.T("Working out the steps…"), async (chat, _, ct) =>
    {
        var plan = await DoIt.AskModel(chat, Words, _files, ct);
        _plan = plan;
        Say("");
    });

    protected override void Busy(bool on)
    {
        base.Busy(on);
        _words.IsReadOnly = on;
        _model.IsEnabled = !on;
        Fill();
    }

    void Run()
    {
        if (Working != null || _plan?.Runs != true) return;
        Result = _plan;
        Close();
    }

    void Save()
    {
        if (_plan?.Runs != true) return;
        if (!_name.IsVisible)
        {
            _name.Text = string.Join(" ", Words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) is var w && w.Length > 40 ? w[..40].Trim() : w;
            _name.IsVisible = true;
            _name.Focus();
            _name.SelectAll();
            Say(L.T("Name the recipe and press Save as recipe again"));
            return;
        }
        try { Say(L.T("Saved as the recipe {0}", DoIt.Save(_plan, _files, _name.Text ?? "").Name)); _name.IsVisible = false; }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException) { Say(L.Saved(ex.Message), true); }
    }

    internal void DevType(string words, bool changing = false) { _words.Text = words; _soon.Stop(); Parse(); _changing = changing; Fill(); }
    internal Task DevModel() => AskModel();
}

/// <summary>"Ask": a summary of a document and questions to it. It reads and answers; there is no way from here to a petal or a link.</summary>
public sealed class AskWindow : AssistWindow
{
    readonly string _file;
    readonly StackPanel _talk = new() { Margin = new Thickness(14, 10, 14, 10) };
    readonly TextBox _words = PdfEditors.Box("");
    readonly ScrollViewer _scroll;
    readonly Button _ask, _summary, _which;
    /// <summary>Only there when the workbook hides something. Unticked: that isn't read, and so isn't sent.</summary>
    readonly CheckBox _hidden = PdfEditors.Check("", false);
    Asking.Doc? _doc;

    public AskWindow(string file) : base(Sent.Document, L.T("Ask"), Path.GetFileName(file), 700, 640)
    {
        _file = file;
        _words.TextWrapping = TextWrapping.Wrap;
        _words.MaxHeight = 90;
        _ask = Accent(L.T("Ask"), () => _ = Ask(Words));
        _summary = Kit.Btn(L.T("Short summary"), () => _ = Ask(null));
        _which = Kit.Btn("", () => { SetupPanel.IsVisible = !SetupPanel.IsVisible; });
        SetupPanel.IsVisible = !AssistForm.Ready;
        _talk.Children.Add(Wrapped(L.T("Ask about this document, in any language. Answers come with the places they rest on; check what matters in the document itself."), 13, dim: true));

        var all = new DockPanel();
        void Add(Control e, Dock d) { DockPanel.SetDock(e, d); all.Children.Add(e); }
        var top = new WrapPanel { Margin = new Thickness(16, 12, 16, 4) };
        top.Children.Add(Spaced(_summary));
        top.Children.Add(Spaced(_which));
        Add(top, Dock.Top);
        Add(SetupPanel, Dock.Top);
        Add(Foot(_ask), Dock.Bottom);
        var question = new Border { Child = _words, Margin = new Thickness(16, 8, 16, 0) };
        Add(question, Dock.Bottom);
        (_hidden.IsVisible, _hidden.Margin) = (false, new Thickness(16, 6, 16, 0));
        Add(_hidden, Dock.Bottom);
        Add(Question, Dock.Bottom);
        _scroll = new ScrollViewer { Content = _talk, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var box = new Border { Child = _scroll, ClipToBounds = true, Margin = new Thickness(16, 6, 16, 0), CornerRadius = new CornerRadius(10) };
        box.Background = Well;
        all.Children.Add(box);
        Content = all;
        _words.AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift)) { e.Handled = true; _ = Ask(Words); } }, RoutingStrategies.Tunnel);
        _words.TextChanged += (_, _) => _ask.IsEnabled = Working == null && Words.Trim().Length > 0;
        _ask.IsEnabled = false;
        _hidden.IsCheckedChanged += (_, _) => _doc = null;
        Opened += (_, _) => { _words.Focus(); _ = Secret(); };
        Chosen();
    }

    async Task Secret()
    {
        if (!Sheets.IsSheet(_file)) return;
        try { if (await Task.Run(() => Sheets.HiddenIn(_file).Said) is { Length: > 0 } said) DevHidden(said); }
        catch (Exception ex) { Log.Error("ask: hidden", ex); } // asking will say what is wrong with the file
    }

    internal void DevHidden(string said) { _hidden.Content = Wrapped(L.T("This file hides something: {0}. Use that too", said), 12.5); _hidden.IsVisible = true; }

    protected override void Chosen()
    {
        if (_which == null) return;
        _which.Content = L.T("Model: {0}", Form.Short);
    }

    string Words => _words.Text ?? "";

    async Task Ask(string? question)
    {
        question = question?.Trim();
        if (question?.Length == 0 || Working != null) return;
        await Work(question == null ? L.T("Reading and summing up…") : L.T("Looking for the answer…"), async (chat, progress, ct) =>
        {
            SetupPanel.IsVisible = false;
            _doc ??= await Asking.Open(_file, progress, ct, _hidden.IsChecked == true);
            progress(0);
            var doc = _doc;
            var r = question == null ? await Task.Run(() => Asking.Summary(doc, chat, Asking.Tongue, progress, ct), ct) : await Task.Run(() => Asking.Answer(doc, chat, question, progress, ct), ct);
            Add(question, r);
            if (question != null && Words.Trim() == question) _words.Text = "";
            Say("");
        });
        _words.Focus();
    }

    void Add(string? question, Asking.Reply r)
    {
        if (_talk.Children is [TextBlock]) _talk.Children.Clear();
        var head = Wrapped(question ?? L.T("Short summary"), 13.5);
        head.FontWeight = FontWeight.SemiBold;
        var item = new StackPanel { Margin = new Thickness(0, 0, 0, 18), Children = { head, Plain(r.Text, 13.5) } };
        foreach (var (where, quote) in r.Quotes)
        {
            var q = Plain($"{where}: “{quote}”", 12, dim: true);
            var bar = new Border { Child = q, BorderThickness = new Thickness(2, 0, 0, 0), Padding = new Thickness(6, 0, 0, 0), Margin = new Thickness(0, 6, 0, 0) };
            bar.BorderBrush = B(T.AccentA);
            item.Children.Add(bar);
        }
        void Line(string? text, bool red) { if (text is not { Length: > 0 }) return; var w = Wrapped(text, 12, dim: !red); if (red) w.Foreground = B(T.Danger); w.Margin = new Thickness(0, 6, 0, 0); item.Children.Add(w); }
        Line(r.Note, r.Unsure != null);
        Line(r.Warning, true);
        Line(r.Read, false);
        if (r.Found)
        {
            var by = Wrapped(r.Foot, 11, dim: true);
            by.Margin = new Thickness(0, 6, 0, 6);
            item.Children.Add(by);
            var row = new WrapPanel();
            row.Children.Add(Kit.Btn(L.T("Copy"), () => { Copy(Asking.AsText(r)); }));
            foreach (var ext in new[] { "md", "txt" })
                row.Children.Add(Kit.Btn(L.T("Save as {0}", ext == "md" ? "Markdown" : "TXT"), () =>
                {
                    try { Say(L.T("Saved: {0}", Path.GetFileName(Asking.Save(_file, question, r, ext: ext)))); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say(Jobs.Friendly(ex), true); }
                }));
            item.Children.Add(row);
        }
        _talk.Children.Add(item);
        Dispatcher.UIThread.Post(() => item.BringIntoView(), DispatcherPriority.Background);
    }

    void Copy(string text)
    {
        try { Platform.Current.SetClipboardText(text); Say(L.T("Copied")); }
        catch (Exception ex) { Log.Error("ask: copy", ex); Say(Jobs.Friendly(ex), true); }
    }

    /// <summary>Text that can be marked and copied, and nothing else: no links, no formatting out of the document.</summary>
    static SelectableTextBlock Plain(string text, double size, bool dim = false) => new()
    {
        Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Foreground = B(dim ? T.SubText : T.Text),
    };

    protected override void Busy(bool on)
    {
        base.Busy(on);
        _summary.IsEnabled = !on;
        _hidden.IsEnabled = !on;
        _which.IsEnabled = !on;
        _ask.IsEnabled = !on && Words.Trim().Length > 0;
    }

    internal void DevSetup(string? engine) { SetupPanel.IsVisible = engine != null; if (engine != null) DevEngine(engine); }
    internal void DevQuestion() => _ = Ask(L.T("Send the document's text to {0}?", "api.example.com"), Assistant.SaysWhat(Sent.Document, "api.example.com"), L.T("Send"), L.T("No"), null);
    internal void DevAdd(string? question, Asking.Reply r) => Add(question, r);
    internal Task DevAsk(string? question) => Ask(question);
}
