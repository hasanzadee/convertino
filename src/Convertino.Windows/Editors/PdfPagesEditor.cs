using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Convertino.Services;
using Convertino.Ui;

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
                    if (await Unlock(f, job, pw => PageSource.Open(f, pw)) is not { } source) return null;
                    list.Add(source);
                }
                return new PagesEditor(job, new PageDeck(list));
            }
            case "certsign":
            {
                var f = job.Inputs[0];
                if (await Unlock(f, job, pw => new CertFile(PageSource.Open(f, pw, true), Seals.Look(f, pw), pw)) is not { } file) return null;
                var store = await Task.Run(Certs.FromStore);
                return new CertSignEditor(job, file, store);
            }
            default:
            {
                var f = job.Inputs[0];
                if (await Unlock(f, job, pw => new Checked(Seals.CheckFile(f, pw), Seals.Hosts(f, pw), pw)) is not { } found) return null;
                return new CheckEditor(job, found);
            }
        }
    }

    /// <summary>Opens it off the UI thread; asks for the password, as often as it takes, when it has one.</summary>
    public static async Task<T?> Unlock<T>(string file, Job job, Func<string?, T> open) where T : class
    {
        string? password = null;
        while (true)
        {
            try { return await Task.Run(() => open(password)); }
            catch (PdfPasswordException ex)
            {
                var ask = new PasswordEditor(L.Saved(ex.Message), ex.Wrong);
                var shell = new EditorShell(ask, Path.GetFileName(file), new Size(560, 420));
                shell.ShowNear(new Native.POINT(job.Where.X, job.Where.Y));
                password = await shell.Result;
                if (password == null) return null;
            }
        }
    }

    public static async Task DevShots(string outDir, string[] files, Size size, List<string> log)
    {
        Job New(string id, params string[] inputs) => new() { Inputs = inputs, Action = new PetalAction { Id = id, Label = id, Verb = id, Short = id, Run = _ => Task.CompletedTask } };
        async Task Try(string name, Func<Task<PdfEditor?>> make, Func<PdfEditor, Task>? use = null, bool save = true)
        {
            try
            {
                var ed = (await make())!;
                await ed.Ready;
                PdfEditors.Shot(ed, size, $"{outDir}/{name}-empty.png");
                if (use != null) await use(ed);
                else ed.DevPrepare();
                await ed.Ready;
                PdfEditors.Shot(ed, size, $"{outDir}/{name}.png");
                ed.DevVariant();
                await ed.Ready;
                PdfEditors.Shot(ed, size, $"{outDir}/{name}-other.png");
                if (save) log.Add($"{name}: {await ed.Save()}");
            }
            catch (Exception ex) { log.Add($"{name} FAILED: {ex}"); }
        }
        PdfEditors.Shot(new PasswordEditor(L.T("Wrong password"), true), new Size(Math.Min(size.Width, 560), Math.Min(size.Height, 420)), $"{outDir}/ask-password.png");
        await Try("pages", () => Make("pages", New("pages", files[0], files[1])));
        var p12 = Path.Combine(outDir, "dev.p12");
        File.Delete(p12);
        Certs.Create("Dev Tester", "selftest", p12);
        using var id = Certs.FromFile(p12, "selftest");
        string? signed = null;
        // made-up certificates: the real ones of whoever runs this are nobody's business
        await Try("certsign", async () => new CertSignEditor(New("certsign", files[0]), await Task.Run(() => new CertFile(PageSource.Open(files[0], null, true), Seals.Look(files[0]), null)), [Certs.FromFile(p12, "selftest").Cert]),
            async ed => { await ((CertSignEditor)ed).DevUse(p12, "selftest", files[3]); }, false);
        try
        {
            var job = New("certsign", files[0]);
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
    readonly PasswordBox _box = PdfEditors.Secret();
    readonly Grid _preview = new();

    public PasswordEditor(string message, bool wrong)
    {
        var say = PdfEditors.Text(message, 13, true);
        say.Margin = new Thickness(0, 0, 0, 12);
        if (wrong) say.Foreground = new SolidColorBrush(UiKit.Hex("#E5484D"));
        _box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = Shell?.DoSave(); } };
        _box.Loaded += (_, _) => _box.Focus();
        _preview.Children.Add(new StackPanel { MaxWidth = 340, Margin = new Thickness(20), VerticalAlignment = VerticalAlignment.Center, Children = { say, _box } });
    }

    public override string Title => L.T("Password");
    public override string SaveLabel => L.T("Open");
    public override string? ResetLabel => null;
    public override FrameworkElement Preview => _preview;
    public override FrameworkElement Controls { get; } = PdfEditors.Text(L.T("It is only used to open the file, and not kept."));
    public override Task<string?> Save() => Task.FromResult(_box.Password.Length > 0 ? _box.Password : null);
}

/// <summary>Paints the pages where the board says they are, and passes on what the mouse does.</summary>
sealed class PageTable : FrameworkElement
{
    readonly PageBoard _board;
    readonly PageThumbs<BitmapSource> _thumbs;
    public event Action? Opened, Scrolled;

    public PageTable(PageBoard board, PageThumbs<BitmapSource> thumbs)
    {
        (_board, _thumbs) = (board, thumbs);
        ClipToBounds = true;
        Focusable = true;
        FocusVisualStyle = null;
        // every page is drawn small: smoothly, please
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    protected override Size MeasureOverride(Size a) => new(0, 0);
    protected override Size ArrangeOverride(Size s) { _board.Resize(s.Width, s.Height); Scrolled?.Invoke(); return s; }

    static Brush B(string key) => (Brush)Application.Current.Resources["Convertino." + key];
    static Rect R(RectD r) => new(r.X, r.Y, r.Width, r.Height);

    FormattedText Words(string s, double size, Brush b, double width, bool strong = false)
    {
        var t = new FormattedText(s, L.Culture, FlowDirection.LeftToRight, new Typeface((FontFamily)Application.Current.Resources["Convertino.Font"], FontStyles.Normal, strong ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        { MaxTextWidth = Math.Max(1, width), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center };
        return t;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var deck = _board.Deck;
        var (from, to) = _board.Visible();
        Brush accent = B("Accent"), text = B("Text"), sub = B("SubText");
        var picked = accent.Clone();
        picked.Opacity = .22;
        var edge = new Pen(PdfEditors.Edge, 1);
        bool many = deck.Sources.Count > 1;
        for (int i = from; i < to; i++)
        {
            var p = deck.Items[i];
            Rect cell = R(_board.Cell(i)), paper = R(_board.Paper(i));
            cell.Inflate(-4, -3);
            if (deck.Selected.Contains(p.Id)) dc.DrawRoundedRectangle(picked, new Pen(accent, 1.5), cell, 9, 9);
            else if (i == deck.Caret && IsKeyboardFocused) dc.DrawRoundedRectangle(null, new Pen(accent, 1) { DashStyle = DashStyles.Dash }, cell, 9, 9);
            dc.DrawRectangle(Brushes.White, edge, paper);
            if (_thumbs.Get(p) is { } pic)
            {
                double w = p.Turn is 90 or 270 ? paper.Height : paper.Width, h = p.Turn is 90 or 270 ? paper.Width : paper.Height;
                var mid = new Point(paper.X + paper.Width / 2, paper.Y + paper.Height / 2);
                dc.PushTransform(new RotateTransform(p.Turn, mid.X, mid.Y));
                dc.DrawImage(pic, new Rect(mid.X - w / 2, mid.Y - h / 2, w, h));
                dc.Pop();
            }
            else if (_thumbs.Failed(p)) { var q = Words("?", 28, Brushes.Gray, paper.Width); dc.DrawText(q, new Point(paper.X, paper.Y + (paper.Height - q.Height) / 2)); }
            double y = _board.Cell(i).Y + PageBoard.Pad + _board.Size + 3, room = cell.Width - 10;
            dc.DrawText(Words($"{i + 1}", 12.5, text, room, true), new Point(cell.X + 5, y));
            var source = _board.From(i);
            if (source.Length == 0) continue;
            double dot = many ? 11 : 0;
            var words = Words(source, 11, sub, room - dot);
            if (many)
            {
                double x = cell.X + 5 + (room - words.Width - dot) / 2;
                dc.DrawEllipse(new SolidColorBrush(UiKit.Hex(PageBoard.Colour(p.Source))), null, new Point(x + 3.5, y + 24), 3.5, 3.5);
            }
            dc.DrawText(words, new Point(cell.X + 5 + dot, y + 16));
        }
        if (_board.Gap >= 0) dc.DrawRoundedRectangle(accent, null, R(_board.GapLine(_board.Gap)), 1.5, 1.5);
        if (_board.Band is { } band) dc.DrawRectangle(picked, new Pen(accent, 1), R(band));
        if (_board.Gap >= 0 && _board.Busy && deck.Selected.Count > 0)
        {
            var n = Words(deck.Selected.Count.ToString(), 12, B("AccentText"), 60, true);
            dc.DrawRoundedRectangle(accent, null, new Rect(_board.X + 12, _board.Y + 10, 34, 22), 11, 11);
            dc.DrawText(n, new Point(_board.X - 1, _board.Y + 13));
        }
        _thumbs.Want(Enumerable.Range(from, to - from).Concat(Enumerable.Range(to, Math.Clamp(deck.Items.Count - to, 0, _board.Columns))).Select(i => deck.Items[i]));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        var p = e.GetPosition(this);
        if (e.ClickCount == 2 && _board.Hit(p.X, p.Y) >= 0) { Opened?.Invoke(); e.Handled = true; return; }
        _board.Down(p.X, p.Y, Keyboard.Modifiers.HasFlag(ModifierKeys.Control), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        CaptureMouse();
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e) { var p = e.GetPosition(this); if (_board.Move(p.X, p.Y)) InvalidateVisual(); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { _board.Up(); ReleaseMouseCapture(); InvalidateVisual(); }
    protected override void OnLostMouseCapture(MouseEventArgs e) { if (_board.Cancel()) InvalidateVisual(); }
    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) _board.Size *= e.Delta > 0 ? 1.12 : 1 / 1.12; else _board.Scroll -= e.Delta * .8;
        e.Handled = true;
        Scrolled?.Invoke();
        InvalidateVisual();
    }
}

sealed class PagesEditor : PdfEditor
{
    readonly PageDeck _deck;
    readonly PageBoard _board;
    readonly PageThumbs<BitmapSource> _thumbs;
    readonly PageTable _table;
    readonly ScrollBar _bar = new() { Orientation = System.Windows.Controls.Orientation.Vertical, Style = PdfEditors.ThinBar.Value };
    readonly Grid _preview = new() { AllowDrop = true, Background = Brushes.Transparent };
    readonly StackPanel _controls = new();
    readonly TextBlock _count = UiKit.Label(""), _status = PdfEditors.Text("", 12, true);
    readonly Button _undo, _redo, _extract;
    readonly Slider _size;
    readonly WrapPanel _files = new() { Margin = new Thickness(0, 0, 0, 2) };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    // the large view of one page
    readonly Grid _large = new() { Visibility = Visibility.Collapsed };
    readonly Image _largePicture = new() { Stretch = Stretch.Uniform };
    readonly TextBlock _largeText = PdfEditors.Text("", 12.5, true);
    CancellationTokenSource? _largeWork;
    bool _sure, _setting;

    public PagesEditor(Job job, PageDeck deck) : base(job)
    {
        _deck = deck;
        _board = new PageBoard(deck);
        _thumbs = new(deck, PdfEditors.Bitmap, () => _preview.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { _table!.InvalidateVisual(); }));
        _table = new PageTable(_board, _thumbs);
        _table.Opened += () => Large(_deck.Caret);
        _table.Scrolled += Bar;
        _bar.ValueChanged += (_, e) => { if (_setting) return; _board.Scroll = e.NewValue; _table.InvalidateVisual(); };
        _preview.ColumnDefinitions.Add(new ColumnDefinition());
        _preview.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_bar, 1);
        _preview.Children.Add(_table);
        _preview.Children.Add(_bar);
        _large.SetResourceReference(Panel.BackgroundProperty, "Convertino.Window");
        _largeText.HorizontalAlignment = HorizontalAlignment.Center;
        _largeText.VerticalAlignment = VerticalAlignment.Bottom;
        _largeText.Margin = new Thickness(12, 0, 12, 6);
        _largePicture.Margin = new Thickness(14, 14, 14, 30);
        _large.Children.Add(_largePicture);
        _large.Children.Add(_largeText);
        _large.MouseLeftButtonUp += (_, _) => Small();
        Grid.SetColumnSpan(_large, 2);
        _preview.Children.Add(_large);

        _undo = UiKit.Icon("\uE7A7", L.T("Undo") + " (Ctrl+Z)", _deck.Undo);
        _redo = UiKit.Icon("\uE7A6", L.T("Redo") + " (Ctrl+Y)", _deck.Redo);
        _extract = UiKit.Btn(L.T("Save selected"), () => _ = Extract());
        _extract.ToolTip = L.T("The selected pages as a PDF of their own");
        _size = UiKit.Slider(PageBoard.Smallest, PageBoard.Largest, _board.Size, v => { if (_setting) return; _board.Size = v; Bar(); _table.InvalidateVisual(); }, 90);
        _size.ToolTip = L.T("Size of the pages here");
        _size.Margin = new Thickness(0, 0, 10, 0);
        var row = UiKit.Row(_undo, _redo,
            UiKit.Icon("\uE7AD", L.T("Turn left") + " (Shift+R)", () => _deck.Rotate(-90)), UiKit.Icon("\uE7AD", L.T("Turn right") + " (R)", () => _deck.Rotate(90)),
            UiKit.Icon("\uE8C8", L.T("Duplicate") + " (Ctrl+D)", _deck.Duplicate), UiKit.Icon("\uE74D", L.T("Delete") + " (Del)", _deck.Delete),
            UiKit.Btn(L.T("Add file…"), Ask), UiKit.Btn(L.T("Blank page"), () => _deck.InsertBlank(_deck.InsertAt)), _extract, _size, _count);
        // the same glyph, mirrored for the other way round
        var left = (Button)((WrapPanel)row).Children[2];
        left.RenderTransformOrigin = new Point(.5, .5);
        left.RenderTransform = new ScaleTransform(-1, 1);
        foreach (FrameworkElement f in ((WrapPanel)row).Children) if (f is Button) f.Margin = new Thickness(0, 0, f.Margin.Right, 4);
        _controls.Children.Add(row);
        _controls.Children.Add(_files);
        _controls.Children.Add(_status);

        _preview.DragOver += (_, e) => { var p = e.GetPosition(_table); bool ok = Dropped(e).Count > 0; e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; _board.Over(p.X, p.Y, ok); _table.InvalidateVisual(); };
        _preview.DragLeave += (_, _) => { _board.Over(0, 0, false); _table.InvalidateVisual(); };
        _preview.Drop += (_, e) => { var p = e.GetPosition(_table); int at = _board.GapAt(p.X, p.Y); _board.Over(0, 0, false); e.Handled = true; _ = Add(Dropped(e), at); };
        _timer.Tick += (_, _) => { if (_board.Tick()) { Bar(); _table.InvalidateVisual(); } };
        _deck.Changed += Update;
        Update();
    }

    static List<string> Dropped(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] f ? [.. f.Where(x => Kinds.Of(x) is Kind.Pdf or Kind.Image)] : [];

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
                _files.Children.Add(new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 2), Children = { new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(UiKit.Hex(PageBoard.Colour(i))), Margin = new Thickness(0, 0, 5, 0) }, name } });
            }
        _files.Visibility = _files.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!_board.Busy) _board.Reveal();
        Bar();
        _table?.InvalidateVisual();
        if (_large.IsVisible && _shown != null && !_deck.Items.Contains(_shown)) { if (_deck.Items.Count > 0) Large(_deck.Caret); else Small(); }
    }

    void Say(string s, bool bad = false)
    {
        _status.Text = s;
        _status.Visibility = s.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (bad) _status.Foreground = new SolidColorBrush(UiKit.Hex("#E5484D")); else _status.SetResourceReference(TextBlock.ForegroundProperty, "Convertino.Text");
    }

    void Bar()
    {
        _setting = true;
        _bar.Maximum = _board.MaxScroll;
        _bar.ViewportSize = _board.Height;
        _bar.SmallChange = 40;
        _bar.LargeChange = _board.Height * .9;
        _bar.Value = _board.Scroll;
        _bar.Visibility = _board.MaxScroll > 0 ? Visibility.Visible : Visibility.Hidden;
        _size.Value = _board.Size;
        _setting = false;
    }

    // ---------- the large view ----------

    PageItem? _shown;

    async void Large(int i)
    {
        if (i < 0 || i >= _deck.Items.Count) return;
        _largeWork?.Cancel();
        var stop = _largeWork = new();
        var p = _shown = _deck.Items[i];
        _large.Visibility = Visibility.Visible;
        _largeText.Text = $"{i + 1} / {_deck.Items.Count}" + (_board.From(i) is { Length: > 0 } f ? " · " + f : "");
        _largePicture.LayoutTransform = new RotateTransform(p.Turn);
        _largePicture.Source = p.Blank ? Paper(p) : (ImageSource?)_thumbs.Get(p) ?? Paper(p);
        if (p.Blank) return;
        try
        {
            var png = await _thumbs.Png(p, 1600, stop.Token);
            var pic = await Task.Run(() => PdfEditors.Bitmap(png));
            if (!stop.IsCancellationRequested) _largePicture.Source = pic;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("pdf page", ex); }
    }

    /// <summary>A white page of the right shape.</summary>
    static DrawingImage Paper(PageItem p) => new(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, p.W, p.H))));

    void Small() { _largeWork?.Cancel(); _shown = null; _large.Visibility = Visibility.Collapsed; _largePicture.Source = null; _table.Focus(); _table.InvalidateVisual(); }

    // ---------- more pages ----------

    void Ask()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Filter = $"{L.T("PDFs and pictures")}|*.pdf;*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.tif;*.tiff;*.gif;*.heic" };
        if ((Shell is { IsVisible: true } ? d.ShowDialog(Shell) : d.ShowDialog()) == true) _ = Add(d.FileNames, _deck.InsertAt);
    }

    async Task Add(IReadOnlyList<string> files, int at)
    {
        foreach (var f in files)
        {
            int had = _deck.Items.Count;
            try
            {
                if (Kinds.Of(f) == Kind.Image) _deck.InsertPicture(at, f);
                else if (await PdfMore.Unlock(f, Job, pw => PageSource.Open(f, pw)) is { } s) _deck.InsertPdf(at, s);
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
    public override FrameworkElement Preview => _preview;
    public override FrameworkElement Controls => _controls;
    public override void Reset() { Small(); _deck.Reset(); }
    public override void Opened() { _timer.Start(); _table.Focus(); }
    public override void Closed() { if (!_timer.IsEnabled) return; _timer.Stop(); _largeWork?.Cancel(); _thumbs.Dispose(); }

    public override bool Escape()
    {
        if (_large.IsVisible) { Small(); return true; }
        if (_board.Cancel()) { _table.ReleaseMouseCapture(); _table.InvalidateVisual(); return true; }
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
        var focus = Keyboard.FocusedElement;
        bool own = focus is ButtonBase && e.Key is Key.Space or Key.Enter || focus is Slider;
        if (own) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        if (_large.IsVisible)
        {
            int step = key is Key.Left or Key.Up or Key.PageUp ? -1 : key is Key.Right or Key.Down or Key.PageDown ? 1 : 0;
            if (step != 0) { _deck.Click(Math.Clamp(_deck.Caret + step, 0, _deck.Items.Count - 1), false, false); Large(_deck.Caret); e.Handled = true; return; }
            if (key is Key.Space or Key.Enter) { Small(); e.Handled = true; return; }
        }
        else if (key is Key.Enter && mods == ModifierKeys.None) { Large(_deck.Caret); e.Handled = true; return; }
        else if (key is Key.Space) { _deck.Click(_deck.Caret, true, false); e.Handled = true; return; }
        else if (key is Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract) { _board.Size *= key is Key.OemPlus or Key.Add ? 1.15 : 1 / 1.15; Bar(); _table.InvalidateVisual(); e.Handled = true; return; }
        if (_deck.Key(key.ToString(), mods.HasFlag(ModifierKeys.Control), mods.HasFlag(ModifierKeys.Shift), mods.HasFlag(ModifierKeys.Alt), _board.Columns, _board.Rows))
        {
            e.Handled = true;
            if (_large.IsVisible) Large(_deck.Caret); else if (!_table.IsKeyboardFocused) _table.Focus();
        }
    }

    protected override async Task Apply()
    {
        Stay = false;
        try { await _deck.Save(Job, p => _preview.Dispatcher.BeginInvoke(() => Say(L.T("Saving…") + $" {p:P0}"))); }
        catch (Exception ex) { Stay = true; Log.Error("pages", ex); Say(Jobs.Friendly(ex), true); }
    }

    // ---------- dev ----------

    internal override Task Ready => Settled();
    async Task Settled()
    {
        var some = _deck.Items.Take(30).Where(p => !p.Blank).ToList();
        for (int i = 0; i < 100 && some.Any(p => _thumbs.Get(p) == null && !_thumbs.Failed(p)); i++) { _thumbs.Want(some); await Task.Delay(100); }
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
