namespace Convertino.Native;

/// <summary>
/// Watches the pointer and keyboard on macOS by polling Quartz's combined session state (the same idea as the
/// X11 poller): no event tap, so nothing waits on Convertino, and it keeps working while Finder runs a drag session.
/// Fires on the UI thread via the post callback.
/// </summary>
public sealed class MacInput : IDisposable
{
    readonly Action<Action> _post;
    Thread? _thread;
    volatile bool _run = true;

    /// <summary>The trigger key (Shift, Control or Option, from the settings) went down. Args: dragging?, where.</summary>
    public event Action<bool, ScreenPoint>? TriggerDown;
    /// <summary>The trigger key came back up.</summary>
    public event Action? TriggerUp;
    /// <summary>Tab went down (arg: Shift held → previous). Like Esc, only seen with Input Monitoring.</summary>
    public event Action<bool>? Tab;
    /// <summary>A letter or digit went down while the flower is open (<see cref="Hot"/>). Needs Input Monitoring too; watched, not taken: the app in front sees it as well.</summary>
    public event Action<char, char>? Letter;
    public event Action? Erase;
    public event Action<ScreenPoint>? ButtonDown;
    public event Action<ScreenPoint>? ButtonUp;
    public event Action? Escape;

    /// <summary>Poll faster while something interesting may happen.</summary>
    public volatile bool Hot;

    public MacInput(Action<Action> post) => _post = post;

    public void Start()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "Convertino input" };
        _thread.Start();
    }

    public ScreenPoint Pointer
    {
        get
        {
            var p = Quartz.Cursor();
            return new ScreenPoint((int)Math.Round(p.X), (int)Math.Round(p.Y));
        }
    }

    void Loop()
    {
        bool lDown = false, rDown = false, dragging = false, trigger = false, esc = false, tab = false;
        double downX = 0, downY = 0;
        bool diag = Overlay.OverlayController.Diag;
        while (_run)
        {
            bool l, r, t, e, tb, shift;
            ulong flagsNow;
            CGPoint c;
            try
            {
                l = Quartz.CGEventSourceButtonState(Quartz.CombinedSessionState, Quartz.LeftButton);
                r = Quartz.CGEventSourceButtonState(Quartz.CombinedSessionState, Quartz.RightButton);
                ulong flag = Settings.Current.TriggerKey.Modifier() switch
                {
                    ModifierKey.Ctrl => Quartz.ControlFlag,
                    ModifierKey.Alt => Quartz.OptionFlag,
                    _ => Quartz.ShiftFlag,
                };
                ulong flags = Quartz.CGEventSourceFlagsState(Quartz.CombinedSessionState);
                flagsNow = flags;
                t = (flags & flag) != 0;
                shift = (flags & Quartz.ShiftFlag) != 0;
                // plain keys may read as "up" without Input Monitoring; Esc and Tab are niceties (dragging away also
                // cancels, the trigger key and the wheel also flip, and in click mode the flower's window gets Tab itself)
                e = Quartz.CGEventSourceKeyState(Quartz.CombinedSessionState, Quartz.EscapeKey);
                tb = Quartz.CGEventSourceKeyState(Quartz.CombinedSessionState, Quartz.TabKey);
                c = Quartz.Cursor();
            }
            catch (Exception ex) { Log.Error("input poll", ex); return; }
            var pt = new ScreenPoint((int)Math.Round(c.X), (int)Math.Round(c.Y));

            if (l && !lDown) { downX = c.X; downY = c.Y; dragging = false; _post(() => ButtonDown?.Invoke(pt)); if (diag) Log.Info($"mac button down {pt}"); }
            if (!l && lDown) { dragging = false; _post(() => ButtonUp?.Invoke(pt)); }
            if (r && !rDown) _post(() => ButtonDown?.Invoke(pt));
            rDown = r;
            if (l && !dragging && (Math.Abs(c.X - downX) > 6 || Math.Abs(c.Y - downY) > 6)) { dragging = true; if (diag) Log.Info("mac dragging"); }
            lDown = l;

            if (t && !trigger) { bool d = dragging && l; _post(() => TriggerDown?.Invoke(d, pt)); if (diag) Log.Info($"mac trigger d={d}"); }
            if (!t && trigger) _post(() => TriggerUp?.Invoke());
            trigger = t;
            if (e && !esc) _post(() => Escape?.Invoke());
            esc = e;
            if (tb && !tab) { bool back = shift; _post(() => Tab?.Invoke(back)); }
            tab = tb;

            if (Hot) Typed(flagsNow); else _watching = false;
            Thread.Sleep(l || Hot ? 12 : 40);
        }
    }

    // key codes stand for places on the keyboard, whatever the layout
    static readonly (ushort Code, char Latin)[] Places =
    [
        (0, 'a'), (1, 's'), (2, 'd'), (3, 'f'), (4, 'h'), (5, 'g'), (6, 'z'), (7, 'x'), (8, 'c'), (9, 'v'), (11, 'b'), (12, 'q'), (13, 'w'), (14, 'e'), (15, 'r'), (16, 'y'), (17, 't'),
        (31, 'o'), (32, 'u'), (34, 'i'), (35, 'p'), (37, 'l'), (38, 'j'), (40, 'k'), (45, 'n'), (46, 'm'),
        (18, '1'), (19, '2'), (20, '3'), (21, '4'), (23, '5'), (22, '6'), (26, '7'), (28, '8'), (25, '9'), (29, '0'),
        (30, ']'), (33, '['), (39, '\''), (41, ';'), (43, ','), (47, '.'), (50, '`'), (51, '\b'),
    ];
    readonly HashSet<ushort> _held = [];
    bool _watching;

    /// <summary>Keys that went down since the last look, for the petal search.</summary>
    void Typed(ulong flags)
    {
        // held since before the flower opened: not typed into it
        bool first = !_watching;
        if (first) _held.Clear();
        _watching = true;
        var mod = Settings.Current.TriggerKey.Modifier();
        bool chord = (flags & Quartz.CommandFlag) != 0 || (flags & Quartz.ControlFlag) != 0 && mod != ModifierKey.Ctrl || (flags & Quartz.OptionFlag) != 0 && mod != ModifierKey.Alt;
        foreach (var (code, latin) in Places)
        {
            if (!Quartz.CGEventSourceKeyState(Quartz.CombinedSessionState, code)) { _held.Remove(code); continue; }
            if (!_held.Add(code) || first || chord) continue;
            if (latin == '\b') { _post(() => Erase?.Invoke()); continue; }
            char local = PetalSearch.ByPosition(latin, L.Code);
            if (char.IsLetterOrDigit(local)) _post(() => Letter?.Invoke(latin, local));
        }
    }

    public void Dispose()
    {
        _run = false;
        _thread?.Join(300);
    }
}
