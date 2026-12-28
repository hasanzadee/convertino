using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Convertino.Native;

namespace Convertino.Wayland;

/// <summary>
/// On Wayland an X11 app knows neither where the pointer is nor what's on the clipboard until one of its own windows has
/// them. This is that window: invisible, over all screens, just before the flower opens for something that wasn't dragged.
/// The compositor tells it where the pointer is; it stays with the flower or the panel, so a click beside them closes them,
/// and goes with them: a layer nobody sees and nobody closes would swallow the next click or drag. It belongs under them, but
/// wlroots stacks such windows by when their first picture is there; so it leaves out the place they take, whatever the order.
/// </summary>
public sealed class Underlay
{
    readonly X11Input _input;
    readonly Window _win;
    readonly DispatcherTimer _alone = new() { Interval = TimeSpan.FromSeconds(3) };
    /// <summary>The windows it is there for.</summary>
    readonly HashSet<Window> _above = [];
    TaskCompletionSource? _active;

    /// <summary>A click beside the flower, or Esc.</summary>
    public event Action? Dismissed;
    /// <summary>Where the pointer was when it last opened.</summary>
    public ScreenPoint? Pointer { get; private set; }

    public Underlay(X11Input input)
    {
        _input = input;
        _win = new Window
        {
            WindowDecorations = WindowDecorations.None, TransparencyLevelHint = [WindowTransparencyLevel.Transparent], Background = Brushes.Transparent, TransparencyBackgroundFallback = Brushes.Transparent,
            Topmost = true, ShowInTaskbar = false, ShowActivated = true, CanResize = false, Title = "Convertino",
            // something to hit: a window without content passes the pointer on
            Content = new Border { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) },
        };
        _win.Activated += (_, _) => _active?.TrySetResult();
        // it is gone before the button comes up: still holding the pointer then, it would get the next click too, wherever that is
        _win.PointerPressed += (_, e) => { e.Pointer.Capture(null); Dismiss(); };
        _win.KeyDown += (_, e) => { if (e.Key == Key.Escape) Dismiss(); };
        _alone.Tick += (_, _) => Close();
    }

    public bool IsOpen => _win.IsVisible;

    void Show(PixelRect all, double scale)
    {
        if (!_win.IsVisible)
        {
            if (_win.TryGetPlatformHandle()?.Handle is { } h && h != IntPtr.Zero) X11.OverrideRedirect(_input.Display, h, Session.Unmanaged(drag: false));
            (_win.Width, _win.Height) = (all.Width / scale, all.Height / scale);
            _win.Position = new PixelPoint(all.X, all.Y);
            Around();
            _win.Show();
            _win.Position = new PixelPoint(all.X, all.Y);
        }
        _win.Activate();
    }

    (PixelRect All, double Scale)? Desk()
    {
        var screens = _win.Screens.All;
        return screens.Count == 0 ? null : (screens.Select(s => s.Bounds).Aggregate((a, b) => a.Union(b)), (_win.Screens.Primary ?? screens[0]).Scaling);
    }

    /// <summary>Only the catching of clicks and Esc, for a window that is on screen already. That one has to be put above it again.</summary>
    public void Catch(Window above)
    {
        if (Desk() is not { } d) return;
        Show(d.All, d.Scale);
        Keep(above);
    }

    /// <summary>Show it and wait a moment for the pointer and, with <paramref name="focus"/>, for the keyboard (KWin and wlroots let only the active window read the clipboard).</summary>
    public async Task Open(bool focus)
    {
        _alone.Stop();
        if (Desk() is not var (all, scale)) return;
        var old = _input.Pointer;
        _active = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Show(all, scale);
        var limit = Task.Delay(400);
        var kwin = KWinCursor.Ask();
        // sway tells an unmanaged window about a resting pointer only with the next movement: one of no pixels will do,
        // once the window is on screen, and nothing says when that is
        var sway = Environment.GetEnvironmentVariable("SWAYSOCK") != null ? Paths.Which("swaymsg") : null;
        // the X server first says the place it remembers; the compositor's word comes right after. No other place: it was right all along
        for (int i = 0; i < (sway != null ? 15 : 10) && _input.Pointer == old; i++)
        {
            if (sway != null && i % 3 == 0)
                try { using var p = Process.Start(new ProcessStartInfo(sway, ["-q", "seat - cursor move 0 0"]) { UseShellExecute = false }); } catch (Exception ex) { Log.Info($"swaymsg: {ex.Message}"); sway = null; }
            await Task.Delay(20);
        }
        if (focus && !_win.IsActive) await Task.WhenAny(_active.Task, limit);
        // the compositor passes the selection on right after the focus
        if (focus) await Task.Delay(60);
        // its X11 screens are bigger than KWin's own when it leaves the scaling to the apps
        Pointer = await kwin is { } k ? new ScreenPoint((int)Math.Round(all.X + k.X * all.Width / k.Width), (int)Math.Round(all.Y + k.Y * all.Width / k.Width))
            : _input.Pointer;
        if (Overlay.OverlayController.Diag) Log.Info($"underlay {all} scale {scale}: at {_win.Position} pointer {Pointer} x11 {_input.Pointer} active {_win.IsActive}");
        // the panel was open already: this one took its focus, so it closed and took this one with it
        if (!_win.IsVisible) Show(all, scale);
        if (!Needed) _alone.Start(); // unless a flower opens above it
    }

    bool Needed => _above.Any(w => w.IsVisible);

    /// <summary>Stay for as long as this window is on screen, whichever way it leaves. One that hasn't come yet has the usual few seconds.</summary>
    public void Keep(Window above)
    {
        if (_above.Add(above)) { above.PropertyChanged += Watch; above.PositionChanged += Moved; above.Resized += Resized; }
        if (above.IsVisible) _alone.Stop();
        Around();
    }

    void Leave(Window w) { w.PropertyChanged -= Watch; w.PositionChanged -= Moved; w.Resized -= Resized; }
    void Moved(object? sender, PixelPointEventArgs e) => Around();
    void Resized(object? sender, WindowResizedEventArgs e) => Around();

    /// <summary>Leaves the pointer to the windows it is there for, where they are now. To be called again when one of them changes its shape.</summary>
    public void Around()
    {
        if (_win.TryGetPlatformHandle()?.Handle is not { } h || h == IntPtr.Zero) return;
        X11.ShapeAround(_input.Display, h, _above.Select(w => (w.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero, w.Position.X - _win.Position.X, w.Position.Y - _win.Position.Y)).Where(w => w.Item1 != IntPtr.Zero));
        // XWayland tells the compositor with the window's next picture, and one that never changes has none
        (_win.Content as Control)?.InvalidateVisual();
    }

    void Watch(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Visual.IsVisibleProperty || sender is not Window w) return;
        // a moment later: a window that is put above everything again goes and comes back at once
        Dispatcher.UIThread.Post(() => { if (w.IsVisible) { _alone.Stop(); Around(); } else Release(w); });
    }

    /// <summary>This window needs it no more (or never came: null); gone unless another one does.</summary>
    public void Release(Window? above = null)
    {
        if (above != null && _above.Remove(above)) Leave(above);
        if (!Needed) Close();
    }

    /// <summary>Like a click beside: whatever is above it closes too.</summary>
    public void Dismiss()
    {
        if (!_win.IsVisible) return;
        Close();
        Dismissed?.Invoke();
    }

    void Close()
    {
        _alone.Stop();
        foreach (var w in _above) Leave(w);
        _above.Clear();
        if (_win.IsVisible) _win.Hide();
    }
}
