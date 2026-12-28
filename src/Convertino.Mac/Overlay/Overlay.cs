using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Convertino.Native;
using Convertino.Services;

namespace Convertino.Overlay;

/// <summary>Transparent, borderless, non-activating window that hosts the flower and accepts Finder drops.</summary>
public sealed class RadialWindow : Window
{
    public FlowerView View { get; } = new();

    public RadialWindow()
    {
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        TransparencyBackgroundFallback = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        CanResize = false;
        Width = Height = FlowerView.Size;
        Title = "Convertino";
        DragDrop.SetAllowDrop(this, true);
        Content = View;
    }
}

/// <summary>
/// Drag a file, tap the trigger key (Shift by default, see <see cref="TriggerKey"/>) → the flower blooms under the cursor,
/// drop on a petal → the action runs. The key again, Tab / Shift+Tab or the wheel flip the rings (Convert → Tools → More tools → More formats). "convertino menu files…" (Finder Quick Action) opens the same flower in click mode.
/// Same state machine as the Linux build; the window and the glass are native AppKit.
/// </summary>
public sealed class OverlayController
{
    enum State { Hidden, Seed, Drag, Click, Leaving }

    readonly RadialWindow _win = new();
    readonly MacInput? _input;
    // A flower that sees no drag closes again. The first one after the start waits longer: on a busy Mac the drag has been
    // seen to reach the new window only after 2 s. Letting go of the button closes it at once either way
    static readonly TimeSpan SeedWait = TimeSpan.FromMilliseconds(1600), FirstSeedWait = TimeSpan.FromSeconds(6);
    readonly DispatcherTimer _seedTimeout = new() { Interval = FirstSeedWait };
    readonly DispatcherTimer _releaseTimer = new() { Interval = TimeSpan.FromMilliseconds(380) };
    readonly DispatcherTimer _leaveTimer = new() { Interval = TimeSpan.FromMilliseconds(520) };
    readonly Dictionary<int, byte[]> _masks = [];
    Vibrancy? _glass;
    State _state = State.Hidden;
    IReadOnlyList<string> _files = [];
    Pages? _pages;
    Offer? _offer; // the clipboard or a screenshot instead of a drag
    readonly RingPager _pager = new();
    int _session;
    PixelRect _rect;
    // live preview: the petals' results worked out while the flower is open
    Preview? _ahead;
    string? _aheadHover;
    // a drag out of a browser: links, pictures or file promises instead of paths
    WebDrop? _web;
    bool _pinned = Environment.GetEnvironmentVariable("CONVERTINO_PIN") != null;

    public TopLevel Host => _win;

    public OverlayController(MacInput? input)
    {
        _input = input;
        _win.AddHandler(DragDrop.DragEnterEvent, OnDragEnter);
        _win.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        _win.AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        _win.AddHandler(DragDrop.DropEvent, OnDrop);
        _win.PointerMoved += (_, e) => { if (_state == State.Click) { _win.View.SetHover(_win.View.HitTestPetal(e.GetPosition(_win))); SyncAhead(); } };
        _win.PointerReleased += OnClick;
        // over the flower itself (click mode; macOS also routes the wheel here during a drag). The pager drops repeats
        // when a global watcher reports the same press or notch too.
        _win.PointerWheelChanged += (_, e) => { Flip(_pager.Wheel(-e.Delta.Y), "wheel"); e.Handled = true; };
        _win.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (_state == State.Click && Visible && !e.Handled && Ui.PetalKeys.Of(e) is { } key)
            {
                Search(key.Latin == '\b' ? _pager.Erase : () => _pager.Type(key.Latin, key.Local));
                e.Handled = true;
                return;
            }
            if (e.Key != Key.Tab || !Visible) return;
            Flip(_pager.Tab(e.KeyModifiers.HasFlag(KeyModifiers.Shift)), "tab");
            e.Handled = true; // no focus traversal
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _win.KeyDown += (_, e) => { if (e.Key == Key.Escape && Visible) Hide(); };

        _seedTimeout.Tick += (_, _) => { _seedTimeout.Stop(); _seedTimeout.Interval = SeedWait; if (_state == State.Seed && !_pinned) Hide(); };
        _releaseTimer.Tick += (_, _) => { _releaseTimer.Stop(); if (_state is State.Seed or State.Drag) Hide(); };
        _leaveTimer.Tick += (_, _) => { _leaveTimer.Stop(); if (_state == State.Drag) Hide(); };

        if (input != null)
        {
            input.TriggerDown += OnTriggerDown;
            input.TriggerUp += () => Flip(_pager.TriggerUp(), "key");
            input.Tab += back => Flip(_pager.Tab(back), "tab");
            // in click mode the flower's own window has the keyboard and tells the letters itself
            input.Letter += (latin, local) => { if (_state == State.Drag) Search(() => _pager.Type(latin, local)); };
            input.Erase += () => { if (_state == State.Drag) Search(_pager.Erase); };
            input.ButtonUp += _ => { if (_state is State.Seed or State.Drag && !_pinned) _releaseTimer.Start(); };
            input.ButtonDown += p => { if (_state == State.Click && !Contains(p)) Hide(); };
            input.Escape += () => { if (_state is State.Seed or State.Drag or State.Click) Hide(); };
        }

        // realise the NSWindow once so the first bloom is instant. It must be on a screen: before its first show
        // Avalonia clamps the size to [window screen].visibleFrame, which is empty off-screen (→ a 0×0 window).
        // Nothing is drawn until the flower appears, so this first show is invisible.
        var primary = _win.Screens.Primary?.WorkingArea ?? new PixelRect(0, 0, 1440, 900);
        _win.Position = new PixelPoint(primary.X, primary.Y);
        _win.Show();
        MacWindow.Float(_win, MacWindow.PopUpMenuLevel);
        _glass = Vibrancy.Attach(_win, FlowerView.Size, FlowerView.Size);
        _win.Hide();
    }

    bool Visible => _state is State.Seed or State.Drag or State.Click;

    /// <summary>Debug: park the flower (seed state, no timeout) to test drops and screenshots.</summary>
    public void Pin(ScreenPoint at, IReadOnlyList<string>? files = null)
    {
        ShowAt(at, State.Seed);
        _seedTimeout.Stop();
        if (files is { Count: > 0 }) Bloom(files);
    }

    bool Contains(ScreenPoint p) => _rect.Contains(new PixelPoint(p.X, p.Y));

    readonly TriggerGate _gate = new();

    void OnTriggerDown(bool dragging, ScreenPoint pt)
    {
        if (Diag) Log.Info($"trigger dragging={dragging} state={_state} at {pt}");
        if (!Settings.Current.Enabled) return;
        if (Visible) { if (_state != State.Seed) _pager.TriggerDown(); return; } // flips when the key comes back up
        if (_state == State.Hidden && dragging && _gate.Opens(Settings.Current.TriggerKey)) ShowAt(pt, State.Seed);
    }

    /// <summary>Open the flower for files (Finder Quick Action / CLI).</summary>
    public void Menu(IReadOnlyList<string> files)
    {
        if (files.Count == 0) return;
        Log.Info($"menu: {files.Count} item(s)");
        if (_state != State.Hidden) { _state = State.Leaving; FinishHide(); _offer?.Closed(used: false); _offer = null; }
        var pt = _input?.Pointer ?? CenterOfPrimary();
        ShowAt(pt, State.Click);
        Bloom(files);
        _win.Activate();
    }

    /// <summary>Open the flower in click mode for something that wasn't dragged: the clipboard, a screenshot. The shortcut again closes it.</summary>
    public void Open(Offer offer, ScreenPoint? at)
    {
        if (_state != State.Hidden)
        {
            if (_state == State.Click) Hide();
            offer.Closed(used: false);
            return;
        }
        ShowAt(at ?? _input?.Pointer ?? CenterOfPrimary(), State.Click);
        _offer = offer;
        Bloom(offer.Files, offer: offer);
        _win.Activate();
    }

    /// <summary>Close the flower if it is open (before a screen capture, so it isn't in the picture); true if it was.</summary>
    public bool CloseIfOpen()
    {
        if (!Visible) return false;
        Hide();
        return true;
    }

    ScreenPoint CenterOfPrimary()
    {
        var s = _win.Screens.Primary;
        return s == null ? new ScreenPoint(800, 500) : new ScreenPoint(s.WorkingArea.X + s.WorkingArea.Width / 2, s.WorkingArea.Y + s.WorkingArea.Height / 2);
    }

    void ShowAt(ScreenPoint pt, State state)
    {
        _session++;
        _releaseTimer.Stop();
        _leaveTimer.Stop();
        var v = _win.View;
        DisposeAhead();
        v.Reset();
        // Avalonia reports macOS screens in points (Scaling = 1), the same space as the Quartz cursor
        var screen = _win.Screens.ScreenFromPoint(new PixelPoint(pt.X, pt.Y)) ?? _win.Screens.Primary;
        double scale = screen?.Scaling ?? 1;
        int size = (int)Math.Round(FlowerView.Size * scale);
        var work = screen?.WorkingArea ?? new PixelRect(0, 0, 1440, 900);
        int pad = (int)(30 * scale);
        int x = Math.Clamp(pt.X - size / 2, work.X - pad, Math.Max(work.X - pad, work.Right - size + pad));
        int y = Math.Clamp(pt.Y - size / 2, work.Y - pad, Math.Max(work.Y - pad, work.Bottom - size + pad));
        _rect = new PixelRect(x, y, size, size);
        _win.Position = new PixelPoint(x, y);
        _state = state;
        if (_input != null) _input.Hot = true;
        _win.Show();
        MacWindow.Float(_win, MacWindow.PopUpMenuLevel);
        Glass(0);
        if (Diag) Log.Info($"show at {x},{y} size={size} transparency={_win.ActualTransparencyLevel} glass={_glass != null}");
        v.Appear();
        if (state == State.Seed) _seedTimeout.Start();
        if (Diag) DispatcherTimer.RunOnce(() => Log.Info($"overlay {MacWindow.Describe(_win)} avalonia visible={_win.IsVisible} pos={_win.Position} " +
            $"client={_win.ClientSize} view={v.Bounds} appear={Spring(v, "_appear")} petals={v.CurrentActions.Count}"), TimeSpan.FromSeconds(1));
    }

    /// <summary>Debug log only: a spring's position inside the shared FlowerView.</summary>
    static string Spring(FlowerView v, string field) =>
        typeof(FlowerView).GetField(field, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(v) is Spring sp
            ? sp.X.ToString("0.###") : "?";

    // ---------- native glass ----------

    /// <summary>Blur only under the petals (0 petals = the pulsing seed).</summary>
    void Glass(int petals)
    {
        if (_glass == null) return;
        if (!_masks.TryGetValue(petals, out var png)) _masks[petals] = png = Silhouette(petals);
        _glass.SetMask(png, FlowerView.Size, FlowerView.Size);
        _glass.FadeTo(1, petals == 0 ? 120 : 200);
    }

    static byte[] Silhouette(int petals)
    {
        const double s = FlowerView.Size;
        var rtb = new RenderTargetBitmap(new PixelSize((int)s * 2, (int)s * 2), new Vector(192, 192));
        using (var dc = rtb.CreateDrawingContext(true))
        {
            var c = new Point(s / 2, s / 2);
            var ink = Brushes.Black;
            if (petals == 0) dc.DrawEllipse(ink, null, c, FlowerView.HubR * 0.62, FlowerView.HubR * 0.62);
            else
            {
                double span = 2 * Math.PI / petals;
                for (int i = 0; i < petals; i++)
                {
                    double mid = -Math.PI / 2 + i * span;
                    dc.DrawGeometry(ink, null, FlowerView.PetalGeometry(c, FlowerView.R1, FlowerView.R2, mid - span / 2, mid + span / 2, FlowerView.Gap, FlowerView.Corner));
                }
                dc.DrawEllipse(ink, null, c, FlowerView.HubR, FlowerView.HubR);
            }
        }
        using var ms = new MemoryStream();
        rtb.Save(ms, PngBitmapEncoderOptions.Default);
        return ms.ToArray();
    }

    void Bloom(IReadOnlyList<string> files, WebDrop? web = null, Offer? offer = null)
    {
        _seedTimeout.Stop();
        _seedTimeout.Interval = SeedWait;
        _files = files;
        _pages = web?.Pages() ?? offer?.Pages ?? Catalog.For(files);
        _pager.Reset(_pages);
        var v = _win.View;
        v.HubTitle = web?.HubTitle ?? offer?.HubTitle ?? (files.Count == 1 ? Paths.HumanSize(Paths.SizeOf(files[0])) : L.N(files.Count, "{0} item", "{0} items"));
        v.HubSub = web?.HubSub ?? offer?.HubSub ?? (files.Count == 1 ? _pages.Title : Paths.HumanSize(files.Sum(Paths.SizeOf)));
        v.HubBadge = _pages.Badge;
        v.SetMode(HubMode.Info);
        v.SetPages(_pager.Count, 0);
        v.SetPetals(_pager.Current, +1);
        Glass(_pager.Current.Count);
        if (_state == State.Seed) _state = State.Drag;

        int session = _session;
        var first = files[0];
        Task.Run(() => MacPlatform.Thumbnail(first, 48)).ContinueWith(t =>
        {
            if (session == _session && t.Result != null) Dispatcher.UIThread.Post(() => { v.Thumb = t.Result; v.InvalidateVisual(); });
        });
        StartAhead(files, session);
    }

    // ---------- live preview ----------

    void StartAhead(IReadOnlyList<string> files, int session)
    {
        DisposeAhead();
        // Preview.For reads the pictures' headers: off the UI thread (a slow share mustn't stall the bloom)
        Task.Run(() => Preview.For(files)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            var pv = t.Result;
            if (pv == null) return;
            if (session != _session || _pages == null || _state is not (State.Drag or State.Click)) { pv.Dispose(); return; }
            _ahead = pv;
            var v = _win.View;
            v.Ahead = pv;
            pv.Changed += () => Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_ahead, pv)) v.AheadChanged(); });
            pv.Show(_pager.Current);
            _aheadHover = null;
            SyncAhead();
        }));
    }

    /// <summary>Tell the preview which petal the cursor is on — only when that changes, since it restarts the dwell.</summary>
    void SyncAhead()
    {
        if (_ahead == null) return;
        var acts = _win.View.CurrentActions;
        int i = _win.View.HoverIndex;
        var a = i >= 0 && i < acts.Count ? acts[i] : null;
        if (a?.Id == _aheadHover) return;
        _aheadHover = a?.Id;
        _ahead.Hover(a);
    }

    void DisposeAhead()
    {
        _ahead?.Dispose();
        _ahead = null;
        _aheadHover = null;
        _win.View.Ahead = null;
    }

    /// <summary>Show the next (+1) or previous (−1) ring; 0 = the input didn't ask for a flip.</summary>
    void Flip(int dir, string why)
    {
        if (dir == 0 || _pages == null || _state is not (State.Drag or State.Click)) return;
        if (!_pager.Step(dir)) { _win.View.Nudge(); return; }
        if (Diag) Log.Info($"ring {_pager.Page + 1}/{_pager.Count} {_pager.Key} ({why})");
        _win.View.SetPages(_pager.Count, _pager.Page, _pager.Name);
        _win.View.SetPetals(_pager.Current, dir);
        _ahead?.Show(_pager.Current);
        SyncAhead();
        Glass(_pager.Current.Count);
    }

    string _title = "", _sub = "";

    /// <summary>A letter typed or taken back: only the petals of that name, or all of them again.</summary>
    void Search(Func<bool> key)
    {
        if (_pages == null || _state is not (State.Drag or State.Click)) return;
        var v = _win.View;
        bool before = _pager.Searching;
        if (!key()) { if (before || _pager.Count > 0) v.Nudge(); return; }
        if (!before) (_title, _sub) = (v.HubTitle, v.HubSub);
        int found = _pager.Found;
        (v.HubTitle, v.HubSub) = _pager.Searching ? ($"“{_pager.Query}”", L.N(found, "{0} petal", "{0} petals")) : (_title, _sub);
        v.SetPages(_pager.Count, _pager.Page, "");
        v.SetPetals(_pager.Current, +1);
        Glass(_pager.Current.Count);
        _ahead?.Show(_pager.Current);
        SyncAhead();
    }

    async void Hide()
    {
        if (_state is State.Hidden or State.Leaving) return;
        _state = State.Leaving;
        _seedTimeout.Stop(); _releaseTimer.Stop(); _leaveTimer.Stop();
        int session = _session;
        _win.View.Collapse();
        _glass?.FadeTo(0, 150);
        await Task.Delay(230);
        if (session != _session) return;
        FinishHide();
    }

    async void FinishHide()
    {
        DisposeAhead();
        bool wasActive = _win.IsActive;
        _win.View.Reset();
        _glass?.FadeTo(0, 0);
        await Task.Delay(34);
        if (_state != State.Leaving) return;
        _win.Hide();
        _state = State.Hidden;
        if (_input != null) _input.Hot = false;
        _files = [];
        _pages = null;
        _web = null;
        _pager.Clear();
        _offer?.Closed(used: false);
        _offer = null;
        if (wasActive) MacWindow.Deactivate();
    }

    // ---------- drag & drop ----------

    static List<string>? FilesOf(DragEventArgs e)
    {
        try
        {
            var items = e.DataTransfer.TryGetFiles();
            if (items == null) return null;
            return items.Select(i => i.TryGetLocalPath()).Where(p => p != null && (File.Exists(p) || Directory.Exists(p))).Select(p => p!).ToList();
        }
        catch { return null; }
    }

    public static bool Diag = Environment.GetEnvironmentVariable("CONVERTINO_DEBUG") == "1";

    void OnDragEnter(object? sender, DragEventArgs e)
    {
        if (Diag) Log.Info($"dragenter state={_state} formats={string.Join(",", e.DataTransfer.Formats)}");
        if (!Visible) { e.DragEffects = DragDropEffects.None; return; }
        _releaseTimer.Stop();
        _leaveTimer.Stop();
        if (_state == State.Seed)
        {
            var files = FilesOf(e);
            _web = MacDrag.Read(files); // null for an ordinary file drag
            if (_web != null) Bloom(_web.Files, _web);
            else if (files == null || files.Count == 0) { e.DragEffects = DragDropEffects.None; Hide(); return; }
            else Bloom(files);
        }
        Feedback(e);
    }

    void OnDragOver(object? sender, DragEventArgs e)
    {
        if (_state != State.Drag) { e.DragEffects = DragDropEffects.None; return; }
        Feedback(e);
    }

    void Feedback(DragEventArgs e)
    {
        int idx = _win.View.HitTestPetal(e.GetPosition(_win));
        _win.View.SetHover(idx);
        SyncAhead();
        // never MOVE: the source file must stay where it is
        e.DragEffects = idx >= 0 ? DragDropEffects.Copy : DragDropEffects.None;
    }

    void OnDragLeave(object? sender, DragEventArgs e)
    {
        _win.View.SetHover(-1);
        SyncAhead();
        if (_state == State.Drag) _leaveTimer.Start();
    }

    void OnDrop(object? sender, DragEventArgs e)
    {
        if (Diag) Log.Info($"drop state={_state} petal={_win.View.HitTestPetal(e.GetPosition(_win))}");
        _releaseTimer.Stop();
        if (_state != State.Drag) { Hide(); return; }
        e.DragEffects = DragDropEffects.Copy;
        int idx = _win.View.HitTestPetal(e.GetPosition(_win));
        // what a browser drags lives only as long as the drop (file promises must be asked for now)
        if (_web != null && idx >= 0 && idx < _win.View.CurrentActions.Count && MacDrag.Drag() is { } drag) _web.Grab(drag);
        Launch(idx);
    }

    // ---------- click mode ----------

    void OnClick(object? sender, PointerReleasedEventArgs e)
    {
        if (_state != State.Click) return;
        var pos = e.GetPosition(_win);
        if (_win.View.IsOverHub(pos)) { Flip(+1, "hub"); return; }
        Launch(_win.View.HitTestPetal(pos));
    }

    async void Launch(int idx)
    {
        var actions = _win.View.CurrentActions;
        if (idx < 0 || idx >= actions.Count) { Hide(); return; }
        var action = actions[idx];
        var offer = _offer;
        _offer = null;
        // worked out already (or still working on it)? the job picks that up instead of starting over
        var ready = _ahead?.Take(action);
        DisposeAhead();
        // from a browser: the file first (out of the drag, or downloaded), kept in Downloads, then the petal on it there
        if (_web != null) action = _web.Wrap(action);
        // a pasted picture moves from temp into Pictures/Convertino only now, when a petal uses it
        var files = offer?.Use() ?? _files;
        var where = new ScreenPoint(_rect.X + _rect.Width / 2, _rect.Y + _rect.Height / 2);
        _state = State.Leaving;
        _seedTimeout.Stop();
        int session = _session;
        _win.View.Launch(idx);
        _glass?.FadeTo(0, 200);
        await Task.Delay(action.Interactive ? 120 : 170);
        if (session == _session)
        {
            _win.View.Collapse();
            _ = Task.Delay(220).ContinueWith(_ => Dispatcher.UIThread.Post(() => { if (session == _session) FinishHide(); }));
        }
        await Jobs.Start(action, files, where, ready);
        offer?.Closed(used: true);
    }
}
