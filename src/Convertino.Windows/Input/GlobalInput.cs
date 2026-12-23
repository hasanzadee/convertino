using System.Runtime.InteropServices;
using System.Windows.Threading;
using Convertino.Native;
using static Convertino.Native.Win32;

namespace Convertino.Input;

/// <summary>
/// Low-level keyboard + mouse hooks on a dedicated thread (so a busy UI thread never lags the
/// system cursor). Interesting moments are marshalled to the UI dispatcher as events.
/// </summary>
public sealed class GlobalInput : IDisposable
{
    readonly Dispatcher _ui;
    readonly HookProc _kbProc;
    readonly HookProc _msProc;
    Thread? _thread;
    uint _threadId;
    IntPtr _kbHook, _msHook;

    // mouse state (hook thread only)
    bool _lDown;
    bool _dragging;
    POINT _downAt;
    int _dragThreshold = 6;

    // keyboard state (hook thread only)
    bool _triggerHeld;
    bool _shiftHeld;
    bool _tabDown, _tabOurs;
    readonly HashSet<uint> _down = [], _ours = []; // letters and Backspace, as with Tab
    bool _otherKeyDuringShift;
    uint _shiftDownTime;
    uint _lastTapUpTime;

    /// <summary>The trigger key (Shift, Ctrl or Alt, from the settings) went down. Args: whether a left-button drag is in progress, cursor position.</summary>
    public event Action<bool, POINT>? TriggerDown;
    /// <summary>The trigger key came back up.</summary>
    public event Action? TriggerUp;
    /// <summary>Tab went down while <see cref="Paging"/> is set (arg: Shift held → previous). The key is kept from other apps.</summary>
    public event Action<bool>? Tab;
    /// <summary>A letter or digit went down while <see cref="Paging"/> is set: as on a US keyboard, and as the user's layout types it. Kept from other apps.</summary>
    public event Action<char, char>? Letter;
    /// <summary>Backspace, the same way (repeats too).</summary>
    public event Action? Erase;
    /// <summary>Wheel turned over the <see cref="Paging"/> area (arg: WHEEL_DELTA units, &gt; 0 = up/away). Kept from other apps.</summary>
    public event Action<int>? Wheel;
    /// <summary>Shift was tapped twice quickly with no other key in between (and no mouse drag). Always Shift, whatever the trigger key.</summary>
    public event Action<POINT>? ShiftDoubleTap;
    public event Action<POINT>? MouseDown;
    public event Action<POINT>? MouseUp;
    public event Action? Escape;

    public GlobalInput(Dispatcher ui)
    {
        _ui = ui;
        _kbProc = KeyboardProc;
        _msProc = MouseProc;
    }

    public void Start()
    {
        _dragThreshold = Math.Max(4, Math.Max(GetSystemMetrics(SM_CXDRAG), GetSystemMetrics(SM_CYDRAG)) + 2);
        var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _threadId = GetCurrentThreadId();
            var mod = GetModuleHandle(null);
            _kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, _kbProc, mod, 0);
            _msHook = SetWindowsHookEx(WH_MOUSE_LL, _msProc, mod, 0);
            Log.Info($"hooks installed kb={_kbHook != IntPtr.Zero} ms={_msHook != IntPtr.Zero}");
            ready.Set();
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
            if (_kbHook != IntPtr.Zero) UnhookWindowsHookEx(_kbHook);
            if (_msHook != IntPtr.Zero) UnhookWindowsHookEx(_msHook);
        })
        {
            IsBackground = true,
            Name = "Convertino input hooks",
            Priority = ThreadPriority.Highest,
        };
        _thread.Start();
        ready.Wait(2000);
    }

    readonly object _pagingLock = new();
    RECT? _paging;

    /// <summary>
    /// Screen rect of the open flower (null while it's closed or still a seed). Meanwhile Tab and the wheel over it
    /// flip its rings and are swallowed: during an OLE drag they'd otherwise reach Explorer behind the flower.
    /// </summary>
    public RECT? Paging
    {
        get { lock (_pagingLock) return _paging; }
        set { lock (_pagingLock) _paging = value; }
    }

    /// <summary>Whether a key is down right now (the dev self-test swaps in its own).</summary>
    internal Func<int, bool> IsKeyDown = vk => (GetAsyncKeyState(vk) & 0x8000) != 0;

    public bool IsLeftDown => _lDown;
    public bool IsDragging => _dragging;

    void Post(Action a) => _ui.BeginInvoke(DispatcherPriority.Send, a);

    IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            int msg = wParam.ToInt32();
            bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
            bool up = msg == WM_KEYUP || msg == WM_SYSKEYUP;
            bool isShift = k.vkCode is VK_LSHIFT or VK_RSHIFT or VK_SHIFT;
            bool isTrigger = Settings.Current.TriggerKey.Modifier() switch
            {
                ModifierKey.Ctrl => k.vkCode is VK_LCONTROL or VK_RCONTROL or VK_CONTROL,
                ModifierKey.Alt => k.vkCode is VK_LMENU or VK_RMENU or VK_MENU,
                _ => isShift,
            };

            if (isTrigger)
            {
                if (down && !_triggerHeld)
                {
                    _triggerHeld = true;
                    bool dragging = _dragging && _lDown;
                    GetCursorPos(out var pt);
                    Post(() => TriggerDown?.Invoke(dragging, pt));
                }
                else if (up && _triggerHeld)
                {
                    _triggerHeld = false;
                    Post(() => TriggerUp?.Invoke());
                }
            }

            if (isShift)
            {
                if (down && !_shiftHeld)
                {
                    _shiftHeld = true;
                    _otherKeyDuringShift = false;
                    _shiftDownTime = k.time;
                }
                else if (up && _shiftHeld)
                {
                    _shiftHeld = false;
                    bool cleanTap = !_otherKeyDuringShift && !_lDown && k.time - _shiftDownTime < 350;
                    if (cleanTap)
                    {
                        if (_lastTapUpTime != 0 && k.time - _lastTapUpTime < 420)
                        {
                            _lastTapUpTime = 0;
                            GetCursorPos(out var pt);
                            Post(() => ShiftDoubleTap?.Invoke(pt));
                        }
                        else _lastTapUpTime = k.time;
                    }
                    else _lastTapUpTime = 0;
                }
            }
            else if (down)
            {
                _otherKeyDuringShift = true;
                _lastTapUpTime = 0;
                if (k.vkCode == VK_ESCAPE) Post(() => Escape?.Invoke());
            }

            if (k.vkCode == VK_TAB)
            {
                // a press is the flower's when it starts while the flower is open and isn't a system chord
                // (Alt+Tab, Win+Tab, Ctrl+Tab), unless that modifier is the trigger key. Its repeats and its key-up
                // stay with it even if the flower closes meanwhile, so no app ever sees half a Tab press.
                if (down && !_tabDown)
                {
                    _tabDown = true;
                    _tabOurs = Paging != null && !Chord(k);
                    if (_tabOurs) { bool back = _shiftHeld; Post(() => Tab?.Invoke(back)); }
                }
                if (up) { bool ours = _tabOurs; _tabDown = _tabOurs = false; if (ours) return 1; }
                else if (down && _tabOurs) return 1;
            }
            else if (down)
            {
                // typing searches the petals; a press belongs to the flower by the same rules as Tab's
                if (_down.Add(k.vkCode))
                {
                    if (Paging != null && !Chord(k) && Typed(k) is { } key)
                    {
                        _ours.Add(k.vkCode);
                        Post(() => { if (key.Latin == '\b') Erase?.Invoke(); else Letter?.Invoke(key.Latin, key.Local); });
                    }
                }
                else if (k.vkCode == VK_BACK && _ours.Contains(k.vkCode) && Paging != null) Post(() => Erase?.Invoke());
                if (_ours.Contains(k.vkCode)) return 1;
            }
            else if (up)
            {
                _down.Remove(k.vkCode);
                if (_ours.Remove(k.vkCode)) return 1;
            }
        }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    /// <summary>Alt, Ctrl or Win is held: a shortcut of the system or an app, unless that modifier is the trigger key.</summary>
    bool Chord(KBDLLHOOKSTRUCT k)
    {
        var mod = Settings.Current.TriggerKey.Modifier();
        return ((k.flags & LLKHF_ALTDOWN) != 0 && mod != ModifierKey.Alt)
            || (IsKeyDown(VK_CONTROL) && mod != ModifierKey.Ctrl)
            || IsKeyDown(VK_LWIN) || IsKeyDown(VK_RWIN);
    }

    /// <summary>What a key types (the dev self-test swaps in a layout of its own).</summary>
    internal Func<uint, uint, char> CharOf = Win32.CharOf;

    /// <summary>A key that types something a petal's name can have; '\b' for Backspace; null for all others.</summary>
    (char Latin, char Local)? Typed(KBDLLHOOKSTRUCT k)
    {
        if (k.vkCode == VK_BACK) return ('\b', '\b');
        char latin = k.vkCode switch
        {
            >= 'A' and <= 'Z' => (char)(k.vkCode + 32),
            >= '0' and <= '9' => (char)k.vkCode,
            >= 0x60 and <= 0x69 => (char)('0' + k.vkCode - 0x60), // number pad
            0xBA => ';', 0xBC => ',', 0xBE => '.', 0xC0 => '`', 0xDB => '[', 0xDD => ']', 0xDE => '\'',
            _ => '\0',
        };
        if (latin == '\0') return null;
        char local = latin is >= '0' and <= '9' ? latin : CharOf(k.vkCode, k.scanCode);
        if (!char.IsLetterOrDigit(local)) local = latin;
        return char.IsLetterOrDigit(local) ? (latin, local) : null; // punctuation that is no letter in this layout: not ours
    }

    IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            switch (msg)
            {
                case WM_MOUSEMOVE:
                    if (_lDown && !_dragging)
                    {
                        var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                        if (Math.Abs(m.pt.X - _downAt.X) > _dragThreshold || Math.Abs(m.pt.Y - _downAt.Y) > _dragThreshold)
                            _dragging = true;
                    }
                    break;
                case WM_LBUTTONDOWN:
                {
                    var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    _lDown = true;
                    _dragging = false;
                    _downAt = m.pt;
                    _lastTapUpTime = 0;
                    var pt = m.pt;
                    Post(() => MouseDown?.Invoke(pt));
                    break;
                }
                case WM_LBUTTONUP:
                {
                    var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    _lDown = false;
                    _dragging = false;
                    var pt = m.pt;
                    Post(() => MouseUp?.Invoke(pt));
                    break;
                }
                case WM_MOUSEWHEEL:
                {
                    if (Paging is not { } area) break;
                    var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    if (!area.Contains(m.pt)) break;
                    int delta = (short)(m.mouseData >> 16);
                    Post(() => Wheel?.Invoke(delta));
                    return 1;
                }
                case WM_RBUTTONDOWN:
                {
                    var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    var pt = m.pt;
                    Post(() => MouseDown?.Invoke(pt));
                    break;
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    // ---- dev (Convertino.exe --paging-selftest): the same data Windows hands the hooks, without installing them ----

    /// <summary>One key event through the keyboard hook callback; returns its result (≠ 0 = kept from other apps).</summary>
    internal IntPtr DevKey(int vk, bool up, bool alt = false)
    {
        var k = new KBDLLHOOKSTRUCT { vkCode = (uint)vk, flags = alt ? LLKHF_ALTDOWN : 0u, time = (uint)Environment.TickCount };
        var p = Marshal.AllocHGlobal(Marshal.SizeOf<KBDLLHOOKSTRUCT>());
        int msg = alt ? (up ? WM_SYSKEYUP : WM_SYSKEYDOWN) : (up ? WM_KEYUP : WM_KEYDOWN);
        try { Marshal.StructureToPtr(k, p, false); return KeyboardProc(0, msg, p); }
        finally { Marshal.FreeHGlobal(p); }
    }

    /// <summary>One WM_MOUSEWHEEL notch through the mouse hook callback (delta in WHEEL_DELTA units, &gt; 0 = up).</summary>
    internal IntPtr DevWheel(POINT at, int delta)
    {
        var m = new MSLLHOOKSTRUCT { pt = at, mouseData = (uint)(delta << 16), time = (uint)Environment.TickCount };
        var p = Marshal.AllocHGlobal(Marshal.SizeOf<MSLLHOOKSTRUCT>());
        try { Marshal.StructureToPtr(m, p, false); return MouseProc(0, WM_MOUSEWHEEL, p); }
        finally { Marshal.FreeHGlobal(p); }
    }

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread?.Join(500);
    }
}
