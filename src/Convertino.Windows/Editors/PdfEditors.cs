using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Convertino.Services;
using Convertino.Ui;
using Orientation = System.Windows.Controls.Orientation;

namespace Convertino.Editors;

/// <summary>An editor that writes its results into the job itself (several files, or its own summary).</summary>
public abstract class PdfEditor(Job job) : Editor
{
    protected Job Job { get; } = job;
    public virtual Size Preferred => new(980, 760);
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
        var (work, _, scale) = Native.Win32.MonitorAt(new Native.POINT(job.Where.X, job.Where.Y));
        var size = new Size(Math.Min(editor.Preferred.Width, work.Width / scale - 40), Math.Min(editor.Preferred.Height, work.Height / scale - 40));
        var name = job.Inputs.Count == 1 ? Path.GetFileName(job.Inputs[0]) : L.N(job.Inputs.Count, "{0} file", "{0} files");
        var shell = new EditorShell(editor, name, size);
        shell.ShowNear(new Native.POINT(job.Where.X, job.Where.Y));
        if (await shell.Result == null) job.Silent = true;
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
    /// Dev: every window drawn into a PNG without being shown, then used with a typical edit and saved.
    /// Files: a PDF, a PDF with a form, a picture, a signature.
    /// </summary>
    public static async Task<List<string>> DevShots(string outDir, string[] files, Size size)
    {
        Directory.CreateDirectory(outDir);
        var log = new List<string>();
        foreach (var (id, inputs) in new[] { ("sign", new[] { files[0] }), ("watermark", [files[0]]), ("watermark", [files[2], files[3]]), ("lock", [files[0]]), ("fillform", [files[1]]) })
        {
            var name = id + (inputs[0] == files[2] ? "-image" : "");
            try
            {
                var job = new Job { Inputs = inputs, Action = new PetalAction { Id = id, Label = id, Verb = id, Short = id, Run = _ => Task.CompletedTask } };
                var ed = (await Make(id, job))!;
                if (ed is SignEditor s) { await s.Ready; Shot(ed, size, $"{outDir}/{name}-empty.png"); await s.Pick(files[3]); }
                ed.DevPrepare();
                await ed.Ready;
                Shot(ed, size, $"{outDir}/{name}.png");
                log.Add($"{name}: {await ed.Save()} · {job.Summary}");
            }
            catch (Exception ex) { log.Add($"{name} FAILED: {ex}"); }
        }
        await PdfMore.DevShots(outDir, files, size, log);
        return log;
    }

    internal static void Shot(Editor ed, Size size, string file)
    {
        if (ed is PdfEditor { Preferred: var most }) size = new(Math.Min(size.Width, most.Width), Math.Min(size.Height, most.Height));
        var shell = new EditorShell(ed, "document.pdf", size);
        var root = (FrameworkElement)shell.Content;
        shell.Content = null;
        var back = new Border { Child = root, Background = new SolidColorBrush(Theme.Current.Window), Width = size.Width, Height = size.Height };
        System.Windows.Documents.TextElement.SetFontFamily(back, (FontFamily)Application.Current.Resources["Convertino.Font"]);
        back.Measure(size);
        back.Arrange(new Rect(size));
        back.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(back);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } };
        using (var f = File.Create(file)) png.Save(f);
        // the parts go back, so the editor can be put into another shell
        foreach (var part in new[] { ed.Preview, ed.Controls })
            if (part.Parent is Border b) b.Child = null; else if (part.Parent is ContentControl c) c.Content = null;
        back.Child = null;
        shell.Close();
        ed.Shell = null;
    }

    // ---------- parts ----------

    static T Themed<T>(T box) where T : Control
    {
        // without Windows' own chrome: its blue hover border would clash with every theme
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        border.AppendChild(new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost"));
        box.Template = new ControlTemplate(typeof(T)) { VisualTree = border };
        box.FontSize = 13;
        box.Padding = new Thickness(5, 3, 5, 3);
        box.BorderThickness = new Thickness(1);
        box.SetResourceReference(Control.ForegroundProperty, "Convertino.Text");
        box.SetResourceReference(Control.BackgroundProperty, "Convertino.Surface");
        box.BorderBrush = Edge;
        box.GotKeyboardFocus += (_, _) => box.SetResourceReference(Control.BorderBrushProperty, "Convertino.Accent");
        box.LostKeyboardFocus += (_, _) => box.BorderBrush = Edge;
        return box;
    }

    public static readonly Brush Edge = new SolidColorBrush(Color.FromArgb(90, 128, 128, 128));

    public static TextBox Box(string text)
    {
        var b = Themed(new TextBox { Text = text });
        b.SetResourceReference(TextBoxBase.CaretBrushProperty, "Convertino.Text");
        b.SetResourceReference(TextBoxBase.SelectionBrushProperty, "Convertino.Accent");
        return b;
    }

    public static PasswordBox Secret()
    {
        var b = Themed(new PasswordBox());
        b.SetResourceReference(PasswordBox.CaretBrushProperty, "Convertino.Text");
        b.SetResourceReference(PasswordBox.SelectionBrushProperty, "Convertino.Accent");
        return b;
    }

    public static TextBlock Text(string text, double size = 12.5, bool strong = false)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, strong ? "Convertino.Text" : "Convertino.SubText");
        return t;
    }

    /// <summary>Scrolls with a thin bar in the text colour instead of Windows' light one.</summary>
    public static ScrollViewer Scroller(UIElement content)
    {
        var s = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        s.Resources.Add(typeof(ScrollBar), ThinBar.Value);
        return s;
    }

    public static readonly Lazy<Style> ThinBar = new(() => (Style)System.Windows.Markup.XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ScrollBar">
          <Setter Property="Width" Value="10"/>
          <Setter Property="MinWidth" Value="10"/>
          <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar">
            <Border Background="Transparent" Padding="2">
              <Track x:Name="PART_Track" IsDirectionReversed="True">
                <Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType="Thumb">
                  <Border CornerRadius="3" Background="{DynamicResource Convertino.SubText}" Opacity="0.55"/>
                </ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
              </Track>
            </Border>
          </ControlTemplate></Setter.Value></Setter>
        </Style>
        """));

    public static string? AskPicture(Window? owner)
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = $"{L.T("Pictures")}|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.tif;*.tiff;*.gif;*.heic;*.svg" };
        return (owner is { IsVisible: true } ? d.ShowDialog(owner) : d.ShowDialog()) == true ? d.FileName : null;
    }

    public static BitmapSource Bitmap(byte[] png)
    {
        using var ms = new MemoryStream(png);
        var b = new BitmapImage();
        b.BeginInit();
        b.CacheOption = BitmapCacheOption.OnLoad;
        b.StreamSource = ms;
        b.EndInit();
        b.Freeze();
        return b;
    }
}

/// <summary>‹ 3 / 12 ›</summary>
sealed class PageBar : StackPanel
{
    readonly TextBlock _text = UiKit.Label("");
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
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Top;
        Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _back = UiKit.Icon("\uE76B", L.T("Previous page"), () => Page--);
        _next = UiKit.Icon("\uE76C", L.T("Next page"), () => Page++);
        _text.Margin = new Thickness(4, 0, 4, 0);
        Children.Add(_back);
        Children.Add(_text);
        Children.Add(_next);
        Update();
    }

    void Update()
    {
        _text.Text = $"{_page + 1} / {Count}";
        _back.IsEnabled = _page > 0;
        _next.IsEnabled = _page < Count - 1;
    }
}

/// <summary>A tick box in the app's colours.</summary>
sealed class CheckMark : StackPanel
{
    readonly Border _box;
    readonly TextBlock _tick = new() { Text = "\uE73E", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    bool _on;
    public event Action<bool>? Changed;
    public bool On
    {
        get => _on;
        set { if (_on == value) return; _on = value; Update(); Changed?.Invoke(value); }
    }

    public CheckMark(string text, bool on)
    {
        Orientation = Orientation.Horizontal;
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;
        Focusable = true;
        _on = on;
        _tick.FontFamily = (FontFamily)Application.Current.Resources["Convertino.Icons"];
        _box = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1.5), Child = _tick, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var label = PdfEditors.Text(text, 12.5, true);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.MaxWidth = 460;
        Children.Add(_box);
        Children.Add(label);
        MouseLeftButtonUp += (_, _) => On = !On;
        KeyDown += (_, e) => { if (e.Key == Key.Space) { On = !On; e.Handled = true; } };
        Update();
    }

    void Update()
    {
        _tick.Visibility = _on ? Visibility.Visible : Visibility.Hidden;
        _tick.SetResourceReference(TextBlock.ForegroundProperty, "Convertino.AccentText");
        _box.SetResourceReference(Border.BorderBrushProperty, _on ? "Convertino.Accent" : "Convertino.SubText");
        if (_on) _box.SetResourceReference(Border.BackgroundProperty, "Convertino.Accent"); else _box.Background = Brushes.Transparent;
    }
}

/// <summary>A page of a PDF; coordinates are points from its top left.</summary>
class PageSurface : ImageSurface
{
    int _wanted = -1;
    public required PdfPages.Book Book { get; init; }
    public Task Shown { get; private set; } = Task.CompletedTask;

    public void Show(int page)
    {
        _wanted = page;
        ImageSize = new Size(Book.Pages[page].W, Book.Pages[page].H);
        Image = Blank;
        InvalidateVisual();
        Shown = Load(page);
    }

    static readonly BitmapSource Blank = MakeBlank();
    static BitmapSource MakeBlank()
    {
        var b = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 255, 255, 255, 255 }, 4);
        b.Freeze();
        return b;
    }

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
    readonly PasswordBox _one = PdfEditors.Secret(), _two = PdfEditors.Secret();
    readonly TextBlock _error = PdfEditors.Text("", 12.5, true);
    readonly Grid _preview = new();
    readonly TextBlock _note;

    public LockEditor(Job job, bool on) : base(job)
    {
        _lock = on;
        _error.Foreground = new SolidColorBrush(UiKit.Hex("#E5484D"));
        _error.MinHeight = 34;
        var form = new StackPanel { Width = 340, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        void Field(string label, PasswordBox box)
        {
            var l = PdfEditors.Text(label);
            l.Margin = new Thickness(0, 8, 0, 4);
            form.Children.Add(l);
            form.Children.Add(box);
            box.PasswordChanged += (_, _) => _error.Text = "";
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
        form.Children.Add(_error);
        _preview.Children.Add(form);
        _note = PdfEditors.Text(on ? L.T("The PDF will open only with this password (AES-256). There is no way to recover it: if it's lost, the copy can't be opened.")
            : L.T("Type the password this PDF opens with. The copy won't ask for it any more."));
        _one.Loaded += (_, _) => _one.Focus();
    }

    public override Size Preferred => new(560, 460);
    public override string Title => _lock ? L.T("Set a password") : L.T("Remove the password");
    public override FrameworkElement Preview => _preview;
    public override FrameworkElement Controls => _note;
    public override void Reset() { _one.Clear(); _two.Clear(); _error.Text = ""; _one.Focus(); }
    internal override void DevPrepare()
    {
        _one.Password = _two.Password = "selftest";
        if (_lock) _error.Text = L.T("The two passwords are different");
    }

    protected override async Task Apply()
    {
        Job.Outputs.Clear();
        if (_one.Password.Length == 0) { _error.Text = L.T("Type a password first"); return; }
        if (_lock && _one.Password != _two.Password) { _error.Text = L.T("The two passwords are different"); return; }
        try { await PdfLock.Run(Job, _one.Password, _lock); }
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
