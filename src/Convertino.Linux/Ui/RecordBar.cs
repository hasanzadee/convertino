using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Convertino.Editors;
using Convertino.Services;

namespace Convertino.Ui;

/// <summary>How this system picks and records an area of the screen (X11, a Wayland desktop, macOS); set once at the start.</summary>
public sealed class RecordHost
{
    public static RecordHost? Current { get; set; }

    /// <summary>Let the user pick; null when cancelled. An area with no size: the system asks for a screen or window itself, when the recording starts.</summary>
    public required Func<Task<Spot?>> Pick { get; init; }
    public required Func<Spot, RecordOptions, IRecording> Open { get; init; }
    public bool CanSound { get; init; }
    public bool CanMic { get; init; }
    /// <summary>See <see cref="RecordSession.MicAllowed"/>.</summary>
    public Func<bool?>? MicAllowed { get; init; }
    /// <summary>Before a window of the recorder is first shown: out of the window manager's hands, above everything.</summary>
    public Action<Window>? Prepare { get; init; }
    public Action<Window>? TakeKeyboard { get; init; }
    /// <summary>Why there is no recording here, for the panel; stored text.</summary>
    public static string? Missing { get; set; }
}

/// <summary>"Record an area" on Linux and macOS: pick, then <see cref="RecordBar"/> and a frame until the file is there. The WPF twins are in Convertino.Windows/Overlay/ScreenRecording.cs.</summary>
public static class ScreenRecording
{
    static bool _picking;

    public static async void Toggle(int delayMs, Func<bool> closeFlower, Action<Offer, ScreenPoint?> flower, Action<string, string> card)
    {
        if (RecordSession.Active is { } running) { running.Toggle(); return; }
        // running recordings can always be stopped; new ones wait until Convertino is switched on again
        if (!Settings.Current.Enabled || _picking) return;
        if (RecordHost.Current is not { } host)
        {
            if (RecordHost.Missing is { } why) card(L.T("Can't record the screen here"), L.Saved(why));
            return;
        }
        _picking = true;
        RecordBar? bar = null;
        try
        {
            if (delayMs > 0) await Task.Delay(delayMs);
            if (closeFlower()) await Task.Delay(320);
            if (await host.Pick() is not { } area) return;
            var session = new RecordSession(area, o => host.Open(area.W == 0 ? area : area with { W = Recorder.Even(area.W), H = Recorder.Even(area.H) }, o)) { CanSound = host.CanSound, CanMic = host.CanMic, MicAllowed = host.MicAllowed };
            bar = new RecordBar(session, host);
            bar.Present();
            _picking = false;
            var file = await session.Done;
            var at = bar.Middle;
            bar.Close();
            bar = null;
            if (file == null) return;
            if (session.Note != null) card(L.T("The recording is saved"), RecordSession.Said(session.Note));
            var offer = await Task.Run(() => ClipFlower.ForRecording(file));
            await Task.Delay(60); // the bar is surely off the screen before the flower grabs what's behind it for its glass
            flower(offer, at);
        }
        catch (Exception ex)
        {
            Log.Error("record", ex);
            bar?.Close();
            card(L.T("Couldn't record the screen"), Jobs.Friendly(ex));
        }
        finally { _picking = false; }
    }
}

/// <summary>
/// The small bar next to the recorded area: what to record and Start, then the time, Pause, Stop and Cancel. Neither X11
/// nor macOS can keep a window out of a recording for sure, so bar and frame stay outside the area; when a whole screen
/// is recorded and there is no other, the bar says that it will be seen.
/// </summary>
public sealed class RecordBar : Window
{
    static readonly Color Red = Color.FromRgb(0xff, 0x4d, 0x4f);
    static IBrush B(Color c) => new SolidColorBrush(c);

    readonly RecordSession _session;
    readonly RecordHost? _host;
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly List<Window> _frame = [];
    TextBlock? _time;
    Border? _dot;
    /// <summary>What the bar says is being heard; the answer to a question for permission changes it.</summary>
    string? _heard;
    bool _inPicture, _moved, _sure;

    public RecordBar(RecordSession session, RecordHost? host)
    {
        (_session, _host) = (session, host);
        WindowDecorations = WindowDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxWidth = 700;
        Title = "Convertino";
        Background = B(Skin.Current.Window);
        Content = View();
        session.Changed += Refresh;
        _tick.Tick += (_, _) => Tick();
        SizeChanged += (_, _) => Place();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) _session.Escape();
            else if (e.Key == Key.Enter && _session.Stage == RecordStage.Ready && FocusManager?.GetFocusedElement() is not Button) _session.Start();
        };
        PointerPressed += (_, e) => { if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) _grip = e.GetPosition(this); };
        PointerMoved += (_, e) =>
        {
            if (_grip is not { } g) return;
            var d = e.GetPosition(this) - g;
            if (!_moved && Math.Abs(d.X) + Math.Abs(d.Y) < 4) return;
            _moved = true;
            Position += new PixelPoint((int)(d.X * DesktopScaling), (int)(d.Y * DesktopScaling));
        };
        PointerReleased += (_, _) => _grip = null;
        Closed += (_, _) => { _tick.Stop(); _session.Changed -= Refresh; foreach (var f in _frame) f.Close(); };
    }

    Point? _grip;

    /// <summary>The middle of the bar on the screen, where the flower opens afterwards.</summary>
    public ScreenPoint Middle => new(Position.X + (int)(Bounds.Width * DesktopScaling / 2), Position.Y + (int)(Bounds.Height * DesktopScaling / 2));

    static Spot From(PixelRect r) => new(r.X, r.Y, r.Width, r.Height);

    public void Present()
    {
        _host?.Prepare?.Invoke(this);
        Place();
        Show();
        Place();
        if (_session.Area.W > 0)
            foreach (var s in RecordPlaces.Frame(_session.Area, [.. Screens.All.Select(x => From(x.Bounds))], (int)Math.Ceiling(2 * DesktopScaling), hidden: false))
            {
                var strip = new Window
                {
                    WindowDecorations = WindowDecorations.None, CanResize = false, ShowInTaskbar = false, ShowActivated = false, Topmost = true, Title = "Convertino", Background = Brushes.Gray,
                    MinWidth = 0, MinHeight = 0, Width = s.W / DesktopScaling, Height = s.H / DesktopScaling, Position = new PixelPoint(s.X, s.Y), IsHitTestVisible = false,
                };
                _host?.Prepare?.Invoke(strip);
                _frame.Add(strip);
                strip.Show();
                strip.Position = new PixelPoint(s.X, s.Y);
            }
        Activate();
        _host?.TakeKeyboard?.Invoke(this);
        _tick.Start();
    }

    void Place()
    {
        if (_moved || Content is not Control root) return;
        root.Measure(new Size(MaxWidth, double.PositiveInfinity));
        var works = Screens.All.Select(s => From(s.WorkingArea)).ToList();
        if (works.Count == 0) return;
        // the desktop asks for the screen itself (Wayland), so where it is isn't known: the bar is an ordinary window
        var area = _session.Area.W > 0 ? _session.Area : works[0];
        bool was = _inPicture;
        (int x, int y, _inPicture) = RecordPlaces.Bar(area, works, (int)Math.Ceiling(root.DesiredSize.Width * DesktopScaling), (int)Math.Ceiling(root.DesiredSize.Height * DesktopScaling), (int)(10 * DesktopScaling), hidden: false);
        Position = new PixelPoint(x, y);
        if (_inPicture && !was) { Content = View(); Place(); } // it says so
    }

    void Refresh()
    {
        _sure = false;
        Content = View();
        foreach (var f in _frame) f.Background = _session.Stage == RecordStage.Recording ? B(Red) : Brushes.Gray;
        Place();
    }

    void Tick()
    {
        if (_time != null && _heard != _session.Listening) { Content = View(); Place(); }
        if (_time != null) _time.Text = Clock(_session.Elapsed);
        if (_dot != null) _dot.Opacity = _session.Stage == RecordStage.Paused || DateTime.UtcNow.Millisecond < 600 ? 1 : .35;
    }

    static string Clock(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";

    Border View()
    {
        var t = Skin.Current;
        var row = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var all = new StackPanel { Children = { row } };
        (_time, _dot) = (null, null);
        void Add(Control e, double after = 8) { e.Margin = new Thickness(0, 3, after, 3); e.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(e); }
        TextBlock Text(string s, double size = 13, bool bold = false) => new() { Text = s, FontSize = size, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, Foreground = B(t.Text), TextWrapping = TextWrapping.Wrap };
        Button Main(string s, Action click) { var b = Kit.Btn(s, click); (b.Background, b.Foreground, b.FontWeight) = (t.AccentGradient(), B(t.AccentText), FontWeight.SemiBold); return b; }
        switch (_session.Stage)
        {
            case RecordStage.Ready:
                if (_session.Area.W > 0) Add(Text($"{_session.Area.W} × {_session.Area.H}", bold: true), 12);
                Add(Kit.Chip("MP4", "record-as", !_session.Gif, () => _session.Set(gif: false)), 10);
                if (Recorder.CanGif) Add(Kit.Chip("GIF", "record-as", _session.Gif, () => _session.Set(gif: true)), 12);
                Add(Kit.Toggle(L.T("Pointer"), _session.Pointer, on => _session.Set(pointer: on)), 6);
                if (_session.CanSound && !_session.Gif) Add(Kit.Toggle(L.T("Computer sound"), _session.Sound, on => _session.Set(sound: on)), 6);
                if (_session.CanMic && !_session.Gif) Add(Kit.Toggle(L.T("Microphone"), _session.Mic, on => _session.Set(mic: on)), 12);
                Add(Main(L.T("Record"), _session.Start), 6);
                Add(Kit.Btn(L.T("Cancel"), _session.Cancel), 0);
                var hint = Text(_session.Area.W == 0 ? L.T("Your desktop asks next which screen or window to record. This bar is recorded too if it is there.")
                    : _inPicture ? L.T("There is no room beside the area, so this bar will be in the picture.") : _session.Hint, 11.5);
                hint.Foreground = B(t.SubText);
                hint.Margin = new Thickness(0, 4, 0, 0);
                hint.MaxWidth = 660;
                hint.HorizontalAlignment = HorizontalAlignment.Left;
                all.Children.Add(hint);
                break;
            case RecordStage.Countdown:
                if (_session.Count > 0) Add(Text(_session.Count.ToString(), 22, bold: true), 10);
                Add(Text(_session.Count > 0 ? L.T("Recording starts…") : L.T("Choose in the window your desktop opens")), 14);
                Add(Kit.Btn(L.T("Cancel"), _session.Cancel), 0);
                break;
            case RecordStage.Recording or RecordStage.Paused:
                bool paused = _session.Stage == RecordStage.Paused;
                Add(_dot = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(paused ? 2 : 6), Background = B(paused ? t.SubText : Red) });
                Add(_time = Text(Clock(_session.Elapsed), 15, bold: true), 12);
                _time.MinWidth = 48;
                if (paused) Add(Text(L.T("Paused")), 12);
                if ((_heard = _session.Listening) != null) Add(Text(_heard), 12);
                if (_session.CanPause) Add(Kit.Btn(paused ? L.T("Continue") : L.T("Pause"), _session.PauseOrResume), 6);
                Add(Main(L.T("Stop"), _session.Stop), 6);
                // throwing a recording away takes a second click
                var cancel = Kit.Btn(L.T("Cancel"), () => { });
                cancel.Click += async (_, _) =>
                {
                    if (_sure) { _session.Cancel(); return; }
                    _sure = true;
                    cancel.Content = L.T("Throw it away?");
                    await Task.Delay(3000);
                    _sure = false;
                    cancel.Content = L.T("Cancel");
                };
                Add(cancel, 0);
                break;
            default:
                Add(Text(_session.Gif ? L.T("Making the GIF…") : L.T("Saving…")), 0);
                break;
        }
        return new Border { Background = B(t.Window), BorderBrush = B(Skin.WithA(t.SubText, .3)), BorderThickness = new Thickness(1), Padding = new Thickness(14, 8, 14, 9), Child = all };
    }

    /// <summary>For the snapshots: the bar at every step, over the self-test's made-up picture.</summary>
    internal static async Task Snapshot(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var (name, drag) in new[] { ("0-pick", (Rect?)null), ("0-pick-drag", new Rect(200, 120, 420, 260)) })
        {
            var picker = AreaPicker.Dev(drag);
            picker.Show();
            await Task.Delay(400);
            using var bmp = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(900, 520));
            bmp.Render(picker);
            bmp.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            picker.Close();
        }
        Recordings.FolderOverride = Path.Combine(dir, "videos");
        int n = 0;
        foreach (var (title, text, icon, ask) in RecordTest.Cards())
        {
            var t = Toasts.Create(default);
            t.Outputs.Add("x");
            if (ask) t.SetChoice(title, text, icon, L.T("Download"), L.T("No"), _ => { });
            else t.SetDone(title, text, null, icon);
            Toasts.Show(t);
            await Task.Delay(400);
            using var card = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)t.Width, (int)t.Height));
            card.Render(t);
            card.Save(Path.Combine(dir, $"card-{++n}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            t.Close();
        }
        var session = RecordTest.Session(new Spot(0, 0, 1280, 720));
        var bar = new RecordBar(session, null);
        bar.Show();
        async Task Shot(string name)
        {
            await Task.Delay(400);
            using var bmp = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)Math.Ceiling(bar.Bounds.Width), (int)Math.Ceiling(bar.Bounds.Height)));
            bmp.Render(bar);
            bmp.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        session.Set(gif: false, sound: false);
        await Shot("1-ready");
        session.Set(gif: true);
        await Shot("2-gif");
        session.Set(gif: false, sound: true, mic: true);
        await Shot("3-mic");
        session.Start();
        await Shot("4-countdown");
        while (session.Stage == RecordStage.Countdown) await Task.Delay(50);
        await Task.Delay(1200);
        await Shot("5-recording");
        session.PauseOrResume();
        await Shot("6-paused");
        session.Stop();
        await session.Done;
        bar.Close();
    }
}
