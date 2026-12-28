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

/// <summary>Transparent, topmost, undecorated window that hosts the flower and accepts XDND drops.</summary>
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

    public IntPtr XWindow => TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
}

/// <summary>
/// Drag a file, tap the trigger key (Shift by default, see <see cref="TriggerKey"/>) → the flower blooms under the cursor,
/// drop on a petal → the action runs. The key again, Tab / Shift+Tab or the wheel flip the rings (Convert → Tools → More tools → More formats). "convertino menu files…" opens the same flower in click mode.
/// </summary>
public sealed class OverlayController
{
    enum State { Hidden, Seed, Drag, Click, Leaving }

    readonly RadialWindow _win = new();
    readonly X11Input? _input;
    readonly DispatcherTimer _seedTimeout = new() { Interval = TimeSpan.FromMilliseconds(1600) };
    readonly DispatcherTimer _releaseTimer = new() { Interval = TimeSpan.FromMilliseconds(380) };
    readonly DispatcherTimer _leaveTimer = new() { Interval = TimeSpan.FromMilliseconds(520) };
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
    // a drag out of a browser: links or pictures instead of paths
    WebDrop? _web;
    bool _shaped;
    bool _pinned = Environment.GetEnvironmentVariable("CONVERTINO_PIN") != null;

    public TopLevel Host => _win;

    /// <summary>Wayland: asks the compositor where the pointer is, and catches a click beside the flower.</summary>
    public Wayland.Underlay? Under { get; init { field = value; if (value != null) value.Dismissed += () => { if (_state == State.Click) Hide(); }; } }

    public OverlayController(X11Input? input)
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
            if (_input == null && Visible && !e.Handled && Ui.PetalKeys.Of(e) is { } key)
            {
                Search(key.Latin == '\b' ? _pager.Erase : () => _pager.Type(key.Latin, key.Local));
                e.Handled = true;
                return;
            }
            if (e.Key != Key.Tab || !Visible) return;
            Flip(_pager.Tab(e.KeyModifiers.HasFlag(KeyModifiers.Shift)), "tab");
            e.Handled = true; // no focus traversal
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        _seedTimeout.Tick += (_, _) => { _seedTimeout.Stop(); if (_state == State.Seed && !_pinned) Hide(); };
        _releaseTimer.Tick += (_, _) => { _releaseTimer.Stop(); if (_state is State.Seed or State.Drag) Hide(); };
        _leaveTimer.Tick += (_, _) => { _leaveTimer.Stop(); if (_state == State.Drag) Hide(); };

        if (input != null)
        {
            input.TriggerDown += OnTriggerDown;
            input.TriggerUp += () => Flip(_pager.TriggerUp(), "key");
            input.Tab += back => Flip(_pager.Tab(back), "tab");
            input.Letter += (latin, local) => Search(() => _pager.Type(latin, local));
            input.Erase += () => Search(_pager.Erase);
            input.ButtonUp += _ => { if (_state is State.Seed or State.Drag && !_pinned) _releaseTimer.Start(); };
            input.Wheel += (d, p) => { if (Contains(p)) Flip(_pager.Wheel(d), "wheel"); };
            input.ButtonDown += p => { if (_state == State.Click && !Contains(p)) Hide(); };
            input.Escape += () => { if (_state is State.Seed or State.Drag or State.Click) Hide(); };
        }

        // unmanaged (override-redirect) so the WM can't move it away from the cursor;
        // then realise it once, off-screen, so the first bloom is instant
        if (input != null && _win.XWindow != IntPtr.Zero) X11.OverrideRedirect(input.Display, _win.XWindow);
        _win.Position = new PixelPoint(-10000, -10000);
        _win.Show();
        _win.Hide();
    }

    bool Visible => _state is State.Seed or State.Drag or State.Click;

    /// <summary>Debug: park the flower (seed state, no timeout) to test drops onto a pre-mapped window.</summary>
    public void Pin(ScreenPoint at)
    {
        ShowAt(at, State.Seed);
        _seedTimeout.Stop();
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

    /// <summary>Open the flower for files (file-manager integration / CLI).</summary>
    public async void Menu(IReadOnlyList<string> files)
    {
        if (files.Count == 0) return;
        if (Under != null) await Under.Open(focus: false);
        if (_state != State.Hidden) { _state = State.Leaving; FinishHide(); _offer?.Closed(used: false); _offer = null; }
        bool again = _win.IsVisible;
        ShowAt(AtPointer(), State.Click);
        if (again) Raise();
        Bloom(files);
        _win.Activate();
    }

    /// <summary>Open the flower in click mode for something that wasn't dragged: the clipboard, a screenshot. The shortcut again closes it.</summary>
    public async void Open(Offer offer, ScreenPoint? at)
    {
        // after a capture it isn't there yet: without it neither a click elsewhere nor Esc would close the flower
        if (_state == State.Hidden && Under is { IsOpen: false }) await Under.Open(focus: false);
        if (_state != State.Hidden)
        {
            if (_state == State.Click) Hide();
            offer.Closed(used: false);
            return;
        }
        ShowAt(at ?? AtPointer(), State.Click);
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

    /// <summary>On Wayland what X11 remembers may be hours old: only the underlay's word counts.</summary>
    ScreenPoint AtPointer() => (Under != null ? Under.Pointer : _input?.Pointer) ?? CenterOfPrimary();

    ScreenPoint CenterOfPrimary()
    {
        var s = _win.Screens.Primary ?? _win.Screens.All.FirstOrDefault();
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
        var screen = _win.Screens.ScreenFromPoint(new PixelPoint(pt.X, pt.Y)) ?? _win.Screens.Primary ?? _win.Screens.All.FirstOrDefault();
        double scale = screen?.Scaling ?? 1;
        int size = (int)Math.Round(FlowerView.Size * scale);
        var work = screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
        int pad = (int)(30 * scale);
        int x = Math.Clamp(pt.X - size / 2, work.X - pad, Math.Max(work.X - pad, work.Right - size + pad));
        int y = Math.Clamp(pt.Y - size / 2, work.Y - pad, Math.Max(work.Y - pad, work.Bottom - size + pad));
        _rect = new PixelRect(x, y, size, size);
        v.Backdrop = CaptureBackdrop(_rect);
        _win.Position = new PixelPoint(x, y);
        _state = state;
        if (_input != null)
        {
            _input.Hot = true;
            if (Under != null && !_win.IsVisible) X11.OverrideRedirect(_input.Display, _win.XWindow, Wayland.Session.Unmanaged(drag: state == State.Seed));
        }
        if (state == State.Click) Under?.Keep(_win);
        _win.Show();
        if (Under != null) _win.Position = new PixelPoint(x, y); // a window manager may have had its own idea
        if (Diag) Log.Info($"show at {x},{y} size={size} transparency={_win.ActualTransparencyLevel} backdrop={v.Backdrop != null}");
        ShapeInput(size, scale);
        v.Appear();
        if (state == State.Seed) _seedTimeout.Start();
    }

    /// <summary>Corners of the square window shouldn't swallow drops meant for whatever is underneath.</summary>
    void ShapeInput(int size, double scale)
    {
        if (_input == null || _win.XWindow == IntPtr.Zero) return;
        if (Environment.GetEnvironmentVariable("CONVERTINO_NOSHAPE") == "1") return;
        bool noAlpha = _win.ActualTransparencyLevel == WindowTransparencyLevel.None;
        X11.ShapeCircle(_input.Display, _win.XWindow, size, (int)((FlowerView.R2 + 14) * scale), bounding: noAlpha);
        _shaped = true;
        Under?.Around();
    }

    Bitmap? CaptureBackdrop(PixelRect r)
    {
        if (_input == null) return null;
        try
        {
            var px = X11.Capture(_input.Display, r.X, r.Y, r.Width, r.Height, out int stride);
            if (px == null) return null;
            var small = Blur.Downscale(px, r.Width, r.Height, stride, 4, out int w, out int h);
            if (Blur.LooksEmpty(small)) return null; // e.g. XWayland can't see native Wayland windows
            Blur.Frost(small, w, h, 7, 1.45);
            var bmp = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            using (var fb = bmp.Lock())
                for (int row = 0; row < h; row++)
                    System.Runtime.InteropServices.Marshal.Copy(small, row * w * 4, fb.Address + row * fb.RowBytes, w * 4);
            return bmp;
        }
        catch (Exception ex) { Log.Error("backdrop", ex); return null; }
    }

    void Bloom(IReadOnlyList<string> files, WebDrop? web = null, Offer? offer = null)
    {
        _seedTimeout.Stop();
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
        if (_state == State.Seed) _state = State.Drag;

        int session = _session;
        var first = files[0];
        Task.Run(() => LinuxPlatform.Thumbnail(first, 48)).ContinueWith(t =>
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
        await Task.Delay(230);
        if (session != _session) return;
        FinishHide();
    }

    async void FinishHide()
    {
        DisposeAhead();
        _win.View.Reset();
        await Task.Delay(34);
        if (_state != State.Leaving) return;
        _win.Hide(); // and with it the layer that caught the clicks
        if (_shaped && _input != null && _win.XWindow != IntPtr.Zero) { X11.Unshape(_input.Display, _win.XWindow); _shaped = false; }
        _state = State.Hidden;
        if (_input != null) _input.Hot = false;
        _files = [];
        _pages = null;
        _web = null;
        _pager.Clear();
        _offer?.Closed(used: false);
        _offer = null;
    }

    // ---------- XDND ----------

    static List<string>? FilesOf(DragEventArgs e)
    {
        try
        {
            var items = e.DataTransfer.TryGetFiles();
            if (items == null) return null;
            var all = items.Select(i => i.TryGetLocalPath()).OfType<string>().Select(Package.RealPath).ToList();
            // some of them out of the Flatpak's sight: none then, and the card says which, rather than a flower for the rest as if that were all
            return Package.Hidden(all).Count > 0 ? [] : all.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
        }
        catch { return null; }
    }

    // ---------- the drop tab (Wayland) ----------

    /// <summary>The tab's drag has something for us.</summary>
    public bool TabHolds { get; private set; }

    /// <summary>A drag came onto the tab: bloom beside it. False when it carries nothing we can use.</summary>
    public bool FromTab(DragEventArgs e, ScreenPoint beside)
    {
        TabHolds = false;
        if (!Settings.Current.Enabled) return false;
        if (_state == State.Drag) { _leaveTimer.Stop(); return TabHolds = true; } // back from the flower
        if (_state != State.Hidden) return false;
        var files = FilesOf(e);
        var web = AvaloniaDrag.Read(e.DataTransfer, files);
        if (web == null && files is not { Count: > 0 }) { Wayland.Reach.Explain(e.DataTransfer); return false; }
        ShowAt(beside, State.Seed);
        _web = web;
        Bloom(web?.Files ?? files!, web);
        return TabHolds = true;
    }

    /// <summary>On its way to the flower, or gone: the flower waits a moment for it.</summary>
    public void LeftTab()
    {
        if (!TabHolds) return;
        TabHolds = false;
        if (_state != State.Drag) return;
        _leaveTimer.Interval = TimeSpan.FromMilliseconds(2000);
        _leaveTimer.Start();
    }

    /// <summary>Dropped on the tab itself: the same flower, to click. A web picture has to be taken out of the drag now.</summary>
    public bool DroppedOnTab(DragEventArgs e)
    {
        if (!TabHolds || _state != State.Drag) return false;
        TabHolds = false;
        _web?.Grab(new AvaloniaDrag(e.DataTransfer));
        _state = State.Click;
        _releaseTimer.Stop();
        _leaveTimer.Stop();
        if (Under != null)
        {
            Under.Catch(_win);
            Raise();
        }
        _win.Activate();
        return true;
    }

    /// <summary>Above the layer that catches the clicks, which came later. wlroots stacks unmanaged windows in the order they appear and knows no other.</summary>
    void Raise()
    {
        var at = _win.Position;
        _win.Hide();
        _win.Show();
        _win.Position = at;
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
            _web = AvaloniaDrag.Read(e.DataTransfer, files); // null for an ordinary file drag
            if (_web != null) Bloom(_web.Files, _web);
            else if (files == null || files.Count == 0) { Wayland.Reach.Explain(e.DataTransfer); e.DragEffects = DragDropEffects.None; Hide(); return; }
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
        // never MOVE: with Shift held a file manager would delete the source after a "move" drop
        e.DragEffects = idx >= 0 ? DragDropEffects.Copy : DragDropEffects.None;
    }

    void OnDragLeave(object? sender, DragEventArgs e)
    {
        _win.View.SetHover(-1);
        SyncAhead();
        if (_state != State.Drag) return;
        _leaveTimer.Interval = TimeSpan.FromMilliseconds(520);
        _leaveTimer.Start();
    }

    void OnDrop(object? sender, DragEventArgs e)
    {
        if (Diag) Log.Info($"drop state={_state} petal={_win.View.HitTestPetal(e.GetPosition(_win))}");
        _releaseTimer.Stop();
        if (_state != State.Drag) { Hide(); return; }
        e.DragEffects = DragDropEffects.Copy;
        int idx = _win.View.HitTestPetal(e.GetPosition(_win));
        // the picture a browser drags lives only as long as the drop: copy it out now
        if (_web != null && idx >= 0 && idx < _win.View.CurrentActions.Count) _web.Grab(new AvaloniaDrag(e.DataTransfer));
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
        Under?.Release(_win);
        _state = State.Leaving;
        _seedTimeout.Stop();
        int session = _session;
        _win.View.Launch(idx);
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
