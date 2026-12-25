using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Convertino.Editors;
using Convertino.Services;

namespace Convertino.Ui;

/// <summary>
/// What "Do it" and "Ask" have in common: which model, a question inside the window (download, sending), progress with a Stop.
/// What it knows is in <see cref="AssistForm"/>; the Avalonia twin is in Convertino.Linux/Ui.
/// </summary>
public abstract class AssistWindow : HandyWindow
{
    protected readonly AssistForm Form;
    protected readonly TextBlock Status = Wrapped("", 12.5, dim: true);
    readonly StackPanel _setup = new() { Margin = new Thickness(16, 0, 16, 0) }, _account = new();
    readonly TextBlock _note = Wrapped("", 12, dim: true);
    readonly Border _question = new() { Margin = new Thickness(16, 4, 16, 4), Padding = new Thickness(12, 10, 12, 10), CornerRadius = new CornerRadius(9), Visibility = Visibility.Collapsed };
    readonly ProgressBar _bar = new() { Height = 4, Maximum = 1, Margin = new Thickness(0, 6, 0, 0), BorderThickness = new Thickness(0), Visibility = Visibility.Collapsed };
    readonly Button _stop;
    PasswordBox _key = new();
    protected CancellationTokenSource? Working;

    protected AssistWindow(Sent what, string title, string subtitle, double width, double height) : base(title, width, height)
    {
        Form = new(what);
        MinWidth = 460;
        MinHeight = 420;
        _question.SetResourceReference(Border.BackgroundProperty, "Convertino.Surface");
        _bar.SetResourceReference(ForegroundProperty, "Convertino.Accent");
        _bar.SetResourceReference(BackgroundProperty, "Convertino.Surface");
        _stop = UiKit.Btn(L.T("Stop"), () => Working?.Cancel());
        _stop.Visibility = Visibility.Collapsed;
        Closed += (_, _) => Working?.Cancel();
        Setup();
    }

    protected static TextBlock Wrapped(string text, double size, bool dim = false) { var t = Text(text, size, dim); t.TextWrapping = TextWrapping.Wrap; return t; }

    /// <summary>The choice of the model, unfolded; the owner puts it where it belongs.</summary>
    protected StackPanel SetupPanel => _setup;
    protected Border Question => _question;
    protected FrameworkElement Foot(params UIElement[] buttons)
    {
        var line = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        line.Children.Add(_stop);
        foreach (var b in buttons) { if (b is FrameworkElement f) f.Margin = new Thickness(6, 6, 0, 0); line.Children.Add(b); }
        return new StackPanel { Margin = new Thickness(16, 6, 16, 14), Children = { Status, _bar, line } };
    }

    void Setup()
    {
        _setup.Children.Clear();
        var engines = AssistForm.Engines.Select(e => Spaced(UiKit.Chip(e.Label, "assist-engine", e.Id == Form.Engine, () => { Form.Engine = e.Id; Setup(); Chosen(); }))).ToArray();
        _setup.Children.Add(new WrapPanel { Children = { Beside(L.T("Model")) } });
        foreach (var e in engines) ((WrapPanel)_setup.Children[0]).Children.Add(e);
        _account.Children.Clear();
        _setup.Children.Add(_account);
        _key = PdfEditors.Secret();
        if (Form.Engine == "local")
        {
            var row = new WrapPanel();
            foreach (var (id, label) in AssistForm.Sizes) row.Children.Add(Spaced(UiKit.Chip(label, "assist-size", id == Form.Model, () => { Form.Model = id; Note(); Chosen(); })));
            row.Children.Add(Spaced(UiKit.Toggle(L.T("Use the graphics card"), Form.Graphics, on => Form.Graphics = on, L.T("Several times faster. Turn it off if answers are garbled or the screen flickers."))));
            _account.Children.Add(row);
        }
        else
        {
            var url = PdfEditors.Box(Form.Url);
            url.TextChanged += (_, _) => { Form.Url = url.Text; _ = Key(); };
            Line(L.T("Address of the server"), url);
            var model = PdfEditors.Box(Form.LlmModel);
            model.TextChanged += (_, _) => Form.LlmModel = model.Text;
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

    TextBlock Line(string label, Control box)
    {
        var l = Wrapped(label, 12.5, dim: true);
        l.VerticalAlignment = VerticalAlignment.Center;
        l.Margin = new Thickness(0, 0, 10, 0);
        var g = new Grid { Margin = new Thickness(0, 0, 0, 6), ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MaxWidth = 240 }, new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) } } };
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

    protected static TextBlock Beside(string text) { var l = UiKit.Label(text); l.Margin = new Thickness(0, 0, 10, 6); return l; }
    protected static FrameworkElement Spaced(FrameworkElement e) { e.Margin = new Thickness(0, 0, 8, 6); return e; }

    protected void Say(string text, bool bad = false)
    {
        Status.Text = text;
        if (bad) Status.Foreground = new SolidColorBrush(Theme.Current.Danger); else Status.SetResourceReference(TextBlock.ForegroundProperty, "Convertino.SubText");
    }

    /// <summary>A question in the window itself, answered with two buttons.</summary>
    protected Task<bool> Ask(string title, string text, string yes, string no, string? tip)
    {
        var done = new TaskCompletionSource<bool>();
        var head = Wrapped(title, 13);
        head.FontWeight = FontWeights.SemiBold;
        var body = Wrapped(text, 12.5, dim: true);
        body.Margin = new Thickness(0, 4, 0, 8);
        void Answer(bool ok) { _question.Visibility = Visibility.Collapsed; _question.Child = null; done.TrySetResult(ok); }
        var go = Accent(yes, () => Answer(true));
        var not = UiKit.Btn(no, () => Answer(false));
        not.Margin = new Thickness(8, 0, 0, 0);
        _question.Child = new StackPanel { Children = { head, body, new WrapPanel { Children = { go, not } } } };
        _question.Visibility = Visibility.Visible;
        // nothing is agreed to by a key meant for the text box: the safe answer has the focus
        not.Focus();
        Working?.Token.Register(() => Dispatcher.BeginInvoke(() => Answer(false)));
        return done.Task;
    }

    /// <summary>Something slow with the model, one at a time: progress, Stop, and what went wrong in words.</summary>
    protected async Task Work(string doing, Func<Chat, Action<double>, CancellationToken, Task> what)
    {
        if (Working != null) return;
        using var cts = new CancellationTokenSource();
        Working = cts;
        Busy(true);
        void Progress(double p) => Dispatcher.BeginInvoke(() => { if (Working == cts) { _bar.IsIndeterminate = p <= 0; _bar.Value = p; } });
        try
        {
            Say(Form.Engine == "local" && !AssistForm.Ready ? L.T("Getting the model…") : L.T("Starting the model…"));
            Progress(0);
            var chat = await Form.Open(_key.Password, Ask, Progress, cts.Token);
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
        _bar.Visibility = _stop.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _setup.IsEnabled = !on;
    }
}

/// <summary>"Do it": what to do in one's own words, the steps it comes to, and nothing runs before the button.</summary>
public sealed class DoWindow : AssistWindow
{
    readonly IReadOnlyList<string> _files;
    readonly TextBox _words = PdfEditors.Box(""), _name = Box("", 200);
    readonly StackPanel _steps = new() { Margin = new Thickness(12, 8, 12, 8) };
    readonly StackPanel _help = new() { Visibility = Visibility.Collapsed };
    readonly Button _run, _change, _save, _model;
    readonly DispatcherTimer _soon = new() { Interval = TimeSpan.FromMilliseconds(250) };
    DoIt.Plan? _plan;
    bool _changing;

    /// <summary>What to run; null when the window was closed.</summary>
    public DoIt.Plan? Result { get; private set; }

    public DoWindow(IReadOnlyList<string> files) : base(Sent.Request, L.T("Do it"), "", 640, 560)
    {
        _files = files;
        _words.TextWrapping = TextWrapping.Wrap;
        _words.MaxHeight = 90;
        _words.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var hint = Wrapped(L.T("Say what to do, for example: under 5 MB, without the GPS, as a PDF"), 12.5, dim: true);
        hint.Margin = new Thickness(0, 0, 0, 6);
        var top = new StackPanel { Margin = new Thickness(16, 2, 16, 8), Children = { hint, _words } };

        _run = Accent(L.T("Run"), Run);
        _change = UiKit.Btn(L.T("Change"), () => { _changing = !_changing; Fill(); });
        _save = UiKit.Btn(L.T("Save as recipe"), Save);
        _name.MaxLength = 40;
        _name.Visibility = Visibility.Collapsed;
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
        void Add(FrameworkElement e, Dock d) { DockPanel.SetDock(e, d); all.Children.Add(e); }
        Add(TitleBar(L.T("Do it"), files.Count == 1 ? Path.GetFileName(files[0]) : L.N(files.Count, "{0} file", "{0} files")), Dock.Top);
        Add(top, Dock.Top);
        Add(Foot(_name, _save, _change, _run), Dock.Bottom);
        Add(Question, Dock.Bottom);
        var box = new Border { Child = _steps, Margin = new Thickness(16, 0, 16, 6), CornerRadius = new CornerRadius(10) };
        box.SetResourceReference(Border.BackgroundProperty, "Convertino.Canvas");
        all.Children.Add(PdfEditors.Scroller(new StackPanel { Children = { box, _help } }));
        Root.Child = all;

        _soon.Tick += (_, _) => { _soon.Stop(); Parse(); };
        _words.TextChanged += (_, _) => { if (Working != null) return; _run.IsEnabled = false; _soon.Stop(); _soon.Start(); };
        _words.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
            e.Handled = true;
            if (Working != null) return;
            if (_soon.IsEnabled) { _soon.Stop(); Parse(); } // the first Enter shows the steps, never runs what hasn't been seen
            else if (_plan?.Runs == true) Run();
        };
        Loaded += (_, _) => _words.Focus();
        Closed += (_, _) => _soon.Stop();
        Parse();
    }

    void Parse()
    {
        _changing = false;
        _name.Visibility = Visibility.Collapsed;
        Say("");
        _plan = _words.Text.Trim().Length == 0 ? null : DoIt.Parse(_words.Text, _files);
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
            if (_plan.Problem != null) { var p = Low(_plan.Problem); if (_plan.Unknown.Length == 0) p.Foreground = new SolidColorBrush(Theme.Current.Danger); _steps.Children.Add(p); }
            if (_plan is { By: { } by, Steps.Count: > 0 }) _steps.Children.Add(Low(L.T("Steps chosen by {0}", by)));
        }
        bool idle = Working == null;
        _run.IsEnabled = idle && _plan?.Runs == true;
        _change.Visibility = _save.Visibility = _plan is { Steps.Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        _save.IsEnabled = _run.IsEnabled;
        _change.IsEnabled = idle;
        // only for what the built-in words don't cover, and not with AI turned off
        _help.Visibility = _plan is { Unknown.Length: > 0 } && Assistant.Offered ? Visibility.Visible : Visibility.Collapsed;
    }

    static TextBlock Low(string text) { var t = Wrapped(text, 12.5, dim: true); t.Margin = new Thickness(0, 6, 0, 0); return t; }

    FrameworkElement Step(int i)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        if (_changing)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            if (i > 0) buttons.Children.Add(UiKit.Icon("\uE70E", L.T("Earlier"), () => Move(i, i - 1)));
            buttons.Children.Add(UiKit.Icon("\uE711", L.T("Leave out"), () => Move(i, -1)));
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
        var plan = await DoIt.AskModel(chat, _words.Text, _files, ct);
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
        if (_name.Visibility != Visibility.Visible)
        {
            _name.Text = string.Join(" ", _words.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) is var w && w.Length > 40 ? w[..40].Trim() : w;
            _name.Visibility = Visibility.Visible;
            _name.Focus();
            _name.SelectAll();
            Say(L.T("Name the recipe and press Save as recipe again"));
            return;
        }
        try { Say(L.T("Saved as the recipe {0}", DoIt.Save(_plan, _files, _name.Text).Name)); _name.Visibility = Visibility.Collapsed; }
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
    readonly CheckBox _hidden = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(16, 6, 16, 0) };
    Asking.Doc? _doc;

    public AskWindow(string file) : base(Sent.Document, L.T("Ask"), "", 700, 640)
    {
        _file = file;
        _words.TextWrapping = TextWrapping.Wrap;
        _words.MaxHeight = 90;
        _words.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _ask = Accent(L.T("Ask"), () => _ = Ask(_words.Text));
        _summary = UiKit.Btn(L.T("Short summary"), () => _ = Ask(null));
        _which = UiKit.Btn("", () => { SetupPanel.Visibility = SetupPanel.IsVisible ? Visibility.Collapsed : Visibility.Visible; });
        SetupPanel.Visibility = AssistForm.Ready ? Visibility.Collapsed : Visibility.Visible;
        _talk.Children.Add(Wrapped(L.T("Ask about this document, in any language. Answers come with the places they rest on; check what matters in the document itself."), 13, dim: true));

        var all = new DockPanel();
        void Add(FrameworkElement e, Dock d) { DockPanel.SetDock(e, d); all.Children.Add(e); }
        Add(TitleBar(L.T("Ask"), Path.GetFileName(file)), Dock.Top);
        var top = new WrapPanel { Margin = new Thickness(16, 2, 16, 4) };
        top.Children.Add(Spaced(_summary));
        top.Children.Add(Spaced(_which));
        Add(top, Dock.Top);
        Add(SetupPanel, Dock.Top);
        Add(Foot(_ask), Dock.Bottom);
        var question = new Border { Child = _words, Margin = new Thickness(16, 8, 16, 0) };
        Add(question, Dock.Bottom);
        Add(_hidden, Dock.Bottom);
        Add(Question, Dock.Bottom);
        _scroll = PdfEditors.Scroller(_talk);
        var box = new Border { Child = _scroll, Margin = new Thickness(16, 6, 16, 0), CornerRadius = new CornerRadius(10) };
        box.SetResourceReference(Border.BackgroundProperty, "Convertino.Canvas");
        all.Children.Add(box);
        Root.Child = all;
        _words.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { e.Handled = true; _ = Ask(_words.Text); } };
        _words.TextChanged += (_, _) => _ask.IsEnabled = Working == null && _words.Text.Trim().Length > 0;
        _ask.IsEnabled = false;
        _hidden.Checked += (_, _) => _doc = null;
        _hidden.Unchecked += (_, _) => _doc = null;
        Loaded += (_, _) => { _words.Focus(); _ = Secret(); };
        Chosen();
    }

    async Task Secret()
    {
        if (!Sheets.IsSheet(_file)) return;
        try { if (await Task.Run(() => Sheets.HiddenIn(_file).Said) is { Length: > 0 } said) DevHidden(said); }
        catch (Exception ex) { Log.Error("ask: hidden", ex); } // asking will say what is wrong with the file
    }

    internal void DevHidden(string said) { _hidden.Content = Wrapped(L.T("This file hides something: {0}. Use that too", said), 12.5); _hidden.Visibility = Visibility.Visible; }

    protected override void Chosen()
    {
        if (_which == null) return;
        _which.Content = L.T("Model: {0}", Form.Short);
    }

    async Task Ask(string? question)
    {
        question = question?.Trim();
        if (question?.Length == 0 || Working != null) return;
        await Work(question == null ? L.T("Reading and summing up…") : L.T("Looking for the answer…"), async (chat, progress, ct) =>
        {
            SetupPanel.Visibility = Visibility.Collapsed;
            _doc ??= await Asking.Open(_file, progress, ct, _hidden.IsChecked == true);
            progress(0);
            var doc = _doc;
            var r = question == null ? await Task.Run(() => Asking.Summary(doc, chat, Asking.Tongue, progress, ct), ct) : await Task.Run(() => Asking.Answer(doc, chat, question, progress, ct), ct);
            Add(question, r);
            if (question != null && _words.Text.Trim() == question) _words.Text = "";
            Say("");
        });
        _words.Focus();
    }

    void Add(string? question, Asking.Reply r)
    {
        if (_talk.Children is [TextBlock]) _talk.Children.Clear();
        var head = Wrapped(question ?? L.T("Short summary"), 13.5);
        head.FontWeight = FontWeights.SemiBold;
        var item = new StackPanel { Margin = new Thickness(0, 0, 0, 18), Children = { head, Plain(r.Text, 13.5) } };
        foreach (var (where, quote) in r.Quotes)
        {
            var q = Plain($"{where}: “{quote}”", 12, dim: true);
            var bar = new Border { Child = q, BorderThickness = new Thickness(2, 0, 0, 0), Padding = new Thickness(6, 0, 0, 0), Margin = new Thickness(0, 6, 0, 0) };
            bar.SetResourceReference(Border.BorderBrushProperty, "Convertino.Accent");
            item.Children.Add(bar);
        }
        void Line(string? text, bool red) { if (text is not { Length: > 0 }) return; var w = Wrapped(text, 12, dim: !red); if (red) w.Foreground = new SolidColorBrush(Theme.Current.Danger); w.Margin = new Thickness(0, 6, 0, 0); item.Children.Add(w); }
        Line(r.Note, r.Unsure != null);
        Line(r.Warning, true);
        Line(r.Read, false);
        if (r.Found)
        {
            var by = Wrapped(r.Foot, 11, dim: true);
            by.Margin = new Thickness(0, 6, 0, 6);
            item.Children.Add(by);
            var row = new WrapPanel();
            row.Children.Add(UiKit.Btn(L.T("Copy"), () => { Services.Clip.SetText(Asking.AsText(r)); Say(L.T("Copied")); }));
            foreach (var ext in new[] { "md", "txt" })
                row.Children.Add(UiKit.Btn(L.T("Save as {0}", ext == "md" ? "Markdown" : "TXT"), () =>
                {
                    try { Say(L.T("Saved: {0}", Path.GetFileName(Asking.Save(_file, question, r, ext: ext)))); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say(Jobs.Friendly(ex), true); }
                }));
            item.Children.Add(row);
        }
        _talk.Children.Add(item);
        Dispatcher.BeginInvoke(() => item.BringIntoView(), DispatcherPriority.Background);
    }

    /// <summary>Text that can be marked and copied, and nothing else: no links, no formatting out of the document.</summary>
    static TextBox Plain(string text, double size, bool dim = false)
    {
        var t = new TextBox { Text = text, FontSize = size, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0), Margin = new Thickness(-2, 4, 0, 0), IsTabStop = false };
        t.SetResourceReference(ForegroundProperty, dim ? "Convertino.SubText" : "Convertino.Text");
        return t;
    }

    protected override void Busy(bool on)
    {
        base.Busy(on);
        _summary.IsEnabled = !on;
        _hidden.IsEnabled = !on;
        _which.IsEnabled = !on;
        _ask.IsEnabled = !on && _words.Text.Trim().Length > 0;
    }

    internal void DevSetup(string? engine) { SetupPanel.Visibility = engine == null ? Visibility.Collapsed : Visibility.Visible; if (engine != null) DevEngine(engine); }
    internal void DevQuestion() => _ = Ask(L.T("Send the document's text to {0}?", "api.example.com"), Assistant.SaysWhat(Sent.Document, "api.example.com"), L.T("Send"), L.T("No"), null);
    internal void DevAdd(string? question, Asking.Reply r) => Add(question, r);
    internal Task DevAsk(string? question) => Ask(question);
}
