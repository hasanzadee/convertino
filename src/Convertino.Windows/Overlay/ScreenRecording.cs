using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Convertino.Editors;
using Convertino.Native;
using Convertino.Services;
using Convertino.Ui;

namespace Convertino.Overlay;

/// <summary>"Record an area": the same picker as for a screenshot, then <see cref="RecordBar"/> and a frame until the file is there. Their Avalonia twins are in Convertino.Linux/Ui/RecordBar.cs.</summary>
static class ScreenRecording
{
    static bool _picking;

    /// <summary>Picks an area and shows the bar; the shortcut pressed again starts it, and stops it.</summary>
    /// <param name="flower">Shows the flower for the finished file at a point.</param>
    /// <param name="card">Title and text for what went wrong or needs to be known.</param>
    public static async void Toggle(int delayMs, Func<bool> closeFlower, Action<Offer, POINT> flower, Action<string, string> card)
    {
        if (RecordSession.Active is { } running) { running.Toggle(); return; }
        // running recordings can always be stopped; new ones wait until Convertino is switched on again
        if (!Settings.Current.Enabled || _picking || RegionCapture.Active != null) return;
        _picking = true;
        RecordBar? bar = null;
        try
        {
            if (delayMs > 0) await Task.Delay(delayMs);
            if (closeFlower()) await Task.Delay(320);
            var picked = await RegionCapture.Run(record: true);
            if (picked == null) return;
            var a = picked.Area;
            var session = new RecordSession(new Spot(a.Left, a.Top, a.Width, a.Height), o => Open(a, o)) { CanSound = true, CanMic = true };
            bar = new RecordBar(session);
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

    static IRecording Open(RECT a, RecordOptions o)
    {
        var area = new RECT { Left = a.Left, Top = a.Top, Right = a.Left + Recorder.Even(a.Width), Bottom = a.Top + Recorder.Even(a.Height) };
        return Recorder.Open(area.Width, area.Height, o, () => ScreenSources.Open(area, o.Pointer), mic => new SoundSource(mic));
    }
}

/// <summary>
/// The small bar next to the recorded area: what to record and Start, then the time, Pause, Stop and Cancel. Windows is
/// asked to leave it and the frame out of every capture, so they aren't in the video wherever they are.
/// </summary>
sealed class RecordBar : Window
{
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, in int value, int size);
    const uint ExcludeFromCapture = 0x11;

    readonly RecordSession _session;
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly List<FrameStrip> _frame = [];
    readonly IntPtr _hwnd;
    readonly bool _hidden;
    TextBlock? _time;
    Border? _dot;
    /// <summary>What the bar says is being heard; the answer to a question for permission changes it.</summary>
    string? _heard;
    POINT _at;
    bool _inPicture, _moved, _sure;

    public RecordBar(RecordSession session)
    {
        _session = session;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = true; // Enter starts it, Esc closes it; once it records it is out of the way
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxWidth = 700;
        Title = "Convertino";
        FontFamily = (FontFamily)Application.Current.Resources["Convertino.Font"];
        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        Win32.MakeToolWindow(_hwnd, noActivate: false);
        _hidden = SetWindowDisplayAffinity(_hwnd, ExcludeFromCapture);
        DwmSetWindowAttribute(_hwnd, 33 /* corners */, 2 /* round */, 4); // Windows 11
        Content = View();
        session.Changed += Refresh;
        _tick.Tick += (_, _) => Tick();
        SizeChanged += (_, _) => Place();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) _session.Escape();
            else if (e.Key == Key.Enter && _session.Stage == RecordStage.Ready && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.ButtonBase) _session.Start();
        };
        MouseLeftButtonDown += (_, _) => { _moved = true; DragMove(); };
        Closed += (_, _) => { _tick.Stop(); _session.Changed -= Refresh; foreach (var f in _frame) f.Close(); };
    }

    /// <summary>The middle of the bar on the screen, where the flower opens afterwards.</summary>
    public POINT Middle
    {
        get
        {
            var (_, _, scale) = Win32.MonitorAt(_at);
            var at = _moved ? new POINT((int)PointToScreen(default).X, (int)PointToScreen(default).Y) : _at;
            return new POINT(at.X + (int)(ActualWidth * scale / 2), at.Y + (int)(ActualHeight * scale / 2));
        }
    }

    public void Present()
    {
        Place();
        Show();
        Place(); // again on its own monitor, whose scale may differ
        var a = _session.Area;
        foreach (var s in RecordPlaces.Frame(a, [.. Displays.All().Select(d => new Spot(d.Rect.Left, d.Rect.Top, d.Rect.Width, d.Rect.Height))], 3, _hidden))
        {
            var strip = new FrameStrip(s);
            _frame.Add(strip);
            strip.Show();
            SetWindowDisplayAffinity(strip.Handle, ExcludeFromCapture);
        }
        Win32.ForceForeground(_hwnd);
        Activate();
        _tick.Start();
    }

    void Place()
    {
        if (_moved || Content is not UIElement root) return;
        root.Measure(new Size(MaxWidth, double.PositiveInfinity));
        var a = _session.Area;
        var (_, _, scale) = Win32.MonitorAt(new POINT(a.X + a.W / 2, a.Y + a.H / 2));
        var works = Displays.All().Select(d => Win32.MonitorAt(new POINT(d.Rect.Left + 1, d.Rect.Top + 1)).work).Select(w => new Spot(w.Left, w.Top, w.Width, w.Height)).ToList();
        bool was = _inPicture;
        (int x, int y, _inPicture) = RecordPlaces.Bar(a, works, (int)Math.Ceiling(root.DesiredSize.Width * scale), (int)Math.Ceiling(root.DesiredSize.Height * scale), (int)(10 * scale), _hidden);
        _at = new POINT(x, y);
        const uint noSize = 1;
        Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, x, y, 0, 0, Win32.SWP_NOACTIVATE | noSize);
        if (_inPicture && !was) { Content = View(); Place(); } // it says so
    }

    void Refresh()
    {
        _sure = false;
        Content = View();
        foreach (var f in _frame) f.Paused(_session.Stage != RecordStage.Recording);
        Place();
    }

    void Tick()
    {
        if (_time != null && _heard != _session.Listening) { Content = View(); Place(); }
        if (_time != null) _time.Text = Clock(_session.Elapsed);
        if (_dot != null) _dot.Opacity = _session.Stage == RecordStage.Paused || DateTime.UtcNow.Millisecond < 600 ? 1 : .35;
    }

    static string Clock(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";

    internal Border View()
    {
        var t = Theme.Current;
        var row = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var all = new StackPanel { Children = { row } };
        (_time, _dot) = (null, null);
        void Add(FrameworkElement e, double after = 8) { e.Margin = new Thickness(0, 3, after, 3); e.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(e); }
        TextBlock Text(string s, double size = 13, bool bold = false) => new() { Text = s, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = new SolidColorBrush(t.Text), TextWrapping = TextWrapping.Wrap };
        Button Main(string s, Action click) { var b = UiKit.Btn(s, click); b.Style = (Style)Application.Current.Resources["Convertino.AccentButton"]; b.Padding = new Thickness(14, 5, 14, 5); return b; }
        switch (_session.Stage)
        {
            case RecordStage.Ready:
                Add(Text($"{_session.Area.W} × {_session.Area.H}", bold: true), 12);
                Add(UiKit.Chip("MP4", "record-as", !_session.Gif, () => _session.Set(gif: false)), 6);
                if (Recorder.CanGif) Add(UiKit.Chip("GIF", "record-as", _session.Gif, () => _session.Set(gif: true)), 12);
                Add(UiKit.Toggle(L.T("Pointer"), _session.Pointer, on => _session.Set(pointer: on)), 6);
                if (_session.CanSound && !_session.Gif) Add(UiKit.Toggle(L.T("Computer sound"), _session.Sound, on => _session.Set(sound: on)), 6);
                if (_session.CanMic && !_session.Gif) Add(UiKit.Toggle(L.T("Microphone"), _session.Mic, on => _session.Set(mic: on)), 12);
                Add(Main(L.T("Record"), _session.Start), 6);
                Add(UiKit.Btn(L.T("Cancel"), _session.Cancel), 0);
                var hint = Text(_inPicture ? L.T("There is no room beside the area, so this bar will be in the picture.") : _session.Hint, 11.5);
                hint.Foreground = new SolidColorBrush(t.SubText);
                hint.Margin = new Thickness(0, 4, 0, 0);
                hint.MaxWidth = 660;
                hint.HorizontalAlignment = HorizontalAlignment.Left;
                all.Children.Add(hint);
                break;
            case RecordStage.Countdown:
                Add(Text(_session.Count.ToString(), 22, bold: true), 10);
                Add(Text(L.T("Recording starts…")), 14);
                Add(UiKit.Btn(L.T("Cancel"), _session.Cancel), 0);
                break;
            case RecordStage.Recording or RecordStage.Paused:
                bool paused = _session.Stage == RecordStage.Paused;
                Add(_dot = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(paused ? 2 : 6), Background = new SolidColorBrush(paused ? t.SubText : FrameStrip.Red) });
                Add(_time = Text(Clock(_session.Elapsed), 15, bold: true), 12);
                System.Windows.Documents.Typography.SetNumeralAlignment(_time, FontNumeralAlignment.Tabular);
                _time.MinWidth = 48;
                if (paused) Add(Text(L.T("Paused")), 12);
                if ((_heard = _session.Listening) != null) Add(Text(_heard), 12);
                if (_session.CanPause) Add(UiKit.Btn(paused ? L.T("Continue") : L.T("Pause"), _session.PauseOrResume), 6);
                Add(Main(L.T("Stop"), _session.Stop), 6);
                // throwing a recording away takes a second click
                var cancel = UiKit.Btn(L.T("Cancel"), () => { });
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
        return new Border { Background = new SolidColorBrush(Color.FromRgb(t.Window.R, t.Window.G, t.Window.B)), BorderBrush = (Brush)Application.Current.Resources["Convertino.Border"], BorderThickness = new Thickness(1), Padding = new Thickness(14, 8, 14, 9), Child = all };
    }
}

/// <summary>One edge of the frame around the recorded area. Clicks go through it: on a full screen it lies on the edge.</summary>
sealed class FrameStrip : System.Windows.Forms.Form
{
    internal static readonly Color Red = Color.FromRgb(0xff, 0x4d, 0x4f);
    readonly Spot _spot;

    public FrameStrip(Spot spot)
    {
        _spot = spot;
        FormBorderStyle = System.Windows.Forms.FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = System.Windows.Forms.FormStartPosition.Manual;
        AutoScaleMode = System.Windows.Forms.AutoScaleMode.None;
        Bounds = new System.Drawing.Rectangle(spot.X, spot.Y, spot.W, spot.H);
        Opacity = .999; // layered, which lets clicks through
        Paused(true);
    }

    public void Paused(bool on) => BackColor = on ? System.Drawing.Color.Gray : System.Drawing.Color.FromArgb(Red.R, Red.G, Red.B);

    protected override bool ShowWithoutActivation => true;

    protected override System.Windows.Forms.CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x08000000 | 0x80 | 0x20 | 0x8; // no focus, no taskbar, clicks through, on top
            return p;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // a form is never narrower than Windows likes, unless told so directly
        Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, _spot.X, _spot.Y, _spot.W, _spot.H, Win32.SWP_NOACTIVATE);
    }
}
