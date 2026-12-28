using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Convertino.Editors;
using Convertino.Native;
using Convertino.Services;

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
            ShelfWindow.Open(new POINT(job.Where.X, job.Where.Y));
            job.Silent = true;
            return Task.CompletedTask;
        },
        _ => null,
    };

    static async Task Rename(Job job)
    {
        var w = new RenameWindow(job.Inputs);
        w.ShowNear(new POINT(job.Where.X, job.Where.Y));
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
        w.ShowNear(new POINT(job.Where.X, job.Where.Y));
        await w.Done;
        job.Silent = true;
        if (w.Result is { } plan) _ = Jobs.Start(Services.DoIt.Petal(plan, job.Inputs), job.Inputs, job.Where);
    }

    static async Task Ask(Job job)
    {
        var w = new AskWindow(job.Inputs[0]);
        w.ShowNear(new POINT(job.Where.X, job.Where.Y));
        await w.Done;
        job.Silent = true;
    }

    static async Task Phone(Job job)
    {
        var w = new PhoneWindow(job.Inputs, receive: false);
        w.ShowNear(new POINT(job.Where.X, job.Where.Y));
        await w.Done;
        HandyText.PhoneDone(job, w.Share);
    }

    /// <summary>"Receive from a phone" in the panel and the tray menu.</summary>
    public static void Receive() => new PhoneWindow([], receive: true).ShowNear(Win32.Cursor);
}

/// <summary>A themed window with the editors' look: a title bar and whatever the window is for.</summary>
public abstract class HandyWindow : Window
{
    protected readonly Border Root = new();
    readonly TaskCompletionSource _done = new();
    public Task Done => _done.Task;

    static readonly FontFamily Face = new("Segoe UI Variable Text, Segoe UI");

    protected HandyWindow(string title, double width, double height)
    {
        Title = title;
        WindowStyle = WindowStyle.SingleBorderWindow;
        Background = Brushes.Transparent;
        Width = width;
        Height = height;
        UseLayoutRounding = true;
        Icon = AppIcon.Render(64);
        FontFamily = Face;
        System.Windows.Documents.TextElement.SetFontFamily(Root, Face);
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 42, GlassFrameThickness = new Thickness(-1), ResizeBorderThickness = new Thickness(6), UseAeroCaptionButtons = false, CornerRadius = new CornerRadius(0) });
        Content = Root;
        SourceInitialized += (_, _) => EditorShell.ApplyBackdrop(this, Root);
        StateChanged += (_, _) => Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        Closed += (_, _) => _done.TrySetResult();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && this is not ShelfWindow) { Close(); e.Handled = true; } };
    }

    protected DockPanel TitleBar(string title, string subtitle = "")
    {
        var close = UiKit.Icon("\uE711", L.T("Close (Esc)"), Close);
        close.FontSize = 11;
        WindowChrome.SetIsHitTestVisibleInChrome(close, true);
        var bar = new DockPanel { Height = 42, Margin = new Thickness(16, 0, 6, 0) };
        DockPanel.SetDock(close, Dock.Right);
        bar.Children.Add(close);
        bar.Children.Add(new Image { Source = new DrawingImage(AppIcon.Drawing(Theme.Current)), Width = 18, Height = 18, Margin = new Thickness(0, 0, 10, 0) });
        var text = Text(title, 14);
        text.FontWeight = FontWeights.SemiBold;
        text.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(text);
        var sub = Text(subtitle, 12, dim: true);
        sub.VerticalAlignment = VerticalAlignment.Center;
        sub.Margin = new Thickness(10, 1, 6, 0);
        sub.TextTrimming = TextTrimming.CharacterEllipsis;
        bar.Children.Add(sub);
        return bar;
    }

    protected static TextBlock Text(string text, double size, bool dim = false)
    {
        var t = new TextBlock { Text = text, FontSize = size };
        t.SetResourceReference(TextBlock.ForegroundProperty, dim ? "Convertino.SubText" : "Convertino.Text");
        return t;
    }

    protected static TextBox Box(string text, double width = double.NaN)
    {
        var box = new TextBox
        {
            Text = text, Width = width, FontSize = 13, Padding = new Thickness(7, 4, 7, 5), Template = Flyout.FieldTemplate(), BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center, MaxLength = 300,
        };
        box.SetResourceReference(ForegroundProperty, "Convertino.Text");
        box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Convertino.Text");
        box.SetResourceReference(BackgroundProperty, "Convertino.Surface");
        box.SetResourceReference(BorderBrushProperty, "Convertino.Border");
        return box;
    }

    protected static Button Accent(string text, Action click)
    {
        var b = new Button { Content = text, Style = (Style)Application.Current.Resources["Convertino.AccentButton"], MinWidth = 100 };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Beside a screen point, inside that monitor's work area.</summary>
    public void ShowNear(POINT p)
    {
        var (work, _, scale) = Win32.MonitorAt(p);
        Width = Math.Min(Width, work.Width / scale - 24);
        Height = Math.Min(Height, work.Height / scale - 24);
        WindowStartupLocation = WindowStartupLocation.Manual;
        double left = Math.Clamp(p.X / scale - Width / 2, work.Left / scale + 12, work.Right / scale - Width - 12);
        double top = Math.Clamp(p.Y / scale - Height / 2, work.Top / scale + 12, work.Bottom / scale - Height - 12);
        Left = left; Top = top;
        Show();
        var hwnd = new WindowInteropHelper(this).Handle;
        // WPF positions in system-DPI units; re-place by pixels so mixed-DPI monitors land right
        Win32.SetWindowPos(hwnd, IntPtr.Zero, (int)(left * scale), (int)(top * scale), 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | (ShowActivated ? 0 : Win32.SWP_NOACTIVATE));
        if (!ShowActivated) return;
        Win32.ForceForeground(hwnd);
        Activate();
    }

    /// <summary>Dev: draw the content into a PNG without ever showing the window.</summary>
    internal void Snapshot(string path)
    {
        const double k = 1.5;
        Content = null;
        var c = Theme.Current.Window;
        c.A = 255;
        Root.Background = new SolidColorBrush(c);
        for (int i = 0; i < 3; i++)
        {
            Root.Measure(new Size(Width, Height));
            Root.Arrange(new Rect(0, 0, Width, Height));
            Root.UpdateLayout();
            Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        }
        var bmp = new RenderTargetBitmap((int)(Width * k), (int)(Height * k), 96 * k, 96 * k, PixelFormats.Pbgra32);
        bmp.Render(Root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using (var fs = File.Create(path)) enc.Save(fs);
        Content = Root;
    }
}

/// <summary>Rename by a pattern: the options, and every name before and after as you type. Nothing changes until the button.</summary>
public sealed class RenameWindow : HandyWindow
{
    readonly List<string> _files;
    readonly TextBox _pattern = Box("{name}"), _find = Box("", 150), _replace = Box("", 150), _start = Box("1", 52), _step = Box("1", 44);
    readonly ListBox _list = new();
    readonly TextBlock _status = Text("", 12, dim: true);
    readonly Button _go, _undo;
    readonly DispatcherTimer _soon = new() { Interval = TimeSpan.FromMilliseconds(120) };
    RenameSpec _spec = new();
    List<RenameRow> _plan = [];
    CancellationTokenSource? _planning;
    bool _busy;

    public int Renamed { get; private set; }

    public RenameWindow(IReadOnlyList<string> files) : base(L.T("Rename"), 760, 640)
    {
        _files = [.. files];
        MinWidth = 560;
        MinHeight = 440;
        _go = Accent(L.T("Rename"), () => _ = Go());
        _undo = UiKit.Btn("", () => _ = Undo());

        var tokens = new WrapPanel { Margin = new Thickness(0, 6, 0, 6) };
        foreach (var (label, token) in HandyText.Tokens)
        {
            var b = UiKit.Btn("+ " + label, () => Insert(token));
            b.FontSize = 12;
            b.Padding = new Thickness(9, 3, 9, 4);
            b.Margin = new Thickness(0, 0, 6, 4);
            b.ToolTip = token;
            tokens.Children.Add(b);
        }
        static WrapPanel Row(params FrameworkElement[] items)
        {
            var w = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
            foreach (var i in items) { i.Margin = new Thickness(0, 0, 14, 6); i.VerticalAlignment = VerticalAlignment.Center; w.Children.Add(i); }
            return w;
        }
        StackPanel Chips<T>(string label, string group, IEnumerable<(string Label, T Value)> all, Action<T> set)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(UiKit.Label(label));
            bool first = true;
            foreach (var (text, value) in all) { sp.Children.Add(UiKit.Chip(text, group, first, () => { set(value); Soon(); })); first = false; }
            return sp;
        }
        static StackPanel With(string label, UIElement e) => new() { Orientation = Orientation.Horizontal, Children = { UiKit.Label(label), e } };
        var options = new StackPanel { Margin = new Thickness(16, 2, 16, 4) };
        options.Children.Add(Text(L.T("New name (the extension is kept)"), 12, dim: true));
        _pattern.Margin = new Thickness(0, 5, 0, 0);
        options.Children.Add(_pattern);
        options.Children.Add(tokens);
        options.Children.Add(Row(With(L.T("Find"), _find), With(L.T("Replace with"), _replace), UiKit.Toggle("Aa", false, on => { _spec = _spec with { MatchCase = on }; Soon(); }, L.T("Match upper and lower case"))));
        options.Children.Add(Row(Chips(L.T("Letters"), "case", HandyText.Cases, c => _spec = _spec with { Case = c }), Chips(L.T("Extension"), "ext", HandyText.ExtCases, c => _spec = _spec with { ExtCase = c })));
        options.Children.Add(Row(Chips(L.T("Count"), "order", HandyText.Orders, o => _spec = _spec with { Order = o }), With(L.T("from"), _start), With(L.T("step"), _step)));

        _list.ItemTemplate = RowTemplate();
        _list.Background = Brushes.Transparent;
        _list.BorderThickness = new Thickness(0);
        _list.Focusable = false;
        _list.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _list.ItemContainerStyle = (Style)XamlReader.Parse("""<Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="ListBoxItem"><Setter Property="Focusable" Value="False"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ListBoxItem"><ContentPresenter/></ControlTemplate></Setter.Value></Setter></Style>""");
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
        var box = new Border { Child = _list, Margin = new Thickness(16, 0, 16, 0), CornerRadius = new CornerRadius(10), Padding = new Thickness(4) };
        box.SetResourceReference(Border.BackgroundProperty, "Convertino.Canvas");

        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(16, 8, 16, 0);
        var footer = new DockPanel { Margin = new Thickness(16, 8, 16, 14), LastChildFill = false };
        DockPanel.SetDock(_go, Dock.Right);
        footer.Children.Add(_go);
        var cancel = UiKit.Btn(L.T("Cancel"), Close);
        cancel.Padding = new Thickness(16, 7, 16, 7);
        cancel.Margin = new Thickness(6, 0, 8, 0);
        DockPanel.SetDock(cancel, Dock.Right);
        footer.Children.Add(cancel);
        footer.Children.Add(_undo);

        var all = new DockPanel();
        void Add(FrameworkElement e, Dock d) { DockPanel.SetDock(e, d); all.Children.Add(e); }
        Add(TitleBar(L.T("Rename"), _files.Count == 1 ? Path.GetFileName(_files[0]) : L.N(_files.Count, "{0} file", "{0} files")), Dock.Top);
        Add(options, Dock.Top);
        Add(footer, Dock.Bottom);
        Add(_status, Dock.Bottom);
        all.Children.Add(box);
        Root.Child = all;

        foreach (var t in new[] { _pattern, _find, _replace, _start, _step }) t.TextChanged += (_, _) => Soon();
        _pattern.KeyDown += (_, e) => { if (e.Key == Key.Enter && _go.IsEnabled) { e.Handled = true; _ = Go(); } };
        _soon.Tick += (_, _) => { _soon.Stop(); _ = Plan(); };
        Loaded += (_, _) => { _pattern.Focus(); _pattern.SelectAll(); };
        Closed += (_, _) => { _soon.Stop(); _planning?.Cancel(); };
        Closing += (_, e) => e.Cancel = _busy; // a moment at most: the names are half-way
        Task.Run(Renames.Recover).ContinueWith(_ => Dispatcher.BeginInvoke(ShowUndo));
        _go.IsEnabled = false;
        Soon();
    }

    static DataTemplate RowTemplate() => (DataTemplate)XamlReader.Parse("""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Grid Margin="8,3,8,3">
            <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="26"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
            <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
            <TextBlock Text="{Binding OldName, Mode=OneWay}" ToolTip="{Binding Path, Mode=OneWay}" FontSize="12.5" Foreground="{DynamicResource Convertino.SubText}" TextTrimming="CharacterEllipsis"/>
            <TextBlock Grid.Column="1" Text="→" FontSize="12" Foreground="{DynamicResource Convertino.SubText}" HorizontalAlignment="Center"/>
            <TextBlock x:Name="to" Grid.Column="2" Text="{Binding NewName, Mode=OneWay}" ToolTip="{Binding NewName, Mode=OneWay}" FontSize="12.5" FontWeight="SemiBold" Foreground="{DynamicResource Convertino.Text}" TextTrimming="CharacterEllipsis"/>
            <TextBlock x:Name="why" Grid.Row="1" Grid.Column="2" Text="{Binding Problem, Mode=OneWay}" FontSize="11" Foreground="DANGER" TextWrapping="Wrap"/>
          </Grid>
          <DataTemplate.Triggers>
            <DataTrigger Binding="{Binding Problem, Mode=OneWay}" Value="{x:Null}"><Setter TargetName="why" Property="Visibility" Value="Collapsed"/></DataTrigger>
            <DataTrigger Binding="{Binding Changes, Mode=OneWay}" Value="False"><Setter TargetName="to" Property="Opacity" Value=".55"/><Setter TargetName="to" Property="FontWeight" Value="Normal"/></DataTrigger>
          </DataTemplate.Triggers>
        </DataTemplate>
        """.Replace("DANGER", Theme.Current.Danger.ToString()));

    void Insert(string token)
    {
        int at = _pattern.SelectionStart;
        _pattern.Text = _pattern.Text.Remove(at, _pattern.SelectionLength).Insert(at, token);
        _pattern.Focus();
        _pattern.Select(at + token.Length, 0);
    }

    void Soon() { _soon.Stop(); _soon.Start(); }

    RenameSpec Spec() => _spec with
    {
        Pattern = _pattern.Text, Find = _find.Text, Replace = _replace.Text,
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

    void Say(string text, bool bad)
    {
        _status.Text = text;
        if (bad) _status.Foreground = new SolidColorBrush(Theme.Current.Danger);
        else _status.SetResourceReference(TextBlock.ForegroundProperty, "Convertino.SubText");
    }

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
        _undo.Content = new TextBlock { Text = text ?? "", TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 440, ToolTip = text };
        _undo.Padding = new Thickness(12, 7, 12, 7);
        _undo.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Dev self-test: fill in the boxes, wait for the list, and read it.</summary>
    internal async Task<IReadOnlyList<RenameRow>> DevPlan(string pattern, string find = "", string replace = "")
    {
        _pattern.Text = pattern; _find.Text = find; _replace.Text = replace;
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
    readonly TextBlock _status = Text("", 13);
    readonly Image _qr = new() { Width = 232, Height = 232 };
    readonly TextBox _url = Box("");
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly StackPanel _got = new() { Margin = new Thickness(0, 6, 0, 0) };
    int _shownGot;

    public PhoneWindow(IReadOnlyList<string> files, bool receive, IPAddress? only = null) : base(HandyText.PhoneTitle(files.Count > 0), 440, 640)
    {
        ResizeMode = ResizeMode.CanMinimize;
        var body = new StackPanel { Margin = new Thickness(24, 4, 24, 18) };
        var all = new DockPanel();
        var bar = TitleBar(Title, files.Count == 0 ? "" : files.Count == 1 ? Path.GetFileName(files[0]) : L.N(files.Count, "{0} file", "{0} files"));
        DockPanel.SetDock(bar, Dock.Top);
        all.Children.Add(bar);
        all.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Root.Child = all;

        static TextBlock Para(string text, double size, bool dim = true)
        {
            var t = Text(text, size, dim);
            t.TextWrapping = TextWrapping.Wrap;
            t.TextAlignment = TextAlignment.Center;
            t.Margin = new Thickness(0, 8, 0, 0);
            return t;
        }

        List<(IPAddress Address, string Name)> addresses = only != null ? [(only, "")] : PhoneShare.Addresses();
        string? problem = addresses.Count == 0 ? HandyText.NoNetwork : null;
        if (problem == null)
            try { Share = new PhoneShare(files, addresses[0].Address, receive); }
            catch (Exception ex) { Log.Error("phone share", ex); problem = Jobs.Friendly(ex); }
        if (Share == null) { body.Children.Add(Para(problem!, 13, dim: false)); Height = 200; return; }

        // black on white whatever the theme, or many phones won't read it
        body.Children.Add(new Border { Background = Brushes.White, CornerRadius = new CornerRadius(14), Padding = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Center, Child = _qr });
        RenderOptions.SetBitmapScalingMode(_qr, BitmapScalingMode.HighQuality);
        body.Children.Add(Para(HandyText.PhoneHow, 13, dim: false));
        _url.IsReadOnly = true;
        _url.FontSize = 11.5;
        _url.Margin = new Thickness(0, 10, 0, 0);
        _url.TextAlignment = TextAlignment.Center;
        _url.ToolTip = L.T("Or type this address into the phone's browser");
        _url.GotKeyboardFocus += (_, _) => _url.SelectAll();
        body.Children.Add(_url);
        if (addresses.Count > 1)
        {
            var chips = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
            foreach (var (address, name) in addresses.Take(6))
            {
                var chip = UiKit.Chip(address.ToString(), "net", address.Equals(Share.Address), () => { try { Share.Use(address); } catch (Exception ex) { Log.Error("phone address", ex); } ShowUrl(); });
                chip.ToolTip = name;
                chip.Margin = new Thickness(3);
                chips.Children.Add(chip);
            }
            body.Children.Add(chips);
            body.Children.Add(Para(L.T("The page doesn't open? Pick this computer's other address."), 11.5));
        }
        _status.TextAlignment = TextAlignment.Center;
        _status.TextWrapping = TextWrapping.Wrap;
        _status.FontWeight = FontWeights.SemiBold;
        _status.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(_status);
        if (files.Count > 0)
        {
            var take = UiKit.Toggle(L.T("Also receive files from the phone"), receive, on => Share.Receive = on, L.T("Received files are in {0}", Share.ReceiveDir));
            take.HorizontalAlignment = HorizontalAlignment.Center;
            take.Margin = new Thickness(0, 10, 0, 0);
            body.Children.Add(take);
        }
        body.Children.Add(_got);
        body.Children.Add(Para(HandyText.PhoneOpen(files.Count > 0), 11.5));

        ShowUrl();
        Share.Changed += () => Dispatcher.BeginInvoke(Update);
        _tick.Tick += (_, _) => Update();
        _tick.Start();
        Closed += (_, _) => { _tick.Stop(); Share.Dispose(); };
        Update();
    }

    void ShowUrl()
    {
        if (Share == null) return;
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.StreamSource = new MemoryStream(Qr.Png(Share.Url));
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        _qr.Source = bmp;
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
        var open = UiKit.Btn(L.T("Show in folder"), () => Native.Shell.Reveal(got[^1]));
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

    readonly StackPanel _rows = new();
    readonly TextBlock _count = Text("", 12, dim: true), _hint = Text(HandyText.ShelfHint, 12, dim: true);
    readonly Button _flower, _clear;
    readonly Border _dragAll, _zone;
    bool _dragging;

    static ShelfWindow() { Theme.Changed += Remake; L.Changed += Remake; }

    public static void Open(POINT? near = null)
    {
        if (_open != null)
        {
            if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
            _open.Topmost = false; // back above other topmost windows
            _open.Topmost = true;
            return;
        }
        Track(new ShelfWindow());
        if (near is { } p) { _open!.ShowNear(p); return; }
        // from the tray: the bottom right corner
        var (work, _, scale) = Win32.MonitorAt(Win32.Cursor);
        _open!.ShowNear(new POINT((int)(work.Right - 160 * scale), (int)(work.Bottom - 200 * scale)));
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
        var w = new ShelfWindow { Left = old.Left, Top = old.Top, Width = old.Width, Height = old.Height, WindowStartupLocation = WindowStartupLocation.Manual };
        Track(w);
        w.Show();
        old.Close();
    }

    internal ShelfWindow() : base(L.T("Shelf"), 300, 380)
    {
        MinWidth = 240;
        MinHeight = 240;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        AllowDrop = true;
        _flower = Accent(L.T("Open the flower"), () => Flower?.Invoke(Shelf.Files()));
        _clear = UiKit.Btn(L.T("Clear"), Shelf.Clear);
        _clear.Padding = new Thickness(12, 7, 12, 7);
        _clear.Margin = new Thickness(6, 0, 0, 0);

        var drag = Text(L.T("Drag all out"), 12.5);
        drag.HorizontalAlignment = HorizontalAlignment.Center;
        _dragAll = new Border { Child = drag, CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 7, 10, 8), Margin = new Thickness(12, 8, 12, 0), Cursor = Cursors.SizeAll, BorderThickness = new Thickness(1) };
        _dragAll.SetResourceReference(Border.BackgroundProperty, "Convertino.Surface");
        _dragAll.SetResourceReference(Border.BorderBrushProperty, "Convertino.Border");
        Draggable(_dragAll, Shelf.Files);

        _hint.TextWrapping = TextWrapping.Wrap;
        _hint.TextAlignment = TextAlignment.Center;
        _hint.VerticalAlignment = VerticalAlignment.Center;
        _hint.Margin = new Thickness(16);
        _zone = new Border { CornerRadius = new CornerRadius(10), Margin = new Thickness(12, 0, 12, 0), Padding = new Thickness(4), BorderThickness = new Thickness(1.5), BorderBrush = Brushes.Transparent };
        _zone.SetResourceReference(Border.BackgroundProperty, "Convertino.Canvas");
        _zone.Child = new Grid { Children = { new ScrollViewer { Content = _rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, _hint } };

        var buttons = new Grid { Margin = new Thickness(12, 8, 12, 12) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_clear, 1);
        buttons.Children.Add(_flower);
        buttons.Children.Add(_clear);
        _count.Margin = new Thickness(18, 0, 12, 6);

        var all = new DockPanel();
        void Add(FrameworkElement e, Dock d) { DockPanel.SetDock(e, d); all.Children.Add(e); }
        Add(TitleBar(L.T("Shelf")), Dock.Top);
        Add(_count, Dock.Top);
        Add(buttons, Dock.Bottom);
        Add(_dragAll, Dock.Bottom);
        all.Children.Add(_zone);
        Root.Child = all;

        DragEnter += Over;
        DragOver += Over;
        DragLeave += (_, _) => _zone.BorderBrush = Brushes.Transparent;
        Drop += (_, e) =>
        {
            _zone.BorderBrush = Brushes.Transparent;
            if (!_dragging && FilesOf(e) is { } f) Shelf.Add(f);
            e.Effects = DragDropEffects.None; // only remembered: the source mustn't think the files were moved
            e.Handled = true;
        };
        void Changed() => Dispatcher.BeginInvoke(Fill);
        Shelf.Changed += Changed;
        Closed += (_, _) => Shelf.Changed -= Changed;
        Activated += (_, _) => Fill(); // files deleted meanwhile
        Fill();
    }

    void Over(object sender, DragEventArgs e)
    {
        bool ok = !_dragging && e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = !ok ? DragDropEffects.None : e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : e.AllowedEffects & DragDropEffects.Copy;
        _zone.BorderBrush = ok ? new SolidColorBrush(Theme.Current.AccentA) : Brushes.Transparent;
        e.Handled = true;
    }

    static string[]? FilesOf(DragEventArgs e)
    {
        try { return e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null; }
        catch (System.Runtime.InteropServices.COMException) { return null; }
    }

    /// <summary>Press and move to drag files out. Copy or link only: "move" would let the target take the originals away.</summary>
    void Draggable(FrameworkElement e, Func<List<string>> files)
    {
        Point? from = null;
        e.MouseLeftButtonDown += (_, a) => from = a.GetPosition(this);
        e.MouseLeftButtonUp += (_, _) => from = null;
        e.MouseLeave += (_, _) => from = null;
        e.MouseMove += (_, a) =>
        {
            if (from is not { } f || a.LeftButton != MouseButtonState.Pressed) return;
            var d = a.GetPosition(this) - f;
            if (Math.Abs(d.X) < 5 && Math.Abs(d.Y) < 5) return;
            from = null;
            var list = files();
            if (list.Count == 0) return;
            _dragging = true;
            try { DragDrop.DoDragDrop(this, new DataObject(DataFormats.FileDrop, list.ToArray()), DragDropEffects.Copy | DragDropEffects.Link); }
            catch (System.Runtime.InteropServices.COMException ex) { Log.Error("shelf drag", ex); }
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
            var x = UiKit.Icon("\uE711", L.T("Take it off the shelf (the file stays)"), () => Shelf.Remove(f));
            x.FontSize = 9; x.Width = 26; x.Height = 24;
            var name = Text(Path.GetFileName(f), 12.5);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.VerticalAlignment = VerticalAlignment.Center;
            var icon = Text(Directory.Exists(f) ? Icons.Glyph("folder") ?? "" : "\uE8A5", 13, dim: true);
            icon.FontFamily = (FontFamily)Application.Current.Resources["Convertino.Icons"];
            icon.Margin = new Thickness(6, 0, 8, 0);
            icon.VerticalAlignment = VerticalAlignment.Center;
            var row = new DockPanel { Background = Brushes.Transparent, ToolTip = f, Margin = new Thickness(0, 1, 0, 1) };
            DockPanel.SetDock(x, Dock.Right);
            row.Children.Add(x);
            row.Children.Add(icon);
            row.Children.Add(name);
            Draggable(row, () => [f]);
            _rows.Children.Add(row);
        }
        if (files.Count > shown) _rows.Children.Add(Text("  " + L.T("and {0} more", files.Count - shown), 12, dim: true));
        bool any = files.Count > 0;
        _count.Text = HandyText.ShelfCount(files.Count);
        _hint.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        _flower.IsEnabled = _clear.IsEnabled = _dragAll.IsEnabled = any;
        _dragAll.Opacity = any ? 1 : .45;
    }
}
