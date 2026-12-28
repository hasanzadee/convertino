using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Convertino.Editors;
using Convertino.Services;
using FontWeight = Avalonia.Media.FontWeight;
using Orientation = Avalonia.Layout.Orientation;
using TextAlignment = Avalonia.Media.TextAlignment;

namespace Convertino.Ui;

/// <summary>The petals that open a window of their own but aren't image editors: Rename, To phone, Shelf (their logic is in the core).</summary>
public static class HandyHost
{
    public static Func<Job, Task>? ById(string id) => id switch
    {
        "rename" => Rename,
        "phone" => Phone,
        "do" => DoIt,
        "ask" => Ask,
        "shelf" => job =>
        {
            Shelf.Add(job.Inputs);
            ShelfWindow.Open(new PixelPoint(job.Where.X, job.Where.Y));
            job.Silent = true;
            return Task.CompletedTask;
        },
        _ => null,
    };

    static async Task Rename(Job job)
    {
        var w = new RenameWindow(job.Inputs);
        w.Show();
        w.Activate();
        await w.Done;
        if (w.Renamed == 0) { job.Silent = true; return; }
        // never in job.Outputs: these are the user's own files, and a cancelled job deletes its outputs
        job.Title = L.N(w.Renamed, "{0} file renamed", "{0} files renamed");
        job.Summary = L.T("Undo is in the panel and in this petal");
    }

    /// <summary>The steps run as any petal does, with a card that shows progress and can cancel.</summary>
    static async Task DoIt(Job job)
    {
        var w = new DoWindow(job.Inputs);
        w.Show();
        w.Activate();
        await w.Done;
        job.Silent = true;
        if (w.Result is { } plan) _ = Jobs.Start(Services.DoIt.Petal(plan, job.Inputs), job.Inputs, job.Where);
    }

    static async Task Ask(Job job)
    {
        var w = new AskWindow(job.Inputs[0]);
        w.Show();
        w.Activate();
        await w.Done;
        job.Silent = true;
    }

    static async Task Phone(Job job)
    {
        var w = new PhoneWindow(job.Inputs, receive: false);
        w.Show();
        w.Activate();
        await w.Done;
        HandyText.PhoneDone(job, w.Share);
    }

    /// <summary>"Receive from a phone" in the panel and the tray menu.</summary>
    public static void Receive()
    {
        var w = new PhoneWindow([], receive: true);
        w.Show();
        w.Activate();
    }
}

public abstract class HandyWindow : Window
{
    readonly TaskCompletionSource _done = new();
    public Task Done => _done.Task;

    protected static IBrush B(Color c) => Skin.Solid_(c);
    protected static Skin T => Skin.Current;

    protected HandyWindow(string title, double width, double height)
    {
        Title = title;
        Width = width;
        Height = height;
        Background = B(T.Window);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        using (var ms = new MemoryStream()) { AppIcon.Render(64).Save(ms, PngBitmapEncoderOptions.Default); ms.Position = 0; Icon = new WindowIcon(ms); }
        Closed += (_, _) => _done.TrySetResult();
        // not the shelf: it stays until it's closed, and on X11 the Escape that closes the flower gets here too
        KeyDown += (_, e) => { if (e.Key == Key.Escape && this is not ShelfWindow) { e.Handled = true; Close(); } };
    }

    protected static TextBlock Text(string text, double size, bool dim = false) => new() { Text = text, FontSize = size, Foreground = B(dim ? T.SubText : T.Text) };

    protected static TextBlock Para(string text, double size, bool dim = true)
    {
        var t = Text(text, size, dim);
        t.TextWrapping = TextWrapping.Wrap;
        t.TextAlignment = TextAlignment.Center;
        t.Margin = new Thickness(0, 8, 0, 0);
        return t;
    }

    protected static TextBox Box(string text, double width = double.NaN) => new()
    {
        Text = text, Width = width, FontSize = 13, MinHeight = 30, MinWidth = 0, Padding = new Thickness(8, 5, 8, 5), CornerRadius = new CornerRadius(7), MaxLength = 300, VerticalAlignment = VerticalAlignment.Center,
    };

    protected static Button Accent(string text, Action click)
    {
        var b = new Button { Content = text, MinWidth = 100, FontWeight = FontWeight.SemiBold, Background = T.AccentGradient(), Foreground = B(T.AccentText), HorizontalContentAlignment = HorizontalAlignment.Center };
        b.Click += (_, _) => click();
        return b;
    }

    protected static IBrush Well => B(T.IsDark ? Color.FromArgb(70, 0, 0, 0) : Color.FromArgb(18, 0, 0, 0));

    /// <summary>Dev: draw the content of the shown window into a PNG.</summary>
    internal async Task Snapshot(string path)
    {
        for (int i = 0; i < 4; i++) { UpdateLayout(); await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ContextIdle); }
        var bmp = new RenderTargetBitmap(new PixelSize((int)Bounds.Width, (int)Bounds.Height), new Vector(96, 96));
        bmp.Render(this);
        bmp.Save(path, PngBitmapEncoderOptions.Default);
    }
}

/// <summary>Rename by a pattern: the options, and every name before and after as you type. Nothing changes until the button.</summary>
public sealed class RenameWindow : HandyWindow
{
    readonly List<string> _files;
    readonly TextBox _pattern = Box("{name}"), _find = Box("", 150), _replace = Box("", 150), _start = Box("1", 56), _step = Box("1", 48);
    readonly ListBox _list = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    readonly TextBlock _status = Text("", 12, dim: true);
    readonly Button _go, _undo;
    readonly DispatcherTimer _soon = new() { Interval = TimeSpan.FromMilliseconds(120) };
    RenameSpec _spec = new();
    List<RenameRow> _plan = [];
    CancellationTokenSource? _planning;
    bool _busy;

    public int Renamed { get; private set; }

    public RenameWindow(IReadOnlyList<string> files) : base(L.T("Rename") + " — " + (files.Count == 1 ? Path.GetFileName(files[0]) : L.N(files.Count, "{0} file", "{0} files")), 780, 640)
    {
        _files = [.. files];
        MinWidth = 560;
        MinHeight = 460;
        _go = Accent(L.T("Rename"), () => _ = Go());
        _undo = Kit.Btn("", () => _ = Undo());

        var tokens = new WrapPanel { Margin = new Thickness(0, 6, 0, 4) };
        foreach (var (label, token) in HandyText.Tokens)
        {
            var b = Kit.Btn("+ " + label, () => Insert(token));
            b.FontSize = 12;
            b.Padding = new Thickness(9, 3, 9, 4);
            b.Margin = new Thickness(0, 0, 6, 4);
            b.CornerRadius = new CornerRadius(7);
            ToolTip.SetTip(b, token);
            tokens.Children.Add(b);
        }
        static WrapPanel Row(params Control[] items)
        {
            var w = new WrapPanel();
            foreach (var i in items) { i.Margin = new Thickness(0, 0, 14, 4); i.VerticalAlignment = VerticalAlignment.Center; w.Children.Add(i); }
            return w;
        }
        StackPanel Chips<V>(string label, string group, IEnumerable<(string Label, V Value)> all, Action<V> set)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(Kit.Label(label));
            bool first = true;
            foreach (var (text, value) in all) { sp.Children.Add(Kit.Chip(text, group, first, () => { set(value); Soon(); })); first = false; }
            return sp;
        }
        static StackPanel With(string label, Control c) => new() { Orientation = Orientation.Horizontal, Children = { Kit.Label(label), c } };
        var match = Kit.Toggle("Aa", false, on => { _spec = _spec with { MatchCase = on }; Soon(); });
        ToolTip.SetTip(match, L.T("Match upper and lower case"));
        _pattern.Margin = new Thickness(0, 5, 0, 0);
        var options = new StackPanel
        {
            Margin = new Thickness(16, 12, 16, 6),
            Children =
            {
                Text(L.T("New name (the extension is kept)"), 12, dim: true), _pattern, tokens,
                Row(With(L.T("Find"), _find), With(L.T("Replace with"), _replace), match),
                Row(Chips(L.T("Letters"), "case", HandyText.Cases, c => _spec = _spec with { Case = c }), Chips(L.T("Extension"), "ext", HandyText.ExtCases, c => _spec = _spec with { ExtCase = c })),
                Row(Chips(L.T("Count"), "order", HandyText.Orders, o => _spec = _spec with { Order = o }), With(L.T("from"), _start), With(L.T("step"), _step)),
            },
        };

        _list.ItemTemplate = new FuncDataTemplate<RenameRow>((r, _) => r == null ? null : RowOf(r));
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(16, 8, 16, 0);
        var footer = new DockPanel { Margin = new Thickness(16, 8, 16, 14), LastChildFill = false };
        var cancel = Kit.Btn(L.T("Cancel"), Close);
        cancel.Margin = new Thickness(6, 0, 8, 0);
        DockPanel.SetDock(_go, Dock.Right);
        DockPanel.SetDock(cancel, Dock.Right);
        footer.Children.Add(_go);
        footer.Children.Add(cancel);
        footer.Children.Add(_undo);

        var all = new DockPanel();
        void Add(Control e, Dock d) { DockPanel.SetDock(e, d); all.Children.Add(e); }
        Add(options, Dock.Top);
        Add(footer, Dock.Bottom);
        Add(_status, Dock.Bottom);
        all.Children.Add(new Border { Child = _list, Margin = new Thickness(16, 0, 16, 0), CornerRadius = new CornerRadius(10), ClipToBounds = true, Background = Well });
        Content = all;

        foreach (var t in new[] { _pattern, _find, _replace, _start, _step }) t.TextChanged += (_, _) => Soon();
        _pattern.KeyDown += (_, e) => { if (e.Key == Key.Enter && _go.IsEnabled) { e.Handled = true; _ = Go(); } };
        _soon.Tick += (_, _) => { _soon.Stop(); _ = Plan(); };
        Opened += (_, _) => { _pattern.Focus(); _pattern.SelectAll(); };
        Closed += (_, _) => { _soon.Stop(); _planning?.Cancel(); };
        Closing += (_, e) => e.Cancel = _busy; // a moment at most: the names are half-way
        Task.Run(Renames.Recover).ContinueWith(_ => Avalonia.Threading.Dispatcher.UIThread.Post(ShowUndo));
        _go.IsEnabled = false;
        Soon();
    }

    static Control RowOf(RenameRow r)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,26,*"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        void At(Control c, int col, int row) { Grid.SetColumn(c, col); Grid.SetRow(c, row); g.Children.Add(c); }
        var from = Text(r.OldName, 12.5, dim: true);
        from.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(from, r.Path);
        At(from, 0, 0);
        var arrow = Text("→", 12, dim: true);
        arrow.HorizontalAlignment = HorizontalAlignment.Center;
        At(arrow, 1, 0);
        var to = Text(r.NewName, 12.5, dim: !r.Changes);
        to.TextTrimming = TextTrimming.CharacterEllipsis;
        if (r.Changes) to.FontWeight = FontWeight.SemiBold;
        ToolTip.SetTip(to, r.NewName);
        At(to, 2, 0);
        if (r.Problem != null) At(new TextBlock { Text = r.Problem, FontSize = 11, Foreground = B(T.Danger), TextWrapping = TextWrapping.Wrap }, 2, 1);
        return g;
    }

    void Insert(string token)
    {
        var text = _pattern.Text ?? "";
        int a = Math.Clamp(Math.Min(_pattern.SelectionStart, _pattern.SelectionEnd), 0, text.Length), b = Math.Clamp(Math.Max(_pattern.SelectionStart, _pattern.SelectionEnd), 0, text.Length);
        _pattern.Text = text[..a] + token + text[b..];
        _pattern.Focus();
        _pattern.SelectionStart = _pattern.SelectionEnd = _pattern.CaretIndex = a + token.Length;
    }

    void Soon() { _soon.Stop(); _soon.Start(); }

    RenameSpec Spec() => _spec with
    {
        Pattern = _pattern.Text ?? "", Find = _find.Text ?? "", Replace = _replace.Text ?? "",
        Start = int.TryParse(_start.Text, out var a) ? a : 1, Step = int.TryParse(_step.Text, out var b) ? b : 1,
    };

    async Task Plan()
    {
        _planning?.Cancel();
        var cts = _planning = new CancellationTokenSource();
        var spec = Spec();
        try
        {
            var plan = await Task.Run(() => Renames.Plan(_files, spec, cts.Token), cts.Token);
            if (cts.IsCancellationRequested || _busy) return;
            _plan = plan;
            _list.ItemsSource = plan;
            var (text, ok, bad) = HandyText.Status(plan);
            Say(text, bad);
            _go.IsEnabled = ok;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("rename plan", ex); Say(L.Saved(ex.Message), true); _go.IsEnabled = false; }
    }

    void Say(string text, bool bad) { _status.Text = text; _status.Foreground = B(bad ? T.Danger : T.SubText); }

    async Task Go()
    {
        if (_busy) return;
        _soon.Stop();
        _planning?.Cancel();
        _busy = true;
        _go.IsEnabled = _undo.IsEnabled = false;
        var spec = Spec();
        try
        {
            // planned afresh: what is on the disk may have changed since the list was drawn
            int n = await Task.Run(() => Renames.Apply(Renames.Plan(_files, spec)));
            _busy = false;
            if (n > 0) { Renamed = n; Close(); return; }
        }
        catch (Exception ex)
        {
            Log.Error("rename", ex);
            _busy = false;
            await Plan();
            Say(Jobs.Friendly(ex), true);
        }
        _undo.IsEnabled = true;
    }

    async Task Undo()
    {
        if (_busy) return;
        _busy = true;
        _go.IsEnabled = _undo.IsEnabled = false;
        var last = Renames.Moved();
        var (text, bad) = await Task.Run(HandyText.DoUndo);
        _busy = false;
        // files in this list that just got their old names back are followed to them
        if (!bad) for (int i = 0; i < _files.Count; i++) if (last.TryGetValue(_files[i], out var old)) _files[i] = old;
        _undo.IsEnabled = true;
        ShowUndo();
        await Plan();
        Say(text, bad);
    }

    void ShowUndo()
    {
        var text = HandyText.Undo();
        _undo.Content = new TextBlock { Text = text ?? "", TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 440 };
        ToolTip.SetTip(_undo, text);
        _undo.IsVisible = text != null;
    }

    /// <summary>Dev self-test: fill in the boxes, wait for the list, and read it.</summary>
    internal async Task<IReadOnlyList<RenameRow>> DevPlan(string pattern, string find = "", string replace = "")
    {
        _pattern.Text = pattern; _find.Text = find; _replace.Text = replace;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ContextIdle); // TextChanged comes later here
        _soon.Stop();
        await Plan();
        return _plan;
    }

    internal bool DevCanGo => _go.IsEnabled;
    internal Task DevGo() => Go();
    internal Task DevUndo() => Undo();
}

/// <summary>The QR code of a share on the local network. Closing the window stops it.</summary>
public sealed class PhoneWindow : HandyWindow
{
    public PhoneShare? Share { get; private set; }
    readonly TextBlock _status = Para("", 13, dim: false);
    readonly Image _qr = new() { Width = 232, Height = 232 };
    readonly TextBox _url = Box("");
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly StackPanel _got = new() { Margin = new Thickness(0, 6, 0, 0) };
    int _shownGot;

    public PhoneWindow(IReadOnlyList<string> files, bool receive, IPAddress? only = null)
        : base(HandyText.PhoneTitle(files.Count > 0) + (files.Count == 0 ? "" : " — " + (files.Count == 1 ? Path.GetFileName(files[0]) : L.N(files.Count, "{0} file", "{0} files"))), 440, 610)
    {
        CanMaximize = false;
        MinWidth = 340;
        var body = new StackPanel { Margin = new Thickness(24, 18, 24, 18) };
        Content = new ScrollViewer { Content = body };

        List<(IPAddress Address, string Name)> addresses = only != null ? [(only, "")] : PhoneShare.Addresses();
        string? problem = addresses.Count == 0 ? HandyText.NoNetwork : null;
        if (problem == null)
            try { Share = new PhoneShare(files, addresses[0].Address, receive); }
            catch (Exception ex) { Log.Error("phone share", ex); problem = Jobs.Friendly(ex); }
        if (Share == null) { body.Children.Add(Para(problem!, 13, dim: false)); Height = 180; return; }

        // black on white whatever the theme, or many phones won't read it
        body.Children.Add(new Border { Background = Brushes.White, CornerRadius = new CornerRadius(14), Padding = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Center, Child = _qr });
        RenderOptions.SetBitmapInterpolationMode(_qr, BitmapInterpolationMode.HighQuality);
        body.Children.Add(Para(HandyText.PhoneHow, 13, dim: false));
        _url.IsReadOnly = true;
        _url.FontSize = 11.5;
        _url.Margin = new Thickness(0, 10, 0, 0);
        _url.TextAlignment = TextAlignment.Center;
        ToolTip.SetTip(_url, L.T("Or type this address into the phone's browser"));
        body.Children.Add(_url);
        if (addresses.Count > 1)
        {
            var chips = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
            foreach (var (address, name) in addresses.Take(6))
            {
                var chip = Kit.Chip(address.ToString(), "net", address.Equals(Share.Address), () => { try { Share.Use(address); } catch (Exception ex) { Log.Error("phone address", ex); } ShowUrl(); });
                ToolTip.SetTip(chip, name);
                chips.Children.Add(chip);
            }
            body.Children.Add(chips);
            body.Children.Add(Para(L.T("The page doesn't open? Pick this computer's other address."), 11.5));
        }
        _status.FontWeight = FontWeight.SemiBold;
        _status.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(_status);
        if (files.Count > 0)
        {
            var take = Kit.Toggle(L.T("Also receive files from the phone"), receive, on => Share.Receive = on);
            ToolTip.SetTip(take, L.T("Received files are in {0}", Share.ReceiveDir));
            take.HorizontalAlignment = HorizontalAlignment.Center;
            take.Margin = new Thickness(0, 10, 0, 0);
            body.Children.Add(take);
        }
        body.Children.Add(_got);
        body.Children.Add(Para(HandyText.PhoneOpen(files.Count > 0), 11.5));

        ShowUrl();
        Share.Changed += () => Dispatcher.UIThread.Post(Update);
        _tick.Tick += (_, _) => Update();
        _tick.Start();
        Closed += (_, _) => { _tick.Stop(); Share.Dispose(); };
        Update();
    }

    void ShowUrl()
    {
        if (Share == null) return;
        _qr.Source = new Bitmap(new MemoryStream(Qr.Png(Share.Url)));
        _url.Text = Share.Url;
    }

    internal void Update()
    {
        if (Share == null) return;
        _status.Text = HandyText.PhoneStatus(Share);
        if (Share.Closed) { _qr.Opacity = .12; _tick.Stop(); }
        var got = Share.Received;
        if (got.Count == _shownGot) return;
        _shownGot = got.Count;
        _got.Children.Clear();
        foreach (var f in got.TakeLast(4))
        {
            var t = Text(Path.GetFileName(f), 12, dim: true);
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            t.TextAlignment = TextAlignment.Center;
            _got.Children.Add(t);
        }
        var open = Kit.Btn(L.T("Show in folder"), () => Platform.Current.Reveal(got[^1]));
        open.HorizontalAlignment = HorizontalAlignment.Center;
        open.Margin = new Thickness(0, 6, 0, 0);
        _got.Children.Add(open);
    }
}

/// <summary>A small window above the others that collects files; see <see cref="Shelf"/>.</summary>
public sealed class ShelfWindow : HandyWindow
{
    static ShelfWindow? _open;
    /// <summary>Opens the flower for these files (set by the app).</summary>
    public static Action<IReadOnlyList<string>>? Flower { get; set; }
    /// <summary>Files were dropped here that a Flatpak can't see.</summary>
    public static Action<IReadOnlyList<string>>? Unseen { get; set; }

    readonly StackPanel _rows = new();
    readonly TextBlock _count = Text("", 12, dim: true), _hint = Para(HandyText.ShelfHint, 12);
    readonly Button _flower, _clear;
    readonly Border _dragAll, _zone;
    bool _dragging;

    static ShelfWindow() { Skin.Changed += Remake; L.Changed += () => Dispatcher.UIThread.Post(Remake); }

    public static void Open(PixelPoint? near = null)
    {
        if (_open != null) { if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal; _open.Topmost = false; _open.Topmost = true; return; }
        var w = new ShelfWindow();
        var screens = (Toasts.ScreensHost ?? w).Screens;
        if ((near is { } n ? screens?.ScreenFromPoint(n) : null) is { } s || (s = screens?.Primary ?? screens?.All.FirstOrDefault()) != null)
        {
            var a = s!.WorkingArea;
            int wpx = (int)(w.Width * s.Scaling), hpx = (int)((w.Height + 40) * s.Scaling), gap = (int)(16 * s.Scaling);
            var p = near is { } q ? new PixelPoint(q.X - wpx / 2, q.Y - hpx / 2) : new PixelPoint(a.Right - wpx - gap, a.Bottom - hpx - gap);
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Position = new PixelPoint(Math.Clamp(p.X, a.X + gap, Math.Max(a.X + gap, a.Right - wpx - gap)), Math.Clamp(p.Y, a.Y + gap, Math.Max(a.Y + gap, a.Bottom - hpx - gap)));
        }
        Track(w);
        w.Show();
    }

    static void Track(ShelfWindow w)
    {
        _open = w;
        w.Closed += (_, _) => { if (_open == w) _open = null; };
    }

    /// <summary>Theme or language changed: the open window is made again where it was.</summary>
    static void Remake()
    {
        if (_open is not { } old) return;
        var w = new ShelfWindow { WindowStartupLocation = WindowStartupLocation.Manual, Position = old.Position, Width = old.Width, Height = old.Height };
        Track(w);
        w.Show();
        old.Close();
    }

    internal ShelfWindow() : base(L.T("Shelf"), 300, 360)
    {
        MinWidth = 240;
        MinHeight = 220;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        CanMaximize = false;
        _flower = Accent(L.T("Open the flower"), () => Flower?.Invoke(Shelf.Files()));
        _flower.HorizontalAlignment = HorizontalAlignment.Stretch;
        _clear = Kit.Btn(L.T("Clear"), Shelf.Clear);
        _clear.Margin = new Thickness(6, 0, 0, 0);

        var drag = Text(L.T("Drag all out"), 12.5);
        drag.HorizontalAlignment = HorizontalAlignment.Center;
        _dragAll = new Border
        {
            Child = drag, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 8), Margin = new Thickness(12, 8, 12, 0), Cursor = new Cursor(StandardCursorType.SizeAll),
            Background = B(Skin.WithA(T.SubText, .12)), BorderBrush = B(Skin.WithA(T.SubText, .2)), BorderThickness = new Thickness(1),
        };
        Draggable(_dragAll, Shelf.Files);

        _hint.VerticalAlignment = VerticalAlignment.Center;
        _hint.Margin = new Thickness(16);
        _zone = new Border { CornerRadius = new CornerRadius(10), Margin = new Thickness(12, 0, 12, 0), Padding = new Thickness(4), BorderThickness = new Thickness(1.5), BorderBrush = Brushes.Transparent, Background = Well };
        _zone.Child = new Panel { Children = { new ScrollViewer { Content = _rows }, _hint } };

        var buttons = new Grid { Margin = new Thickness(12, 8, 12, 12), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(_clear, 1);
        buttons.Children.Add(_flower);
        buttons.Children.Add(_clear);
        _count.Margin = new Thickness(18, 10, 12, 6);

        var all = new DockPanel { Background = Brushes.Transparent };
        void Add(Control e, Dock d) { DockPanel.SetDock(e, d); all.Children.Add(e); }
        Add(_count, Dock.Top);
        Add(buttons, Dock.Bottom);
        Add(_dragAll, Dock.Bottom);
        all.Children.Add(_zone);
        Content = all;

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, Over);
        AddHandler(DragDrop.DragOverEvent, Over);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => _zone.BorderBrush = Brushes.Transparent);
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            _zone.BorderBrush = Brushes.Transparent;
            if (!_dragging && FilesOf(e) is { Count: > 0 } f)
            {
                f = [.. f.Select(Package.RealPath)];
                if (Package.Hidden(f) is { Count: > 0 } hidden) Unseen?.Invoke(hidden);
                Shelf.Add(f.Where(p => File.Exists(p) || Directory.Exists(p)).Except(Package.Hidden(f)).ToList());
            }
            e.Handled = true;
        });
        void Changed() => Dispatcher.UIThread.Post(Fill);
        Shelf.Changed += Changed;
        Closed += (_, _) => Shelf.Changed -= Changed;
        Activated += (_, _) => Fill(); // files deleted meanwhile
        Fill();
    }

    void Over(object? sender, DragEventArgs e)
    {
        bool ok = !_dragging && e.DataTransfer.Contains(DataFormat.File);
        // never "move": the source would delete its files
        e.DragEffects = !ok ? DragDropEffects.None : e.DragEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : e.DragEffects & DragDropEffects.Link;
        _zone.BorderBrush = ok ? B(T.AccentA) : Brushes.Transparent;
        e.Handled = true;
    }

    static List<string>? FilesOf(DragEventArgs e)
    {
        try { return e.DataTransfer.TryGetFiles()?.Select(i => i.TryGetLocalPath()).OfType<string>().ToList(); }
        catch (Exception ex) { Log.Error("shelf drop", ex); return null; }
    }

    /// <summary>Press and move to drag files out. Copy or link only: "move" would let the target take the originals away.</summary>
    void Draggable(Control c, Func<List<string>> files)
    {
        PointerPressedEventArgs? press = null;
        Point from = default;
        c.PointerPressed += (_, e) => { if (e.GetCurrentPoint(c).Properties.IsLeftButtonPressed) { press = e; from = e.GetPosition(this); } };
        c.PointerReleased += (_, _) => press = null;
        c.PointerMoved += async (_, e) =>
        {
            if (press is not { } start || _dragging) return;
            var d = e.GetPosition(this) - from;
            if (Math.Abs(d.X) < 5 && Math.Abs(d.Y) < 5) return;
            press = null;
            _dragging = true;
            try
            {
                var data = new DataTransfer();
                foreach (var f in files())
                {
                    IStorageItem? item = Directory.Exists(f) ? await StorageProvider.TryGetFolderFromPathAsync(f) : await StorageProvider.TryGetFileFromPathAsync(f);
                    if (item != null) data.Add(DataTransferItem.CreateFile(item));
                }
                if (data.Items.Count > 0) await DragDrop.DoDragDropAsync(start, data, DragDropEffects.Copy | DragDropEffects.Link);
            }
            catch (Exception ex) { Log.Error("shelf drag", ex); }
            finally { _dragging = false; }
        };
    }

    void Fill()
    {
        var files = Shelf.Files();
        _rows.Children.Clear();
        const int shown = 200;
        foreach (var f in files.Take(shown))
        {
            var x = new Button
            {
                Width = 26, Height = 24, Padding = new Thickness(0), Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                Content = new IconView { Key = "x", Width = 10, Height = 10, Brush = B(T.SubText) },
            };
            ToolTip.SetTip(x, L.T("Take it off the shelf (the file stays)"));
            x.Click += (_, _) => Shelf.Remove(f);
            var name = Text(Path.GetFileName(f), 12.5);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.VerticalAlignment = VerticalAlignment.Center;
            var icon = new IconView { Key = Directory.Exists(f) ? "folder" : "file", Width = 14, Height = 14, Brush = B(T.SubText), Margin = new Thickness(6, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            var row = new DockPanel { Background = Brushes.Transparent, Margin = new Thickness(0, 1, 0, 1) };
            ToolTip.SetTip(row, f);
            DockPanel.SetDock(x, Dock.Right);
            row.Children.Add(x);
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);
            row.Children.Add(name);
            Draggable(row, () => [f]);
            _rows.Children.Add(row);
        }
        if (files.Count > shown) _rows.Children.Add(Text("  " + L.T("and {0} more", files.Count - shown), 12, dim: true));
        bool any = files.Count > 0;
        _count.Text = HandyText.ShelfCount(files.Count);
        _hint.IsVisible = !any;
        _flower.IsEnabled = _clear.IsEnabled = _dragAll.IsEnabled = any;
        _dragAll.Opacity = any ? 1 : .45;
    }
}
