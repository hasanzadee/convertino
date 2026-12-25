using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Convertino.Services;
using Convertino.Ui;
using Path = System.IO.Path;

namespace Convertino.Editors;

/// <summary>The newer windows for PDFs: pages, signing with a certificate, checking signatures.</summary>
static class PdfMore
{
    /// <returns>Null: the password wasn't given.</returns>
    public static async Task<PdfEditor?> Make(string id, Job job)
    {
        switch (id)
        {
            case "pages":
            {
                var list = new List<PageSource>();
                foreach (var f in job.Inputs)
                {
                    if (await Unlock(f, pw => PageSource.Open(f, pw)) is not { } source) return null;
                    list.Add(source);
                }
                return new PagesEditor(job, new PageDeck(list));
            }
            case "certsign":
            {
                var f = job.Inputs[0];
                if (await Unlock(f, pw => new CertFile(PageSource.Open(f, pw, true), Seals.Look(f, pw), pw)) is not { } file) return null;
                var store = await Task.Run(Certs.FromStore);
                return new CertSignEditor(job, file, store);
            }
            default:
            {
                var f = job.Inputs[0];
                if (await Unlock(f, pw => new Checked(Seals.CheckFile(f, pw), Seals.Hosts(f, pw), pw)) is not { } found) return null;
                return new CheckEditor(job, found);
            }
        }
    }

    /// <summary>Opens it off the UI thread; asks for the password, as often as it takes, when it has one.</summary>
    public static async Task<T?> Unlock<T>(string file, Func<string?, T> open) where T : class
    {
        string? password = null;
        while (true)
        {
            try { return await Task.Run(() => open(password)); }
            catch (PdfPasswordException ex)
            {
                var win = new EditorWindow(new PasswordEditor(L.Saved(ex.Message), ex.Wrong), Path.GetFileName(file), new Size(560, 420));
                win.Show();
                win.Activate();
                password = await win.Result;
                if (password == null) return null;
            }
        }
    }

    public static async Task<string[]> AskFiles(TopLevel? owner, string name, bool many, params string[] endings)
    {
        if (owner == null) return [];
        var got = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = many,
            FileTypeFilter = [new FilePickerFileType(name) { Patterns = [.. endings.SelectMany(e => new[] { "*." + e, "*." + e.ToUpperInvariant() })], AppleUniformTypeIdentifiers = endings[0] == "pdf" ? ["com.adobe.pdf", "public.image"] : ["com.rsa.pkcs-12", "public.data"] }],
        });
        return [.. got.Select(g => g.TryGetLocalPath()).OfType<string>()];
    }

    /// <param name="a">Out folder, a PDF, a PDF with a form, a picture, a signature.</param>
    public static async Task DevShots(string[] a, List<string> log)
    {
        var size = Environment.GetEnvironmentVariable("CONVERTINO_PDF_SELFTEST_SIZE") is { } want ? Size.Parse(want) : new Size(1040, 720);
        Job New(string id, params string[] inputs) => new() { Inputs = inputs, Action = new PetalAction { Id = id, Label = id, Verb = id, Short = id, Run = _ => Task.CompletedTask } };
        // one window for real, to be used with the mouse and the keyboard by a test
        if (Environment.GetEnvironmentVariable("CONVERTINO_PDF_SELFTEST_OPEN") is { Length: > 0 } open)
        {
            var job = New(open, open == "pages" && a[1] != a[2] ? [a[1], a[2]] : [a[1]]);
            await PdfEditors.ById(open)!(job);
            log.Add($"{open}: {string.Join(" | ", job.Outputs)} · {job.Summary}");
            return;
        }
        async Task Try(string name, Func<Task<PdfEditor?>> make, Func<PdfEditor, Task>? use = null, bool save = true)
        {
            try
            {
                var ed = (await make())!;
                var win = new EditorWindow(ed, "document.pdf", new Size(Math.Min(size.Width, ed.Preferred.Width), Math.Min(size.Height, ed.Preferred.Height)));
                win.Show();
                await ed.Ready;
                await PdfEditors.Shot(win, $"{a[0]}/{name}-empty.png");
                if (use != null) await use(ed); else ed.DevPrepare();
                await ed.Ready;
                await PdfEditors.Shot(win, $"{a[0]}/{name}.png");
                ed.DevVariant();
                await ed.Ready;
                await PdfEditors.Shot(win, $"{a[0]}/{name}-other.png");
                if (save) log.Add($"{name}: {await ed.Save()}");
                win.Close();
            }
            catch (Exception ex) { log.Add($"{name} FAILED: {ex}"); }
        }
        await Try("pages", () => Make("pages", New("pages", a[1], a[2])));
        var p12 = Path.Combine(a[0], "dev.p12");
        File.Delete(p12);
        Certs.Create("Dev Tester", "selftest", p12);
        string? signed = null;
        // made-up certificates: the real ones of whoever runs this are nobody's business
        await Try("certsign", async () => new CertSignEditor(New("certsign", a[1]), await Task.Run(() => new CertFile(PageSource.Open(a[1], null, true), Seals.Look(a[1]), null)), [Certs.FromFile(p12, "selftest").Cert]),
            ed => ((CertSignEditor)ed).DevUse(p12, "selftest", a[4]), false);
        try
        {
            using var id = Certs.FromFile(p12, "selftest");
            var job = New("certsign", a[1]);
            await Seals.Run(job, id, new SealLook { Reason = "I agree with the document", Place = "Baku" });
            signed = job.Outputs[0];
            await Try("checksigs", () => Make("checksigs", New("checksigs", signed)));
        }
        catch (Exception ex) { log.Add($"checksigs FAILED: {ex}"); }
        finally { File.Delete(p12); if (signed != null) File.Delete(signed); }
    }
}

/// <summary>Asks for the password of a PDF; what Save returns is the password.</summary>
sealed class PasswordEditor : Editor
{
    readonly TextBox _box = PdfEditors.Secret();
    readonly Grid _preview = new();

    public PasswordEditor(string message, bool wrong)
    {
        var say = PdfEditors.Text(message, 13, true);
        say.Margin = new Thickness(0, 0, 0, 12);
        if (wrong) say.Foreground = Draw.B(Skin.Current.Danger);
        _box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = Shell?.DoSave(); } };
        _preview.Children.Add(new StackPanel { MaxWidth = 340, Margin = new Thickness(20), VerticalAlignment = VerticalAlignment.Center, Children = { say, _box } });
    }

    public override string Title => L.T("Password");
    public override string SaveLabel => L.T("Open");
    public override string? ResetLabel => null;
    public override Control Preview => _preview;
    public override Control Controls { get; } = PdfEditors.Text(L.T("It is only used to open the file, and not kept."));
    public override void Opened() => _box.Focus();
    public override Task<string?> Save() => Task.FromResult(_box.Text is { Length: > 0 } t ? t : null);
}

/// <summary>Paints the pages where the board says they are, and passes on what the mouse does.</summary>
sealed class PageTable : Control
{
    readonly PageBoard _board;
    readonly PageThumbs<Bitmap> _thumbs;
    public event Action? Opened, Scrolled;

    public PageTable(PageBoard board, PageThumbs<Bitmap> thumbs)
    {
        (_board, _thumbs) = (board, thumbs);
        ClipToBounds = true;
        Focusable = true;
        FocusAdorner = null;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        GotFocus += (_, _) => InvalidateVisual();
        LostFocus += (_, _) => InvalidateVisual();
    }

    protected override Size MeasureOverride(Size a) => new(0, 0);
    protected override Size ArrangeOverride(Size s) { _board.Resize(s.Width, s.Height); Scrolled?.Invoke(); return s; }

    FormattedText Words(string s, double size, IBrush b, double width, bool strong = false) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(TextElement.GetFontFamily(this), FontStyle.Normal, strong ? FontWeight.SemiBold : FontWeight.Normal), size, b)
        { MaxTextWidth = Math.Max(1, width), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };

    static void Middle(DrawingContext dc, FormattedText t, double x, double y, double width) => dc.DrawText(t, new Point(x + Math.Max(0, (width - t.Width) / 2), y));

    public override void Render(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
        var deck = _board.Deck;
        var skin = Skin.Current;
        var (from, to) = _board.Visible();
        IBrush accent = Draw.B(skin.AccentA), text = Draw.B(skin.Text), sub = Draw.B(skin.SubText), picked = Draw.B(Color.FromArgb(56, skin.AccentA.R, skin.AccentA.G, skin.AccentA.B));
        var edge = new Pen(PdfEditors.Edge, 1);
        bool many = deck.Sources.Count > 1;
        for (int i = from; i < to; i++)
        {
            var p = deck.Items[i];
            Rect cell = Draw.R(_board.Cell(i)).Deflate(new Thickness(4, 3)), paper = Draw.R(_board.Paper(i));
            if (deck.Selected.Contains(p.Id)) dc.DrawRectangle(picked, new Pen(accent, 1.5), cell, 9, 9);
            else if (i == deck.Caret && IsFocused) dc.DrawRectangle(null, new Pen(accent, 1, DashStyle.Dash), cell, 9, 9);
            dc.DrawRectangle(Brushes.White, edge, paper);
            if (_thumbs.Get(p) is { } pic)
            {
                double w = p.Turn is 90 or 270 ? paper.Height : paper.Width, h = p.Turn is 90 or 270 ? paper.Width : paper.Height;
                var mid = paper.Center;
                using (dc.PushTransform(Matrix.CreateTranslation(-mid.X, -mid.Y) * Matrix.CreateRotation(p.Turn * Math.PI / 180) * Matrix.CreateTranslation(mid.X, mid.Y)))
                    dc.DrawImage(pic, new Rect(mid.X - w / 2, mid.Y - h / 2, w, h));
            }
            else if (_thumbs.Failed(p)) { var q = Words("?", 28, Brushes.Gray, paper.Width); Middle(dc, q, paper.X, paper.Y + (paper.Height - q.Height) / 2, paper.Width); }
            double y = _board.Cell(i).Y + PageBoard.Pad + _board.Size + 3, room = cell.Width - 10;
            Middle(dc, Words($"{i + 1}", 12.5, text, room, true), cell.X + 5, y, room);
            var source = _board.From(i);
            if (source.Length == 0) continue;
            double dot = many ? 11 : 0;
            var words = Words(source, 11, sub, room - dot);
            double x = cell.X + 5 + Math.Max(0, (room - words.Width - dot) / 2);
            if (many) dc.DrawEllipse(Draw.B(Kit.Hex(PageBoard.Colour(p.Source))), null, new Point(x + 3.5, y + 24), 3.5, 3.5);
            dc.DrawText(words, new Point(x + dot, y + 16));
        }
        if (_board.Gap >= 0) dc.DrawRectangle(accent, null, Draw.R(_board.GapLine(_board.Gap)), 1.5, 1.5);
        if (_board.Band is { } band) dc.DrawRectangle(picked, new Pen(accent, 1), Draw.R(band));
        if (_board.Gap >= 0 && _board.Busy && deck.Selected.Count > 0)
        {
            dc.DrawRectangle(accent, null, new Rect(_board.X + 12, _board.Y + 10, 34, 22), 11, 11);
            Middle(dc, Words(deck.Selected.Count.ToString(), 12, Draw.B(skin.AccentText), 34, true), _board.X + 12, _board.Y + 13, 34);
        }
        _thumbs.Want(Enumerable.Range(from, to - from).Concat(Enumerable.Range(to, Math.Clamp(deck.Items.Count - to, 0, _board.Columns))).Select(i => deck.Items[i]));
    }

    static bool Adds(KeyModifiers m) => m.HasFlag(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();
        var p = e.GetPosition(this);
        e.Handled = true;
        if (e.ClickCount == 2 && _board.Hit(p.X, p.Y) >= 0) { Opened?.Invoke(); return; }
        _board.Down(p.X, p.Y, Adds(e.KeyModifiers), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        e.Pointer.Capture(this);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e) { var p = e.GetPosition(this); if (_board.Move(p.X, p.Y)) InvalidateVisual(); }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) { _board.Up(); e.Pointer.Capture(null); InvalidateVisual(); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { if (_board.Cancel()) InvalidateVisual(); }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (Adds(e.KeyModifiers)) _board.Size *= e.Delta.Y > 0 ? 1.12 : 1 / 1.12; else _board.Scroll -= e.Delta.Y * 90;
        e.Handled = true;
        Scrolled?.Invoke();
        InvalidateVisual();
    }
}

/// <summary>One page as large as fits, turned as it will be; white until its picture is there.</summary>
sealed class LargePage : Control
{
    PageItem? _page;
    Bitmap? _picture;

    public LargePage() => RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
    public void Show(PageItem? page, Bitmap? picture) { (_page, _picture) = (page, picture); InvalidateVisual(); }

    public override void Render(DrawingContext dc)
    {
        if (_page is not { } p) return;
        double k = Math.Min(Bounds.Width / Math.Max(1, p.ViewW), Bounds.Height / Math.Max(1, p.ViewH));
        var mid = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var at = new Rect(mid.X - p.W * k / 2, mid.Y - p.H * k / 2, p.W * k, p.H * k);
        using (dc.PushTransform(Matrix.CreateTranslation(-mid.X, -mid.Y) * Matrix.CreateRotation(p.Turn * Math.PI / 180) * Matrix.CreateTranslation(mid.X, mid.Y)))
        {
            dc.DrawRectangle(Brushes.White, null, at);
            if (_picture != null) dc.DrawImage(_picture, at);
        }
    }
}

sealed class PagesEditor : PdfEditor
{
    readonly PageDeck _deck;
    readonly PageBoard _board;
    readonly PageThumbs<Bitmap> _thumbs;
    readonly PageTable _table;
    readonly ScrollBar _bar = new() { Orientation = Orientation.Vertical, AllowAutoHide = false };
    readonly Grid _preview = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Background = Brushes.Transparent };
    readonly StackPanel _controls = new();
    readonly TextBlock _count = Kit.Label(""), _status = PdfEditors.Text("", 12, true);
    readonly Button _undo, _redo, _extract;
    readonly Slider _size;
    readonly WrapPanel _files = new() { Margin = new Thickness(0, 0, 0, 4) };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    // the large view of one page
    readonly Grid _large = new() { IsVisible = false, Background = Draw.B(Skin.Current.Window) };
    readonly LargePage _largePicture = new() { Margin = new Thickness(14, 14, 14, 30) };
    readonly TextBlock _largeText = PdfEditors.Text("", 12.5, true);
    CancellationTokenSource? _largeWork;
    PageItem? _shown;
    bool _sure, _setting;

    public PagesEditor(Job job, PageDeck deck) : base(job)
    {
        _deck = deck;
        _board = new PageBoard(deck);
        _thumbs = new(deck, PdfEditors.Bitmap, () => Dispatcher.UIThread.Post(() => _table!.InvalidateVisual(), DispatcherPriority.Background));
        _table = new PageTable(_board, _thumbs);
        _table.Opened += () => Large(_deck.Caret);
        // arranging isn't the time to change the bar beside it
        _table.Scrolled += () => Dispatcher.UIThread.Post(Bar);
        _bar.ValueChanged += (_, e) => { if (_setting) return; _board.Scroll = e.NewValue; _table.InvalidateVisual(); };
        Grid.SetColumn(_bar, 1);
        _largeText.HorizontalAlignment = HorizontalAlignment.Center;
        _largeText.VerticalAlignment = VerticalAlignment.Bottom;
        _largeText.Margin = new Thickness(12, 0, 12, 6);
        _large.Children.Add(_largePicture);
        _large.Children.Add(_largeText);
        _large.PointerReleased += (_, _) => Small();
        Grid.SetColumnSpan(_large, 2);
        _preview.Children.AddRange([_table, _bar, _large]);

        var key = OperatingSystem.IsMacOS() ? "⌘" : "Ctrl+";
        _undo = Kit.Icon("undo", L.T("Undo") + $" ({key}Z)", _deck.Undo);
        _redo = Kit.Icon("redo", L.T("Redo") + $" ({key}{(OperatingSystem.IsMacOS() ? "⇧Z" : "Y")})", _deck.Redo);
        _extract = Kit.Btn(L.T("Save selected"), () => _ = Extract());
        ToolTip.SetTip(_extract, L.T("The selected pages as a PDF of their own"));
        _size = Kit.Slider(PageBoard.Smallest, PageBoard.Largest, _board.Size, v => { if (_setting) return; _board.Size = v; Bar(); _table.InvalidateVisual(); }, 90);
        ToolTip.SetTip(_size, L.T("Size of the pages here"));
        var left = Kit.Icon("rotate", L.T("Turn left") + " (Shift+R)", () => _deck.Rotate(-90));
        // the same sign, mirrored for the other way round
        ((Control)left.Content!).RenderTransform = new ScaleTransform(-1, 1);
        _controls.Children.Add(PdfEditors.Wrap(_undo, _redo, left, Kit.Icon("rotate", L.T("Turn right") + " (R)", () => _deck.Rotate(90)),
            Kit.Icon("copy", L.T("Duplicate") + $" ({key}D)", _deck.Duplicate), Kit.Icon("trash", L.T("Delete") + " (Del)", _deck.Delete),
            Kit.Btn(L.T("Add file…"), () => _ = Ask()), Kit.Btn(L.T("Blank page"), () => _deck.InsertBlank(_deck.InsertAt)), _extract, _size, _count));
        _controls.Children.Add(_files);
        _controls.Children.Add(_status);

        DragDrop.SetAllowDrop(_preview, true);
        _preview.AddHandler(DragDrop.DragOverEvent, (_, e) => { var p = e.GetPosition(_table); bool ok = Dropped(e).Count > 0; e.DragEffects = ok ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; _board.Over(p.X, p.Y, ok); _table.InvalidateVisual(); });
        _preview.AddHandler(DragDrop.DragLeaveEvent, (_, _) => { _board.Over(0, 0, false); _table.InvalidateVisual(); });
        _preview.AddHandler(DragDrop.DropEvent, (_, e) => { var p = e.GetPosition(_table); int at = _board.GapAt(p.X, p.Y); _board.Over(0, 0, false); e.Handled = true; _ = Add(Dropped(e), at); });
        _timer.Tick += (_, _) => { if (_board.Tick()) { Bar(); _table.InvalidateVisual(); } };
        _deck.Changed += Update;
        Update();
    }

    static List<string> Dropped(DragEventArgs e) => e.DataTransfer.TryGetFiles() is { } f ? [.. f.Select(x => x.TryGetLocalPath()).OfType<string>().Where(x => Kinds.Of(x) is Kind.Pdf or Kind.Image)] : [];

    void Update()
    {
        _sure = false;
        _undo.IsEnabled = _deck.CanUndo;
        _redo.IsEnabled = _deck.CanRedo;
        _extract.IsEnabled = _deck.Selected.Count > 0;
        _count.Text = _board.Count;
        Say(_deck.Warning ?? "");
        _files.Children.Clear();
        if (_deck.Sources.Count > 1)
            for (int i = 0; i < _deck.Sources.Count; i++)
            {
                var name = PdfEditors.Text(_deck.Sources[i].Name, 11.5);
                name.TextWrapping = TextWrapping.NoWrap;
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                name.MaxWidth = 220;
                _files.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 2), Children = { new Ellipse { Width = 8, Height = 8, Fill = Draw.B(Kit.Hex(PageBoard.Colour(i))), Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center }, name } });
            }
        _files.IsVisible = _files.Children.Count > 0;
        if (!_board.Busy) _board.Reveal();
        Bar();
        _table.InvalidateVisual();
        if (_large.IsVisible && _shown != null && !_deck.Items.Contains(_shown)) { if (_deck.Items.Count > 0) Large(_deck.Caret); else Small(); }
    }

    void Say(string s, bool bad = false)
    {
        _status.Text = s;
        _status.IsVisible = s.Length > 0;
        _status.Foreground = Draw.B(bad ? Skin.Current.Danger : Skin.Current.Text);
    }

    void Bar()
    {
        _setting = true;
        _bar.Maximum = _board.MaxScroll;
        _bar.ViewportSize = _board.Height;
        _bar.SmallChange = 40;
        _bar.LargeChange = _board.Height * .9;
        _bar.Value = _board.Scroll;
        _bar.IsVisible = _board.MaxScroll > 0;
        _size.Value = _board.Size;
        _setting = false;
    }

    // ---------- the large view ----------

    async void Large(int i)
    {
        if (i < 0 || i >= _deck.Items.Count) return;
        _largeWork?.Cancel();
        var stop = _largeWork = new();
        var p = _shown = _deck.Items[i];
        _large.IsVisible = true;
        _largeText.Text = $"{i + 1} / {_deck.Items.Count}" + (_board.From(i) is { Length: > 0 } f ? " · " + f : "");
        _largePicture.Show(p, _thumbs.Get(p));
        if (p.Blank) return;
        try
        {
            var png = await _thumbs.Png(p, 1600, stop.Token);
            var pic = await Task.Run(() => PdfEditors.Bitmap(png));
            if (!stop.IsCancellationRequested) _largePicture.Show(p, pic);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("pdf page", ex); }
    }

    void Small() { _largeWork?.Cancel(); _shown = null; _large.IsVisible = false; _largePicture.Show(null, null); _table.Focus(); _table.InvalidateVisual(); }

    // ---------- more pages ----------

    async Task Ask() => await Add(await PdfMore.AskFiles(Shell, L.T("PDFs and pictures"), true, "pdf", "png", "jpg", "jpeg", "webp", "bmp", "tif", "tiff", "gif", "heic"), _deck.InsertAt);

    async Task Add(IReadOnlyList<string> files, int at)
    {
        foreach (var f in files)
        {
            int had = _deck.Items.Count;
            try
            {
                if (Kinds.Of(f) == Kind.Image) _deck.InsertPicture(at, f);
                else if (await PdfMore.Unlock(f, pw => PageSource.Open(f, pw)) is { } s) _deck.InsertPdf(at, s);
            }
            catch (Exception ex) { Log.Error("pages, add", ex); Say($"{Path.GetFileName(f)}: {Jobs.Friendly(ex)}", true); return; }
            at += _deck.Items.Count - had;
        }
        _table.Focus();
    }

    async Task Extract()
    {
        _extract.IsEnabled = false;
        try
        {
            await _deck.Extract(Job);
            Say(L.T("Saved: {0}", Path.GetFileName(Job.Outputs[0])));
        }
        catch (Exception ex) { Log.Error("pages, extract", ex); Say(Jobs.Friendly(ex), true); }
        _extract.IsEnabled = _deck.Selected.Count > 0;
    }

    // ---------- the shell ----------

    public override Size Preferred => new(1040, 780);
    public override string Title => L.T("Pages");
    public override Control Preview => _preview;
    public override Control Controls => _controls;
    public override void Reset() { Small(); _deck.Reset(); }
    public override void Opened() { _timer.Start(); _table.Focus(); }
    public override void Closed() { _timer.Stop(); _largeWork?.Cancel(); _thumbs.Dispose(); }

    public override bool Escape()
    {
        if (_large.IsVisible) { Small(); return true; }
        if (_board.Cancel()) { _table.InvalidateVisual(); return true; }
        return false;
    }

    public override bool Leave()
    {
        if (!_deck.Edited || _sure) return true;
        Say(L.T("The changes aren't saved. Close once more to leave without saving"), true);
        _sure = true;
        return false;
    }

    public override void OnKey(KeyEventArgs e)
    {
        // a button that has the focus keeps Space and Enter, the slider its arrows
        var focus = Shell?.FocusManager?.GetFocusedElement();
        if (focus is Button && e.Key is Key.Space or Key.Enter && focus is Button || focus is Slider) return;
        var key = e.Key;
        var mods = e.KeyModifiers;
        if (_large.IsVisible)
        {
            int step = key is Key.Left or Key.Up or Key.PageUp ? -1 : key is Key.Right or Key.Down or Key.PageDown ? 1 : 0;
            if (step != 0) { _deck.Click(Math.Clamp(_deck.Caret + step, 0, _deck.Items.Count - 1), false, false); Large(_deck.Caret); e.Handled = true; return; }
            if (key is Key.Space or Key.Enter) { Small(); e.Handled = true; return; }
        }
        else if (key is Key.Enter && mods == KeyModifiers.None) { Large(_deck.Caret); e.Handled = true; return; }
        else if (key is Key.Space) { _deck.Click(_deck.Caret, true, false); e.Handled = true; return; }
        else if (key is Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract) { _board.Size *= key is Key.OemPlus or Key.Add ? 1.15 : 1 / 1.15; Bar(); _table.InvalidateVisual(); e.Handled = true; return; }
        if (_deck.Key(key.ToString(), Shortcut(e), mods.HasFlag(KeyModifiers.Shift), mods.HasFlag(KeyModifiers.Alt), _board.Columns, _board.Rows))
        {
            e.Handled = true;
            if (_large.IsVisible) Large(_deck.Caret); else if (!_table.IsFocused) _table.Focus();
        }
    }

    protected override async Task Apply()
    {
        Stay = false;
        try { await _deck.Save(Job, p => Dispatcher.UIThread.Post(() => Say(L.T("Saving…") + $" {p:P0}"))); }
        catch (Exception ex) { Stay = true; Log.Error("pages", ex); Say(Jobs.Friendly(ex), true); }
    }

    // ---------- dev ----------

    internal override Task Ready => Settled();
    async Task Settled()
    {
        var some = _deck.Items.Take(30).Where(p => !p.Blank).ToList();
        for (int i = 0; i < 150 && some.Any(p => _thumbs.Get(p) == null && !_thumbs.Failed(p)); i++) { _thumbs.Want(some); await Task.Delay(100); }
        _table.InvalidateVisual();
    }

    internal override void DevPrepare()
    {
        _deck.Click(0, false, false); _deck.Rotate(90);
        _deck.InsertBlank(1);
        _deck.Click(2, false, false); _deck.Click(3, true, false);
    }

    internal override void DevVariant() { _deck.Click(0, false, false); Large(0); }
}
