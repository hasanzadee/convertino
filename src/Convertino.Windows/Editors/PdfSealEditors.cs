using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Convertino.Services;
using Convertino.Ui;

namespace Convertino.Editors;

/// <summary>One of several things to choose from, with as much text as it needs.</summary>
sealed class ChoiceCard : Border
{
    readonly Action _chosen;
    bool _on;
    public bool On { get => _on; set { _on = value; Paint(); } }

    public ChoiceCard(string title, string? about, Action chosen)
    {
        _chosen = chosen;
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1.5);
        Padding = new Thickness(10, 7, 10, 7);
        Margin = new Thickness(0, 0, 0, 6);
        Cursor = Cursors.Hand;
        Focusable = true;
        var text = new StackPanel { Children = { PdfEditors.Text(title, 12.5, true) } };
        if (about != null) text.Children.Add(PdfEditors.Text(about, 11.5));
        Child = text;
        SetResourceReference(BackgroundProperty, "Convertino.Surface");
        MouseLeftButtonUp += (_, _) => _chosen();
        KeyDown += (_, e) => { if (e.Key is Key.Space or Key.Enter) { _chosen(); e.Handled = true; } };
        Paint();
    }

    void Paint() { if (_on) SetResourceReference(BorderBrushProperty, "Convertino.Accent"); else BorderBrush = PdfEditors.Edge; }
}

/// <summary>Signs with a certificate: the page on the left, what goes into the signature on the right.</summary>
sealed class CertSignEditor : PdfEditor
{
    readonly CertFile _file;
    readonly SignSurface _page;
    readonly PageBar _bar;
    readonly Grid _preview = new();
    readonly DockPanel _controls = new();
    readonly StackPanel _certs = new(), _typing = new(), _look = new(), _time = new();
    readonly WrapPanel _pictures = new();
    readonly TextBox _reason = PdfEditors.Box(""), _place = PdfEditors.Box(""), _server = PdfEditors.Box("");
    readonly CheckMark _visible = new(L.T("Show it on the page"), false), _words = new(L.T("With name and date"), true), _clock = new(L.T("Add a trusted time"), false);
    readonly TextBlock _status = PdfEditors.Text("", 12, true);
    readonly List<(Certs.Id Id, ChoiceCard Card)> _all = [];
    readonly List<(string? Name, ChoiceCard Card)> _fields = [];
    Certs.Id? _id;
    string? _field;
    byte[]? _picture;
    int _drawing;
    Task _drawn = Task.CompletedTask;

    static TextBlock Head(string s) { var t = PdfEditors.Text(s, 13, true); t.FontWeight = FontWeights.SemiBold; t.Margin = new Thickness(0, 10, 0, 6); return t; }
    static TextBlock Note(string s) { var t = PdfEditors.Text(s, 11.5); t.Margin = new Thickness(0, 2, 0, 6); return t; }
    static T Low<T>(T e, double top = 0) where T : FrameworkElement { e.Margin = new Thickness(0, top, 0, 6); return e; }

    public CertSignEditor(Job job, CertFile file, IReadOnlyList<X509Certificate2> store) : base(job)
    {
        _file = file;
        var book = new PdfPages.Book(file.Source);
        _page = new SignSurface { Book = book };
        _bar = new PageBar(book.Count);
        _bar.Changed += () => _page.Show(_bar.Page);
        _page.Show(0);

        foreach (var c in store) Offer(new Certs.Id(c, []));
        var side = new StackPanel { Margin = new Thickness(14, 4, 12, 12) };
        side.Children.Add(Head(L.T("Certificate")));
        side.Children.Add(_certs);
        side.Children.Add(UiKit.Row(UiKit.Btn(L.T("From a file…"), PickFile), UiKit.Btn(L.T("Make one…"), Make)));
        side.Children.Add(_typing);
        if (store.Count == 0) side.Children.Insert(2, Note(L.T("There is none on this computer that can sign. Take one from a file (.p12, .pfx), or make your own")));

        if (file.Facts.Empty.Count > 0)
        {
            side.Children.Add(Head(L.T("Where to sign")));
            void Field(string? name, string title) { var card = new ChoiceCard(title, null, () => Choose(name)); _fields.Add((name, card)); side.Children.Add(card); }
            Field(null, L.T("A new signature"));
            foreach (var f in file.Facts.Empty.Take(20)) Field(f, L.T("The field “{0}”", f));
            _fields[0].Card.On = true;
        }

        side.Children.Add(Head(L.T("What it says")));
        side.Children.Add(Note(L.T("Reason (if you like)")));
        side.Children.Add(Low(_reason));
        side.Children.Add(Note(L.T("Place (if you like)")));
        side.Children.Add(Low(_place));
        _reason.TextChanged += (_, _) => Redraw();
        _place.TextChanged += (_, _) => Redraw();
        _reason.MaxLength = _place.MaxLength = 200;

        side.Children.Add(Low(_visible, 8));
        Pictures();
        _look.Children.Add(_pictures);
        _look.Children.Add(Low(_words));
        _look.Margin = new Thickness(26, 0, 0, 4);
        _look.Visibility = Visibility.Collapsed;
        side.Children.Add(_look);
        _visible.Changed += on => { _look.Visibility = on ? Visibility.Visible : Visibility.Collapsed; Redraw(); };
        _words.Changed += on => { if (!on && _picture == null) _words.On = true; else Redraw(); };

        side.Children.Add(Low(_clock, 4));
        _time.Margin = new Thickness(26, 0, 0, 4);
        _time.Visibility = Visibility.Collapsed;
        _time.Children.Add(Note(L.T("Address of a time server (RFC 3161)")));
        _time.Children.Add(Low(_server));
        _time.Children.Add(Note(L.T("When you sign, this server gets a fingerprint of the signature and your internet address, not the document or your name")));
        side.Children.Add(_time);
        _clock.Changed += on => { _time.Visibility = on ? Visibility.Visible : Visibility.Collapsed; if (on) _server.Focus(); };

        var scroll = PdfEditors.Scroller(side);
        scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _preview.ColumnDefinitions.Add(new ColumnDefinition());
        _preview.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star), MaxWidth = 340 });
        var panel = new Border { Child = scroll };
        panel.SetResourceReference(Border.BackgroundProperty, "Convertino.Window");
        Grid.SetColumn(panel, 1);
        _preview.Children.Add(_page);
        _preview.Children.Add(panel);

        DockPanel.SetDock(_bar, Dock.Right);
        _controls.Children.Add(_bar);
        _controls.Children.Add(_status);
        _status.Margin = new Thickness(0, 0, 12, 0);
        _status.VerticalAlignment = VerticalAlignment.Center;
        Say();
        if (_all.Count > 0) Use(_all[0].Id);
    }

    void Say(string? s = null, bool bad = false)
    {
        _status.Text = s ?? (_file.Facts.Signed > 0 ? L.N(_file.Facts.Signed, "{0} signature is there already and stays valid", "{0} signatures are there already and stay valid") : L.T("The document isn't changed: the signature is added to a copy"));
        if (bad) _status.Foreground = new SolidColorBrush(UiKit.Hex("#E5484D")); else _status.SetResourceReference(TextBlock.ForegroundProperty, "Convertino.SubText");
    }

    // ---------- the certificate ----------

    void Offer(Certs.Id id)
    {
        var c = id.Cert;
        var card = new ChoiceCard(Certs.Name(c), Certs.Details(c), () => Use(id));
        _all.Add((id, card));
        _certs.Children.Add(card);
    }

    void Use(Certs.Id id)
    {
        _id = id;
        foreach (var (i, card) in _all) card.On = i == id;
        Say();
        Redraw();
    }

    void PickFile()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = $"{L.T("Certificates")}|*.p12;*.pfx" };
        if ((Shell is { IsVisible: true } ? d.ShowDialog(Shell) : d.ShowDialog()) == true) AskFor(d.FileName);
    }

    void AskFor(string file)
    {
        _typing.Children.Clear();
        var pw = PdfEditors.Secret();
        async void Open() { if (await TryOpen(file, pw.Password)) _typing.Children.Clear(); else { pw.SelectAll(); pw.Focus(); } }
        pw.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Open(); } };
        _typing.Children.Add(Note(L.T("Password of {0}", Path.GetFileName(file))));
        _typing.Children.Add(Low(pw));
        _typing.Children.Add(UiKit.Row(UiKit.Btn(L.T("Open"), Open)));
        pw.Loaded += (_, _) => pw.Focus();
    }

    async Task<bool> TryOpen(string file, string password)
    {
        try
        {
            var id = await Task.Run(() => Certs.FromFile(file, password));
            if (Certs.Problem(id.Cert) is { } bad) { id.Dispose(); Say(L.Saved(bad), true); return true; }
            if (_all.FirstOrDefault(a => a.Id.Cert.Thumbprint == id.Cert.Thumbprint).Id is { } known) { id.Dispose(); Use(known); return true; }
            Offer(id);
            Use(id);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say(L.Saved(ex.Message), true); return false; }
    }

    void Make()
    {
        _typing.Children.Clear();
        var name = PdfEditors.Box("");
        PasswordBox one = PdfEditors.Secret(), two = PdfEditors.Secret();
        name.MaxLength = 64;
        async void Create()
        {
            if (name.Text.Trim().Length == 0) { Say(L.T("Type the name that goes into it"), true); name.Focus(); return; }
            if (one.Password.Length == 0) { Say(L.T("Type a password first"), true); one.Focus(); return; }
            if (one.Password != two.Password) { Say(L.T("The two passwords are different"), true); two.Focus(); return; }
            var d = new Microsoft.Win32.SaveFileDialog { Filter = $"{L.T("Certificates")}|*.p12", DefaultExt = "p12", FileName = string.Concat(name.Text.Trim().Split(Path.GetInvalidFileNameChars())) };
            if ((Shell is { IsVisible: true } ? d.ShowDialog(Shell) : d.ShowDialog()) != true) return;
            try
            {
                File.Delete(d.FileName); // the dialog has asked about that
                var (n, p) = (name.Text, one.Password);
                await Task.Run(() => Certs.Create(n, p, d.FileName));
                if (await TryOpen(d.FileName, p)) _typing.Children.Clear();
            }
            catch (Exception ex) { Log.Error("new certificate", ex); Say(Jobs.Friendly(ex), true); }
        }
        _typing.Children.Add(Note(L.T("A self-made certificate shows that a file wasn't changed since you signed it. It doesn't prove who you are: others will see “not confirmed”")));
        _typing.Children.Add(Note(L.T("Your name")));
        _typing.Children.Add(Low(name));
        _typing.Children.Add(Note(L.T("A password for it")));
        _typing.Children.Add(Low(one));
        _typing.Children.Add(Note(L.T("The same password again")));
        _typing.Children.Add(Low(two));
        _typing.Children.Add(UiKit.Row(UiKit.Btn(L.T("Save as…"), Create)));
        name.Loaded += (_, _) => name.Focus();
    }

    // ---------- how it looks ----------

    void Choose(string? field)
    {
        _field = field;
        foreach (var (n, card) in _fields) card.On = n == field;
        _visible.Visibility = field == null ? Visibility.Visible : Visibility.Collapsed;
        Redraw();
    }

    void Pictures()
    {
        _pictures.Children.Clear();
        _pictures.Children.Add(UiKit.Btn(L.T("Picture…"), () => { if (PdfEditors.AskPicture(Shell) is { } f) _ = Pick(f); }));
        foreach (var f in Signatures.Recent().Take(4))
        {
            byte[] png;
            ImageSource pic;
            try { png = File.ReadAllBytes(f); pic = PdfEditors.Bitmap(png); } catch { continue; }
            var b = new Border { Child = new Image { Source = pic, Margin = new Thickness(4, 2, 4, 2) }, Width = 64, Height = 30, CornerRadius = new CornerRadius(7), Background = Brushes.White, Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand, ToolTip = L.T("Use again") };
            b.MouseLeftButtonUp += (_, _) => { _picture = png; Redraw(); };
            _pictures.Children.Add(b);
        }
    }

    async Task Pick(string file)
    {
        try { _picture = await Task.Run(() => Signatures.Prepare(file, Signatures.Opaque(file))); Redraw(); }
        catch (Exception ex) { Log.Error("signature", ex); Say(Jobs.Friendly(ex), true); }
    }

    SealLook Look() => new() { Reason = _reason.Text, Place = _place.Text, Visible = _visible.On && _field == null, Picture = _visible.On ? _picture : null, Text = _words.On, Field = _field, Page = _bar.Page + 1 };

    void Redraw() => _drawn = Drawn();
    async Task Drawn()
    {
        int me = ++_drawing;
        var look = Look();
        if (!look.Visible) { _page.Mark = null; _page.InvalidateVisual(); return; }
        await Task.Delay(120); // typing
        if (me != _drawing) return;
        var page = _page.ImageSize;
        bool first = _page.Mark == null;
        // three and a third times as wide as high: room for a picture and three or four lines
        const double shape = 10 / 3.0;
        double w = first ? Math.Min(page.Width * .42, 230) : _page.At.Width, h = w / shape;
        try
        {
            var png = await Seals.Preview(look, _id == null ? L.T("Your name") : Certs.Name(_id.Cert), w, h, 900);
            if (me != _drawing) return;
            _page.Mark = PdfEditors.Bitmap(png);
            if (first) _page.At = new Rect(page.Width * .95 - w, page.Height * .92 - h, w, h);
            _page.InvalidateVisual();
        }
        catch (Exception ex) { Log.Error("signature preview", ex); }
    }

    // ---------- the shell ----------

    public override Size Preferred => new(1040, 780);
    public override string Title => L.T("Sign with a certificate");
    public override string SaveLabel => L.T("Sign");
    public override string? ResetLabel => null;
    public override FrameworkElement Preview => _preview;
    public override FrameworkElement Controls => _controls;
    internal override Task Ready => Task.WhenAll(_page.Shown, _drawn);
    bool _open; // a snapshot closes a window that never was
    public override void Opened() => _open = true;
    public override void Closed() { if (_open) foreach (var (id, _) in _all) id.Dispose(); }

    public override void OnKey(KeyEventArgs e)
    {
        if (e.Key == Key.PageDown) { _bar.Page++; e.Handled = true; }
        else if (e.Key == Key.PageUp) { _bar.Page--; e.Handled = true; }
        else if (_page.Mark != null && _page.IsKeyboardFocused && e.Key is Key.Left or Key.Right or Key.Up or Key.Down && Keyboard.FocusedElement == _page)
        {
            _page.Move(_page.At.TopLeft + new Vector(e.Key == Key.Left ? -2 : e.Key == Key.Right ? 2 : 0, e.Key == Key.Up ? -2 : e.Key == Key.Down ? 2 : 0));
            e.Handled = true;
        }
    }

    protected override async Task Apply()
    {
        Stay = true;
        if (_id == null) { Say(L.T("Choose a certificate first"), true); return; }
        var look = Look();
        var page = _page.ImageSize;
        look.At = new RectD(_page.At.X / page.Width, _page.At.Y / page.Height, _page.At.Width / page.Width, _page.At.Height / page.Height);
        if (_clock.On)
        {
            try { Seals.ClockAt(look.Clock = _server.Text); }
            catch (ArgumentException ex) { Say(L.Saved(ex.Message), true); _server.Focus(); return; }
        }
        try { await Seals.Run(Job, _id, look, _file.Password); Stay = false; }
        catch (OperationCanceledException) { Say(); } // the PIN wasn't given
        catch (Exception ex) { Log.Error("sign with a certificate", ex); Say(Jobs.Friendly(ex), true); }
    }

    internal async Task DevUse(string p12, string password, string picture)
    {
        await TryOpen(p12, password);
        _visible.On = _clock.On = true;
        _server.Text = "timestamp.example.com";
        _reason.Text = "I agree with the document";
        await Pick(picture);
    }

    internal override void DevVariant() { Make(); _visible.On = _clock.On = false; }
}

/// <summary>Who signed, and whether it still holds.</summary>
sealed class CheckEditor : PdfEditor
{
    readonly Checked _found;
    readonly StackPanel _list = new() { Margin = new Thickness(16, 12, 16, 12) };
    readonly StackPanel _controls = new();
    readonly TextBlock _note = PdfEditors.Text("", 12);
    readonly Button _ask;
    IReadOnlyList<Seals.Seal> _seals;

    public CheckEditor(Job job, Checked found) : base(job)
    {
        _found = found;
        _seals = found.Seals;
        _ask = UiKit.Btn(L.T("Ask if they were withdrawn"), () => _ = Online());
        _ask.Margin = new Thickness(0, 8, 0, 0);
        _ask.HorizontalAlignment = HorizontalAlignment.Left;
        _note.Text = found.Hosts.Count == 0 ? L.T("Checked on this computer only. The certificates don't say whom to ask if they were withdrawn")
            : L.T("Checked on this computer only. To find out if a certificate was withdrawn, these servers have to be asked, and learn which one you are looking at: {0}", string.Join(", ", found.Hosts));
        _controls.Children.Add(_note);
        if (found.Hosts.Count > 0) _controls.Children.Add(_ask);
        Fill();
    }

    static string Colour(Seals.Tone t) => t switch { Seals.Tone.Good => "#2FA36B", Seals.Tone.Bad => "#E5484D", Seals.Tone.Warning => "#D98A00", _ => "#8A8A8A" };
    static Seals.Tone Of(Seals.Verdict v) => v switch { Seals.Verdict.Good => Seals.Tone.Good, Seals.Verdict.Unconfirmed => Seals.Tone.Warning, _ => Seals.Tone.Bad };

    static FrameworkElement Line(Seals.Tone tone, string text, double size, bool strong)
    {
        var mark = new TextBlock { Text = tone switch { Seals.Tone.Good => "\uE73E", Seals.Tone.Bad => "\uE711", Seals.Tone.Warning => "\uE7BA", _ => "\uE946" }, FontFamily = (FontFamily)Application.Current.Resources["Convertino.Icons"], FontSize = size, Foreground = new SolidColorBrush(UiKit.Hex(Colour(tone))), Margin = new Thickness(0, 2, 9, 0) };
        var words = PdfEditors.Text(text, size, true);
        if (strong) words.FontWeight = FontWeights.SemiBold;
        var d = new DockPanel { Margin = new Thickness(0, 0, 0, strong ? 8 : 5) };
        d.Children.Add(mark);
        d.Children.Add(words);
        return d;
    }

    void Fill()
    {
        _list.Children.Clear();
        if (_seals.Count == 0) _list.Children.Add(Line(Seals.Tone.Note, L.T("There is no digital signature in this PDF"), 13.5, true));
        foreach (var s in _seals)
        {
            var name = PdfEditors.Text(s.Signer.Length > 0 ? s.Signer : s.Name, 15, true);
            name.FontWeight = FontWeights.SemiBold;
            name.Margin = new Thickness(0, 0, 0, 6);
            var card = new StackPanel { Children = { name, Line(Of(s.Verdict), s.Headline, 13, true) } };
            foreach (var (tone, text) in s.Lines) card.Children.Add(Line(tone, text, 12, false));
            var b = new Border { Child = card, CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 12, 16, 10), Margin = new Thickness(0, 0, 0, 10), BorderThickness = new Thickness(1.5), BorderBrush = new SolidColorBrush(UiKit.Hex(Colour(Of(s.Verdict)))) };
            b.SetResourceReference(Border.BackgroundProperty, "Convertino.Surface");
            _list.Children.Add(b);
        }
    }

    async Task Online()
    {
        _ask.IsEnabled = false;
        var was = _note.Text;
        _note.Text = L.T("Asking…");
        try
        {
            _seals = await Task.Run(() => Seals.CheckFile(Job.Inputs[0], _found.Password, true));
            Fill();
            _note.Text = L.T("Asked: {0}", string.Join(", ", _found.Hosts));
            _ask.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) { Log.Error("check signatures", ex); _note.Text = was + "\n" + Jobs.Friendly(ex); _ask.IsEnabled = true; }
    }

    public override Size Preferred => new(720, 700);
    public override string Title => L.T("Digital signatures");
    public override string SaveLabel => L.T("Save report");
    public override string CancelLabel => L.T("Close");
    public override string? ResetLabel => null;
    FrameworkElement? _scroller;
    public override FrameworkElement Preview => _scroller ??= PdfEditors.Scroller(_list);
    public override FrameworkElement Controls => _controls;
    protected override Task Apply() { Seals.Save(Job, _seals); return Task.CompletedTask; }
}
