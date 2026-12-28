using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Convertino.Services;
using Convertino.Ui;

namespace Convertino.Editors;

/// <summary>
/// The windows for trimming, joining, a size of your own and speech. They only collect the choice; the work then runs
/// as any other petal's, with a card that shows progress and can cancel. The Avalonia twins are in Convertino.Linux/Editors.
/// </summary>
static class MediaWindows
{
    public static Func<Job, Task>? ById(string id) => id switch
    {
        "cutvideo" => j => Open(j, new TrimEditor(j.Inputs[0]), 900, 660),
        "joinvideos" => j => Open(j, new JoinEditor(j.Inputs), 720, 520),
        "fit" => j => Open(j, new FitEditor(j.Inputs), 600, 420),
        "speech" => j => Open(j, new SpeechEditor(), 720, 580),
        "translate" => j => Open(j, new TranslateEditor(j.Inputs), 780, 680),
        "speak" => j => Open(j, new SpeakEditor(j.Inputs), 720, 600),
        _ => null,
    };

    static string Title(IReadOnlyList<string> files) => files.Count == 1 ? Path.GetFileName(files[0]) : L.N(files.Count, "{0} file", "{0} files");

    static async Task Open(Job job, ChoiceEditor editor, double w, double h)
    {
        var shell = new EditorShell(editor, Title(job.Inputs), new Size(w, h));
        shell.ShowNear(new Native.POINT(job.Where.X, job.Where.Y));
        var ok = await shell.Result;
        editor.Closed();
        job.Silent = true;
        if (ok != null && editor.Choice is { } action) _ = Jobs.Start(action, editor.Files ?? job.Inputs, job.Where);
    }

    /// <summary>Convertino.exe --media-snapshot outDir theme video…: every window as a PNG, without showing any.</summary>
    public static async Task Snapshot(string dir, string[] videos)
    {
        Directory.CreateDirectory(dir);
        // a document instead of a video: the Translate window
        (string, Func<ChoiceEditor>, double, double)[] documents = [("translate", () => new TranslateEditor(videos), 780, 680), ("translate-server", () => { var t = new TranslateEditor(videos); t.DevServer(); return t; }, 660, 640), ("speak", () => new SpeakEditor(videos), 720, 600), ("speak-small", () => new SpeakEditor(videos), 560, 500)];
        foreach (var (name, make, w, h) in Kinds.Of(videos[0]) != Kind.Video ? documents : new (string, Func<ChoiceEditor>, double, double)[]
        {
            ("trim", () => new TrimEditor(videos[0]), 900, 660), ("trim-small", () => new TrimEditor(videos[0]), 640, 560), ("join", () => new JoinEditor(videos), 720, 520),
            ("fit", () => new FitEditor([videos[0]]), 600, 420), ("speech", () => new SpeechEditor(), 720, 580),
        })
        {
            var ed = make();
            var shell = new EditorShell(ed, Title(videos), new Size(w, h));
            var root = (Border)shell.Content;
            shell.Content = null;
            root.Background = new SolidColorBrush(Color.FromRgb(Theme.Current.Window.R, Theme.Current.Window.G, Theme.Current.Window.B));
            System.Windows.Documents.TextElement.SetFontFamily(root, shell.FontFamily);
            void Layout() { root.Measure(new Size(w, h)); root.Arrange(new Rect(0, 0, w, h)); root.UpdateLayout(); }
            Layout();
            await ed.Ready();
            ed.DevPrepare();
            await Task.Delay(900);
            Layout();
            var bmp = new RenderTargetBitmap((int)w, (int)h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } };
            using (var fs = File.Create(Path.Combine(dir, name + ".png"))) png.Save(fs);
            await ed.Save();
            Log.Info($"DEV {name}: {ed.Choice?.Id} {ed.Choice?.Label}");
            ed.Closed();
        }
    }
}

abstract class ChoiceEditor : Editor
{
    public PetalAction? Choice { get; private set; }
    /// <summary>The files in another order, if the window changed it.</summary>
    public virtual IReadOnlyList<string>? Files => null;
    protected readonly CancellationTokenSource Stop = new();
    public override void Closed() => Stop.Cancel();
    internal virtual Task Ready() => Task.CompletedTask;

    protected virtual PetalAction Choose() => throw new NotSupportedException();
    /// <summary>For a window that has something slow to do first.</summary>
    protected virtual Task<PetalAction> Chosen() => Task.FromResult(Choose());

    public override async Task<string?> Save()
    {
        try
        {
            var choice = await Chosen();
            if (Stop.IsCancellationRequested) return null; // closed meanwhile
            Choice = choice;
            return "ok";
        }
        catch (Exception) when (Stop.IsCancellationRequested) { return null; }
    }

    protected static TextBlock Text(string text, double size = 13, bool sub = false, FontWeight? weight = null)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, FontWeight = weight ?? FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, sub ? "Convertino.SubText" : "Convertino.Text");
        return t;
    }

    /// <summary>A text box without Windows' own chrome: its blue hover border would clash with every theme.</summary>
    protected static TextBox Field(string text, double width, double size = 13)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetResourceReference(Border.BackgroundProperty, "Convertino.Surface");
        border.SetResourceReference(Border.BorderBrushProperty, "Convertino.Border");
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 4, 6, 5));
        border.AppendChild(host);
        var t = new TextBox
        {
            Text = text, Width = width, FontSize = size, TextAlignment = TextAlignment.Center, MaxLength = 12, VerticalAlignment = VerticalAlignment.Center,
            Template = new ControlTemplate(typeof(TextBox)) { VisualTree = border },
        };
        t.SetResourceReference(Control.ForegroundProperty, "Convertino.Text");
        t.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Convertino.Text");
        return t;
    }

    protected static BitmapSource Decode(byte[] png)
    {
        var b = new BitmapImage();
        b.BeginInit();
        b.CacheOption = BitmapCacheOption.OnLoad;
        b.StreamSource = new MemoryStream(png);
        b.EndInit();
        b.Freeze();
        return b;
    }
}

// ======================================================================= size

sealed class FitEditor : ChoiceEditor
{
    readonly IReadOnlyList<string> _files;
    readonly TextBox _box;
    readonly TextBlock _expect = Text("", sub: true);
    readonly Task _ready;
    MediaInfo? _info;

    public FitEditor(IReadOnlyList<string> files)
    {
        _files = files;
        _box = Field("8", 130, 28);
        _box.TextChanged += (_, _) => Show();
        _box.Loaded += (_, _) => { _box.Focus(); _box.SelectAll(); };
        _expect.TextAlignment = TextAlignment.Center;
        _expect.Margin = new Thickness(0, 12, 0, 0);
        var now = Text(MediaForms.Now(files), sub: true);
        now.HorizontalAlignment = HorizontalAlignment.Center;
        now.Margin = new Thickness(0, 0, 0, 10);
        var unit = Text("MB", 20);
        unit.Margin = new Thickness(10, 0, 0, 0);
        Preview = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20),
            Children = { now, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { _box, unit } }, _expect },
        };
        Controls = UiKit.Row([.. FitSize.Presets.Select(p => UiKit.Btn(p.Mb + " MB", () => _box.Text = p.Mb.ToString()))]);
        Show();
        _ready = Load();
    }

    async Task Load()
    {
        if (_files.Count != 1 || Kinds.Of(_files[0]) != Kind.Video) return;
        try { _info = await MediaInfo.Read(_files[0], Stop.Token); Show(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Info($"size window: {ex.Message}"); }
    }

    void Show() => _expect.Text = MediaForms.Expect(_files, _info, MediaForms.ParseMb(_box.Text));

    public override string Title => L.T("Fit into a size of your choice");
    public override string SaveLabel => L.T("Compress");
    public override FrameworkElement Preview { get; }
    public override FrameworkElement Controls { get; }
    public override void Reset() => _box.Text = "8";
    internal override Task Ready() => _ready;

    protected override PetalAction Choose() => FitSize.Petal(MediaForms.ParseMb(_box.Text)
        ?? throw new ArgumentException(L.En("Between {0} and {1}", FitSize.Label(FitSize.MinMb), FitSize.Label(FitSize.MaxMb))));

    public override void OnKey(KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.FocusedElement != _box) return;
        e.Handled = true;
        Shell?.Confirm();
    }
}

// ======================================================================= speech

sealed class SpeechEditor : ChoiceEditor
{
    readonly HashSet<string> _formats = ["txt"];
    string _model = Speech.Installed ?? Speech.Default;
    string? _language;
    readonly Action _reset;

    public SpeechEditor()
    {
        var start = _model;
        var radios = new Dictionary<string, RadioButton>();
        var models = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 10, 18, 10) };
        foreach (var (id, label, hint) in Speech.Sizes)
        {
            var state = Text(MediaForms.ModelState(id), 12, sub: true);
            state.Margin = new Thickness(16, 0, 0, 0);
            var row = new DockPanel { MinHeight = 38 };
            DockPanel.SetDock(state, Dock.Right);
            row.Children.Add(state);
            row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Text(L.T(label), weight: FontWeights.SemiBold), Text(L.T(hint), 12, sub: true) } });
            var radio = new RadioButton { GroupName = "model", IsChecked = id == _model, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            radio.Checked += (_, _) => _model = id;
            DockPanel.SetDock(radio, Dock.Left);
            row.Children.Insert(0, radio);
            radios[id] = radio;
            var card = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 0, 6), Child = row, Cursor = Cursors.Hand };
            card.SetResourceReference(Border.BackgroundProperty, "Convertino.Surface");
            card.MouseLeftButtonUp += (_, _) => radio.IsChecked = true;
            models.Children.Add(card);
        }
        var note = Text(L.T("Runs on this computer; the recording is never sent anywhere. A model is downloaded once."), 12, sub: true);
        note.Margin = new Thickness(2, 6, 0, 0);
        models.Children.Add(note);
        Preview = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = models };

        var detect = UiKit.Chip(L.T("Detect"), "lang", true, () => _language = null);
        var languages = new List<UIElement> { UiKit.Label(L.T("Language")), Spaced(detect) };
        foreach (var c in Speech.Languages) languages.Add(Spaced(UiKit.Chip(Speech.LanguageName(c), "lang", false, () => _language = c)));
        var formats = new List<UIElement> { UiKit.Label(L.T("Save as")) };
        var toggles = Speech.Formats.Select(f => UiKit.Toggle(f.ToUpperInvariant(), _formats.Contains(f), on => { if (on) _formats.Add(f); else _formats.Remove(f); })).ToList();
        formats.AddRange(toggles);
        _reset = () => { radios[start].IsChecked = detect.IsChecked = true; for (int i = 0; i < toggles.Count; i++) toggles[i].IsChecked = i == 0; };
        Controls = new StackPanel { Children = { UiKit.Row([.. languages]), UiKit.Row([.. formats]) } };
    }

    static UIElement Spaced(FrameworkElement e) { e.Margin = new Thickness(0, 0, 6, 6); return e; }

    public override string Title => L.T("Write down the speech");
    public override string SaveLabel => L.T("Start");
    public override FrameworkElement Preview { get; }
    public override FrameworkElement Controls { get; }

    public override void Reset() => _reset();

    protected override PetalAction Choose() => _formats.Count > 0 ? Speech.Petal([.. Speech.Formats.Where(_formats.Contains)], _model, _language, agreed: true)
        : throw new ArgumentException(L.En("Choose at least one format"));
}

// ======================================================================= join

sealed class JoinEditor : ChoiceEditor
{
    readonly List<string> _files, _original;
    readonly Dictionary<string, MediaInfo?> _infos = [];
    readonly StackPanel _rows = new() { Margin = new Thickness(12, 10, 12, 4) };
    readonly TextBlock _plan = Text("", 12.5);
    readonly Task _ready;

    public JoinEditor(IReadOnlyList<string> files)
    {
        _files = [.. files];
        _original = [.. files];
        Preview = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _rows };
        _plan.Margin = new Thickness(2, 0, 0, 4);
        Controls = _plan;
        Fill();
        _ready = Load();
    }

    async Task Load()
    {
        foreach (var f in _original.Distinct())
        {
            try { _infos[f] = await MediaInfo.Read(f, Stop.Token); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Log.Info($"join window: {ex.Message}"); }
            Fill();
        }
    }

    void Fill()
    {
        _rows.Children.Clear();
        for (int i = 0; i < _files.Count; i++)
        {
            int k = i;
            var number = Text($"{i + 1}", 13, sub: true);
            number.Width = 26;
            var name = Text(Path.GetFileName(_files[i]));
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.ToolTip = _files[i];
            var up = UiKit.Icon("\uE70E", L.T("Move up"), () => Move(k, k - 1));
            var down = UiKit.Icon("\uE70D", L.T("Move down"), () => Move(k, k + 1));
            var gone = UiKit.Icon("\uE711", L.T("Leave out"), () => { _files.RemoveAt(k); Fill(); });
            up.IsEnabled = i > 0;
            down.IsEnabled = i < _files.Count - 1;
            gone.IsEnabled = _files.Count > 2;
            foreach (var b in new[] { up, down, gone }) if (!b.IsEnabled) b.Opacity = 0.3;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { up, down, gone } };
            DockPanel.SetDock(buttons, Dock.Right);
            DockPanel.SetDock(number, Dock.Left);
            var about = Text(MediaForms.Describe(_infos.GetValueOrDefault(_files[i])), 11.5, sub: true);
            var row = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 6, 5), Margin = new Thickness(0, 0, 0, 6),
                Child = new DockPanel { Children = { buttons, number, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, about } } } },
            };
            row.SetResourceReference(Border.BackgroundProperty, "Convertino.Surface");
            _rows.Children.Add(row);
        }
        _plan.Text = MediaForms.JoinPlan([.. _files.Select(f => _infos.GetValueOrDefault(f))]);
    }

    void Move(int from, int to)
    {
        if (to < 0 || to >= _files.Count) return;
        (_files[from], _files[to]) = (_files[to], _files[from]);
        Fill();
    }

    public override IReadOnlyList<string> Files => _files;
    public override string Title => L.T("Join the videos");
    public override string SaveLabel => L.T("Join");
    public override FrameworkElement Preview { get; }
    public override FrameworkElement Controls { get; }
    public override void Reset() { _files.Clear(); _files.AddRange(_original); Fill(); }
    internal override Task Ready() => _ready;
    internal override void DevPrepare() => Move(1, 0);
    protected override PetalAction Choose() => Joiner.Petal();
}

// ======================================================================= trim

sealed class TrimEditor : ChoiceEditor
{
    readonly string _src;
    readonly Image _picture = new() { Stretch = Stretch.Uniform, Margin = new Thickness(6) };
    readonly TextBlock _error = Text("", sub: true);
    readonly Timeline _line = new() { Height = 62, Margin = new Thickness(0, 0, 0, 10) };
    readonly TextBox _from = Field("0:00.0", 92), _to = Field("0:00.0", 92);
    readonly TextBlock _result = Text("", 12.5, sub: true), _about = Text("", 12, sub: true);
    readonly Task _ready;
    Cuts.Plan _plan = new(0);
    double? _want;
    bool _busy, _typing;

    public TrimEditor(string src)
    {
        _src = src;
        _error.HorizontalAlignment = HorizontalAlignment.Center;
        Preview = new Grid { Children = { _picture, _error } };
        _line.Moved += (which, t) =>
        {
            if (which == Timeline.Part.From) _plan.SetFrom(t);
            else if (which == Timeline.Part.To) _plan.SetTo(t);
            _line.At = which switch { Timeline.Part.From => _plan.From, Timeline.Part.To => _plan.To, _ => Math.Clamp(t, 0, _plan.Duration) };
            Show();
        };
        Typed(_from, t => _plan.SetFrom(t), () => _plan.From);
        Typed(_to, t => _plan.SetTo(t), () => _plan.To);
        var dash = Text("–", sub: true);
        dash.Margin = new Thickness(8, 0, 8, 0);
        _result.Margin = new Thickness(14, 0, 0, 0);
        _about.MinHeight = 34; // two lines in the longer languages, so nothing jumps
        Controls = new StackPanel
        {
            Children =
            {
                _line,
                UiKit.Row(UiKit.Icon("\uE892", L.T("Start here (I)"), () => Mark(true)), _from, dash, _to, UiKit.Icon("\uE893", L.T("End here (O)"), () => Mark(false)), _result),
                UiKit.Row(
                    UiKit.Chip(L.T("Keep this part"), "what", true, () => { _plan.Remove = false; Show(); }),
                    UiKit.Chip(L.T("Cut it out"), "what", false, () => { _plan.Remove = true; Show(); }),
                    new Border { Width = 18 },
                    UiKit.Chip(L.T("Exact"), "how", true, () => { _plan.Exact = true; Show(); }),
                    UiKit.Chip(L.T("Fast"), "how", false, () => { _plan.Exact = false; Show(); })),
                _about,
            },
        };
        _ready = Load();
    }

    void Typed(TextBox box, Action<double> set, Func<double> get)
    {
        void Take()
        {
            // only what was really changed: the box shows tenths, the handles are finer
            if (Cuts.Parse(box.Text) is { } t && box.Text != Cuts.Clock(get())) { set(t); _line.At = get(); }
            Show(force: true);
        }
        box.GotKeyboardFocus += (_, _) => { _typing = true; box.SelectAll(); };
        box.LostKeyboardFocus += (_, _) => { _typing = false; Take(); };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Take(); e.Handled = true; } };
    }

    async Task Load()
    {
        try
        {
            var info = await MediaInfo.Read(_src, Stop.Token);
            if (info.Video is not { } v || info.Duration < 2 * Cuts.Plan.Min) { _error.Text = L.T("Couldn't read {0}", Path.GetFileName(_src)); return; }
            _plan = new(info.Duration) { Remove = _plan.Remove, Exact = _plan.Exact };
            _line.Plan = _plan;
            _line.Aspect = v.Width / (double)v.Height;
            _line.Fps = v.Fps;
            Show();
            await Cuts.Strip(_src, info.Duration, Timeline.Frames, 72, (i, png) => _line.Dispatcher.BeginInvoke(() => _line.Set(i, Decode(png))), Stop.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("trim window", ex); _error.Text = L.Saved(ex.Message); }
    }

    void Mark(bool start)
    {
        if (start) _plan.SetFrom(_line.At); else _plan.SetTo(_line.At);
        Show(force: true);
    }

    void Show(bool force = false)
    {
        if (!_typing || force) { _from.Text = Cuts.Clock(_plan.From); _to.Text = Cuts.Clock(_plan.To); }
        _result.Text = L.T("Result: {0}", Cuts.Clock(_plan.Result));
        _about.Text = _plan.Exact ? L.T("Exact: cuts on the very frame; the video is encoded again")
            : L.T("Fast: nothing is encoded and no quality lost, but it can only cut near key frames, often a second or two away");
        _line.InvalidateVisual();
        if (_plan.Duration > 0) _ = Seek(_line.At);
    }

    /// <summary>Only the newest wish counts: dragging asks for far more frames than ffmpeg can fetch.</summary>
    async Task Seek(double t)
    {
        _want = Math.Clamp(t, 0, Math.Max(0, _plan.Duration - 1.5 / _line.Fps));
        if (_busy) return;
        _busy = true;
        try
        {
            while (_want is { } at)
            {
                _want = null;
                if (await Cuts.Frame(_src, at, 720, Stop.Token) is { } png) _picture.Source = Decode(png);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Info($"trim window: {ex.Message}"); }
        finally { _busy = false; }
    }

    public override string Title => L.T("Trim the video");
    public override string SaveLabel => L.T("Trim");
    public override FrameworkElement Preview { get; }
    public override FrameworkElement Controls { get; }
    public override void Reset() { _plan.Reset(); _line.At = 0; Show(force: true); }
    internal override Task Ready() => _ready;
    internal override void DevPrepare() { _plan.SetFrom(_plan.Duration * 0.25); _plan.SetTo(_plan.Duration * 0.7); _line.At = _plan.From; Show(); }

    protected override PetalAction Choose() => _plan.Valid ? Cuts.Petal(_plan.From, _plan.To, _plan.Remove, _plan.Exact)
        : throw new ArgumentException(L.En("Move the handles first: nothing is cut yet"));

    public override void OnKey(KeyEventArgs e)
    {
        if (_typing || _plan.Duration <= 0) return;
        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1 : 1 / _line.Fps;
        double? to = e.Key switch { Key.Left => _line.At - step, Key.Right => _line.At + step, Key.Home => 0, Key.End => _plan.Duration, _ => null };
        if (to is { } t) { _line.At = Math.Clamp(t, 0, _plan.Duration); Show(); }
        else if (e.Key == Key.I) Mark(true);
        else if (e.Key == Key.O) Mark(false);
        else return;
        e.Handled = true;
    }
}

/// <summary>The filmstrip with a start and an end handle and a playhead.</summary>
sealed class Timeline : FrameworkElement
{
    public enum Part { None, From, To, Head }
    public const int Frames = 14;
    const double Grip = 12;

    readonly ImageSource?[] _strip = new ImageSource?[Frames];
    Part _drag;

    public Cuts.Plan Plan = new(0);
    public double At, Aspect = 16 / 9.0, Fps = 30;
    public event Action<Part, double>? Moved;

    public Timeline() { Cursor = Cursors.Hand; Focusable = true; FocusVisualStyle = null; }

    public void Set(int i, ImageSource frame) { _strip[i] = frame; InvalidateVisual(); }

    double Span => Math.Max(1, ActualWidth - 2 * Grip);
    double X(double t) => Grip + (Plan.Duration > 0 ? t / Plan.Duration * Span : 0);
    double T(double x) => Math.Clamp((x - Grip) / Span, 0, 1) * Plan.Duration;

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        var strip = new Rect(Grip, 4, Span, Math.Max(1, h - 8));
        dc.PushClip(new RectangleGeometry(strip));
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(60, 128, 128, 128)), null, strip);
        // as many as fit at their own shape, each the nearest of the ones we have
        double cell = Math.Max(8, strip.Height * Aspect);
        for (double x = strip.Left; x < strip.Right; x += cell)
        {
            int i = Math.Clamp((int)((x + cell / 2 - strip.Left) / strip.Width * Frames), 0, Frames - 1);
            if (_strip[i] is { } f) dc.DrawImage(f, new Rect(x, strip.Top, cell + 0.5, strip.Height));
        }
        double a = X(Plan.From), b = X(Plan.To);
        var dim = new SolidColorBrush(Color.FromArgb(165, 0, 0, 0));
        if (Plan.Remove) dc.DrawRectangle(dim, null, new Rect(a, strip.Top, Math.Max(0, b - a), strip.Height));
        else
        {
            dc.DrawRectangle(dim, null, new Rect(strip.Left, strip.Top, Math.Max(0, a - strip.Left), strip.Height));
            dc.DrawRectangle(dim, null, new Rect(b, strip.Top, Math.Max(0, strip.Right - b), strip.Height));
        }
        dc.Pop();
        var color = new SolidColorBrush(Plan.Remove ? Color.FromRgb(0xe6, 0x4a, 0x5a) : Theme.Current.AccentA);
        var pen = new Pen(color, 2.5);
        dc.DrawLine(pen, new Point(a, 4), new Point(b, 4));
        dc.DrawLine(pen, new Point(a, h - 4), new Point(b, h - 4));
        dc.DrawRoundedRectangle(color, null, new Rect(a - Grip, 2, Grip, h - 4), 4, 4);
        dc.DrawRoundedRectangle(color, null, new Rect(b, 2, Grip, h - 4), 4, 4);
        var mark = new Pen(Brushes.White, 1.5);
        dc.DrawLine(mark, new Point(a - Grip / 2, h / 2 - 7), new Point(a - Grip / 2, h / 2 + 7));
        dc.DrawLine(mark, new Point(b + Grip / 2, h / 2 - 7), new Point(b + Grip / 2, h / 2 + 7));
        double p = X(At);
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), 4), new Point(p, 1), new Point(p, h - 1));
        dc.DrawLine(new Pen(Brushes.White, 2), new Point(p, 1), new Point(p, h - 1));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        double x = e.GetPosition(this).X, a = X(Plan.From), b = X(Plan.To);
        // the handles sit outside of the chosen part, so they stay apart even when it is tiny
        _drag = x >= a - Grip - 3 && x <= a + 2 ? Part.From : x >= b - 2 && x <= b + Grip + 3 ? Part.To : Part.Head;
        CaptureMouse();
        Moved?.Invoke(_drag, Value(x));
        e.Handled = true;
    }

    double Value(double x) => T(_drag == Part.From ? x + Grip / 2 : _drag == Part.To ? x - Grip / 2 : x);

    protected override void OnMouseMove(MouseEventArgs e) { if (_drag != Part.None) Moved?.Invoke(_drag, Value(e.GetPosition(this).X)); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { _drag = Part.None; ReleaseMouseCapture(); }
    protected override void OnLostMouseCapture(MouseEventArgs e) => _drag = Part.None;
}
