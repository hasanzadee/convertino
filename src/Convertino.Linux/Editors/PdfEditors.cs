using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Convertino.Services;
using Convertino.Ui;
using ImageMagick;

namespace Convertino.Editors;

/// <summary>An editor that writes its results into the job itself (several files, or its own summary).</summary>
public abstract class PdfEditor(Job job) : Editor
{
    protected Job Job { get; } = job;
    public virtual Size Preferred => new(980, 740);
    protected abstract Task Apply();
    /// <summary>Set by Apply when it said what is wrong in the window itself.</summary>
    protected bool Stay { get; set; }
    public sealed override async Task<string?> Save()
    {
        await Apply();
        return Stay ? null : Job.Outputs.FirstOrDefault();
    }
    /// <summary>Dev self-test: resolves when what the window shows has arrived.</summary>
    internal virtual Task Ready => Task.CompletedTask;
}

/// <summary>The windows for PDFs: sign, watermark, password, form.</summary>
public static class PdfEditors
{
    public static Func<Job, Task>? ById(string id) => id is not ("sign" or "watermark" or "lock" or "unlock" or "fillform" or "pages" or "certsign" or "checksigs") ? null : async job =>
    {
        if (await Make(id, job) is not { } editor) { job.Silent = true; return; }
        var name = job.Inputs.Count == 1 ? Path.GetFileName(job.Inputs[0]) : L.N(job.Inputs.Count, "{0} file", "{0} files");
        var win = new EditorWindow(editor, name, editor.Preferred);
        // not taller than the screen (in the window's units)
        if (win.Screens.Primary is { } screen)
        {
            win.Width = Math.Min(win.Width, screen.WorkingArea.Width / screen.Scaling - 40);
            win.Height = Math.Min(win.Height, screen.WorkingArea.Height / screen.Scaling - 60);
        }
        win.Show();
        win.Activate();
        if (await win.Result == null) job.Silent = true;
    };

    /// <summary>Reads what the window needs off the UI thread, so a big file doesn't freeze it.</summary>
    static async Task<PdfEditor?> Make(string id, Job job)
    {
        switch (id)
        {
            case "pages" or "certsign" or "checksigs": return await PdfMore.Make(id, job);
            case "sign": return new SignEditor(job, await Task.Run(() => new PdfPages.Book(job.Inputs[0])));
            case "fillform":
            {
                var (book, fields) = await Task.Run(() => (new PdfPages.Book(job.Inputs[0]), PdfForms.Read(job.Inputs[0])));
                return new FormEditor(job, book, fields);
            }
            case "watermark":
            {
                bool pdf = Kinds.Of(job.Inputs[0]) == Kind.Pdf;
                return new WatermarkEditor(job, pdf ? await Task.Run(() => new PdfPages.Book(job.Inputs[0])) : null);
            }
            default: return new LockEditor(job, id == "lock");
        }
    }

    /// <summary>
    /// Dev (CONVERTINO_PDF_SELFTEST = out folder, a PDF, a PDF with a form, a picture, a signature, split by |): each window is
    /// shown, drawn into a PNG, used with a typical edit and saved.
    /// </summary>
    public static async Task<List<string>> DevShots(string spec)
    {
        var a = spec.Split('|');
        Directory.CreateDirectory(a[0]);
        var log = new List<string>();
        if (Environment.GetEnvironmentVariable("CONVERTINO_PDF_SELFTEST_OPEN") == null)
        foreach (var (id, input) in new[] { ("sign", a[1]), ("watermark", a[1]), ("watermark", a[3]), ("lock", a[1]), ("fillform", a[2]) })
        {
            var name = id + (input == a[3] ? "-image" : "");
            try
            {
                var job = new Job { Inputs = input == a[3] ? [input, a[4]] : [input], Action = new PetalAction { Id = id, Label = id, Verb = id, Short = id, Run = _ => Task.CompletedTask } };
                var ed = (await Make(id, job))!;
                var win = new EditorWindow(ed, Path.GetFileName(input), new Size(Math.Min(ed.Preferred.Width, 1326), Math.Min(ed.Preferred.Height, 700)));
                win.Show();
                await ed.Ready;
                if (ed is SignEditor s) { await Shot(win, $"{a[0]}/{name}-empty.png"); await s.Pick(a[4]); }
                ed.DevPrepare();
                await ed.Ready;
                await Shot(win, $"{a[0]}/{name}.png");
                log.Add($"{name}: {await ed.Save()} · {job.Summary}");
                win.Close();
            }
            catch (Exception ex) { log.Add($"{name} FAILED: {ex}"); }
        }
        await PdfMore.DevShots(a, log);
        File.WriteAllLines(Path.Combine(a[0], "log.txt"), log);
        return log;
    }

    internal static async Task Shot(Window win, string file)
    {
        await Task.Delay(500);
        var bmp = new RenderTargetBitmap(new PixelSize((int)win.ClientSize.Width, (int)win.ClientSize.Height), new Vector(96, 96));
        bmp.Render(win);
        bmp.Save(file, PngBitmapEncoderOptions.Default);
    }

    // ---------- parts ----------

    public static readonly IBrush Edge = Draw.B(Color.FromArgb(90, 128, 128, 128));

    public static TextBox Box(string text) => new() { Text = text, FontSize = 13, MinHeight = 32, Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(7) };

    public static TextBox Secret(string text = "") { var b = Box(text); b.PasswordChar = '•'; return b; }

    public static TextBlock Text(string text, double size = 12.5, bool strong = false) => new()
    {
        Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = Draw.B(strong ? Skin.Current.Text : Skin.Current.SubText),
    };

    public static CheckBox Check(string text, bool on, Action<bool>? changed = null)
    {
        var c = new CheckBox { Content = Text(text, 12.5, true), IsChecked = on, VerticalAlignment = VerticalAlignment.Center };
        c.IsCheckedChanged += (_, _) => changed?.Invoke(c.IsChecked == true);
        return c;
    }

    public static async Task<string?> AskPicture(TopLevel? owner)
    {
        if (owner == null) return null;
        var got = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            FileTypeFilter = [new FilePickerFileType(L.T("Pictures")) { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.tif", "*.tiff", "*.gif", "*.heic", "*.svg", "*.PNG", "*.JPG", "*.JPEG"], AppleUniformTypeIdentifiers = ["public.image"] }],
        });
        return got.Count > 0 ? got[0].TryGetLocalPath() : null;
    }

    public static Bitmap Bitmap(byte[] png) => new(new MemoryStream(png));

    public static WrapPanel Wrap(params Control[] items)
    {
        var w = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        foreach (var i in items) { i.Margin = new Thickness(0, 0, 8, 6); i.VerticalAlignment = VerticalAlignment.Center; w.Children.Add(i); }
        return w;
    }
}

/// <summary>‹ 3 / 12 ›</summary>
sealed class PageBar : StackPanel
{
    readonly TextBlock _text = Kit.Label("");
    readonly Button _back, _next;
    int _page;
    public int Count { get; }
    public event Action? Changed;
    public int Page
    {
        get => _page;
        set
        {
            value = Math.Clamp(value, 0, Count - 1);
            if (value == _page) return;
            _page = value;
            Update();
            Changed?.Invoke();
        }
    }

    public PageBar(int count)
    {
        Count = count;
        Orientation = Avalonia.Layout.Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Top;
        IsVisible = count > 1;
        _back = Kit.Btn("‹", () => Page--);
        _next = Kit.Btn("›", () => Page++);
        ToolTip.SetTip(_back, L.T("Previous page"));
        ToolTip.SetTip(_next, L.T("Next page"));
        _text.Margin = new Thickness(4, 0, 10, 0);
        Children.AddRange([_back, _text, _next]);
        Update();
    }

    void Update()
    {
        _text.Text = $"{_page + 1} / {Count}";
        _back.IsEnabled = _page > 0;
        _next.IsEnabled = _page < Count - 1;
    }
}

/// <summary>A page of a PDF; coordinates are points from its top left.</summary>
class PageSurface : ImageSurface
{
    int _wanted = -1;
    public required PdfPages.Book Book { get; init; }
    public Task Shown { get; private set; } = Task.CompletedTask;

    public PageSurface() { Cursor = Cursor.Default; }

    public void Show(int page)
    {
        _wanted = page;
        ImageSize = new Size(Book.Pages[page].W, Book.Pages[page].H);
        Image = Blank.Value;
        InvalidateVisual();
        Shown = Load(page);
    }

    static readonly Lazy<Bitmap> Blank = new(() => Px.ToBitmap([255, 255, 255, 255], 1, 1));

    async Task Load(int page)
    {
        try
        {
            var png = await Book.Png(page);
            if (_wanted != page) return; // flipped on meanwhile
            Image = PdfEditors.Bitmap(png);
            InvalidateVisual();
        }
        catch (Exception ex) { Log.Error("pdf page", ex); }
    }
}

// ======================================================================= password

sealed class LockEditor : PdfEditor
{
    readonly bool _lock;
    readonly TextBox _one = PdfEditors.Secret(), _two = PdfEditors.Secret();
    readonly TextBlock _error = PdfEditors.Text("", 12.5, true);
    readonly StackPanel _form;
    readonly TextBlock _note;

    public LockEditor(Job job, bool on) : base(job)
    {
        _lock = on;
        _error.Foreground = Draw.B(Skin.Current.Danger);
        _error.MinHeight = 34;
        _form = new StackPanel { Width = 340, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        void Field(string label, TextBox box)
        {
            var l = PdfEditors.Text(label);
            l.Margin = new Thickness(0, 8, 0, 4);
            _form.Children.Add(l);
            _form.Children.Add(box);
            box.TextChanged += (_, _) => { if (box.IsFocused) _error.Text = ""; };
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                if (on && box == _one) _two.Focus(); else _ = Shell?.DoSave();
            };
        }
        Field(L.T("Password"), _one);
        if (on) Field(L.T("The same password again"), _two);
        _error.Margin = new Thickness(0, 10, 0, 0);
        _form.Children.Add(_error);
        _note = PdfEditors.Text(on ? L.T("The PDF will open only with this password (AES-256). There is no way to recover it: if it's lost, the copy can't be opened.")
            : L.T("Type the password this PDF opens with. The copy won't ask for it any more."));
        _one.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => _one.Focus());
    }

    public override Size Preferred => new(560, 440);
    public override string Title => _lock ? L.T("Set a password") : L.T("Remove the password");
    public override Control Preview => _form;
    public override Control Controls => _note;
    public override void Reset() { _one.Text = _two.Text = _error.Text = ""; _one.Focus(); }
    internal override void DevPrepare()
    {
        _one.Text = _two.Text = "selftest";
        if (_lock) _error.Text = L.T("The two passwords are different");
    }

    protected override async Task Apply()
    {
        Job.Outputs.Clear();
        var pw = _one.Text ?? "";
        if (pw.Length == 0) { _error.Text = L.T("Type a password first"); return; }
        if (_lock && pw != (_two.Text ?? "")) { _error.Text = L.T("The two passwords are different"); return; }
        try { await PdfLock.Run(Job, pw, _lock); }
        catch (IOException ex)
        {
            // a wrong password is a normal thing here: said in the window, which stays open
            foreach (var f in Job.Outputs) try { File.Delete(f); } catch { }
            Job.Outputs.Clear();
            _error.Text = L.Saved(ex.Message);
            _one.SelectAll();
            _one.Focus();
        }
    }
}

// ======================================================================= watermark

sealed class WatermarkEditor : PdfEditor
{
    readonly PdfPages.Book? _book;
    readonly List<string> _files;
    readonly WatermarkLook _look;
    readonly ImageSurface _surface = new() { Cursor = Cursor.Default };
    readonly PageBar _bar;
    readonly StackPanel _controls = new();
    readonly TextBox _text;
    readonly Button _logo;
    readonly WrapPanel _colors = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly DispatcherTimer _later = new() { Interval = TimeSpan.FromMilliseconds(90) };
    readonly Dictionary<int, MagickImage> _plain = [];
    Task _drawn = Task.CompletedTask;
    int _turn;

    /// <param name="book">The first file when it's a PDF: its pages are flipped through. Pictures are flipped through one by one.</param>
    public WatermarkEditor(Job job, PdfPages.Book? book) : base(job)
    {
        _book = book;
        _files = [.. job.Inputs];
        _look = Settings.Current.Watermark.Clone();
        if (_look.UseLogo && !File.Exists(_look.Logo)) _look.UseLogo = false;
        if (_look.Text.Length == 0) _look.Text = L.T("CONFIDENTIAL");
        _bar = new PageBar(book?.Count ?? _files.Count);
        _bar.Changed += Redraw;
        _later.Tick += (_, _) => { _later.Stop(); Redraw(); };

        _text = PdfEditors.Box(_look.Text);
        _text.Width = 260;
        _text.MaxLength = 200;
        _text.TextChanged += (_, _) => { _look.Text = _text.Text ?? ""; Soon(); };
        _logo = Kit.Btn(_look.Logo == null ? L.T("Picture…") : Short(_look.Logo), () => _ = AskLogo());

        var top = new DockPanel();
        DockPanel.SetDock(_bar, Dock.Right);
        top.Children.Add(_bar);
        top.Children.Add(PdfEditors.Wrap(
            Kit.Chip(L.T("Text"), "wmkind", !_look.UseLogo, () => { _look.UseLogo = false; ShowKind(); }),
            Kit.Chip(L.T("Picture"), "wmkind", _look.UseLogo, () => { _look.UseLogo = true; ShowKind(); if (_look.Logo == null) _ = AskLogo(); }),
            _text, _logo, _colors));
        _controls.Children.Add(top);

        TextBlock? opacity = null, size = null;
        var o = Kit.LabeledSlider(L.T("Opacity"), Kit.Slider(5, 100, _look.Opacity * 100, v => { _look.Opacity = v / 100; opacity!.Text = $"{v:0}%"; Soon(); }, 170), out opacity, 0);
        var s = Kit.LabeledSlider(L.T("Size"), Kit.Slider(5, 100, _look.Size * 100, v => { _look.Size = v / 100; size!.Text = $"{v:0}%"; Soon(); }, 170), out size, 0);
        opacity.Text = $"{_look.Opacity * 100:0}%";
        size.Text = $"{_look.Size * 100:0}%";
        _controls.Children.Add(new WrapPanel { Children = { o, s } });

        var place = new WrapPanel();
        foreach (var (id, label, tip) in new[]
        {
            ("center", L.T("Center"), ""), ("tiled", L.T("Tiled"), ""), ("tl", "↖", L.T("Top left")), ("tr", "↗", L.T("Top right")), ("bl", "↙", L.T("Bottom left")), ("br", "↘", L.T("Bottom right")),
        })
        {
            var c = Kit.Chip(label, "wmplace", _look.Place == id, () => { _look.Place = id; Soon(); });
            if (tip.Length > 0) ToolTip.SetTip(c, tip);
            place.Children.Add(c);
        }
        _controls.Children.Add(place);
        if (_files.Count > 1) _controls.Children.Add(PdfEditors.Text(L.N(_files.Count, "Goes on {0} file, each saved as a copy", "Goes on {0} files, each saved as a copy"), 11.5));
        ShowColors();
        ShowKind();
    }

    static string Short(string f) { var n = Path.GetFileName(f); return n.Length > 28 ? n[..18] + "…" + n[^8..] : n; }

    async Task AskLogo()
    {
        if (await PdfEditors.AskPicture(Shell) is not { } f) return;
        _look.Logo = f;
        _logo.Content = Short(f);
        Soon();
    }

    void ShowColors()
    {
        _colors.Children.Clear();
        foreach (var c in WatermarkLook.Colors) _colors.Children.Add(Kit.Swatch(Draw.B(Kit.Hex(c)), c == _look.Color, () => { _look.Color = c; ShowColors(); Soon(); }, size: 22));
    }

    void ShowKind()
    {
        _text.IsVisible = _colors.IsVisible = !_look.UseLogo;
        _logo.IsVisible = _look.UseLogo;
        Soon();
    }

    void Soon()
    {
        _later.Stop();
        if (Shell == null) Redraw(); else _later.Start();
    }

    void Redraw() => _drawn = Paint();

    async Task Paint()
    {
        int turn = ++_turn, at = _bar.Page;
        var look = _look.Clone();
        try
        {
            if (!_plain.TryGetValue(at, out var plain))
            {
                byte[]? png = _book == null ? null : await _book.Png(at);
                plain = await Task.Run(() =>
                {
                    var m = png != null ? new MagickImage(png) : Images.Load(_files[at]);
                    if (Math.Max(m.Width, m.Height) > 1300) m.Resize(new MagickGeometry(1300, 1300));
                    return m;
                });
                if (_plain.Count > 5) _plain.Clear();
                _plain[at] = plain;
            }
            if (turn != _turn) return;
            var (px, w, h) = await Task.Run(() =>
            {
                using var m = new MagickImage(plain);
                if (look.Ready) { using var p = new Watermark.Painter(look); p.Draw(m); }
                return Images.ToBgra(m);
            });
            if (turn != _turn) return;
            _surface.Image = Px.ToBitmap(px, w, h);
            _surface.ImageSize = new Size(w, h);
            _surface.InvalidateVisual();
        }
        catch (Exception ex) { Log.Error("watermark preview", ex); }
    }

    public override string Title => L.T("Watermark");
    public override Control Preview => _surface;
    public override Control Controls => _controls;
    internal override Task Ready => _drawn;
    internal override void DevPrepare() { _look.Place = "tiled"; _look.Size = .35; Redraw(); }
    public override void Reset() => _text.Text = L.T("CONFIDENTIAL");

    protected override async Task Apply()
    {
        await Watermark.Run(Job, _look);
        Settings.Current.Watermark = _look.Clone();
        Settings.Current.Save();
    }
}
