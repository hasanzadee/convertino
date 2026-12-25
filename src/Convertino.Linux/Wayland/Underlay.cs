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
/// The compositor tells it where the pointer is; it stays under the flower, so a click beside the flower closes it.
/// </summary>
public sealed class Underlay
{
    readonly X11Input _input;
    readonly Window _win;
    readonly DispatcherTimer _alone = new() { Interval = TimeSpan.FromSeconds(3) };
    TaskCompletionSource<PixelPoint?>? _pointer;
    TaskCompletionSource? _active;

    /// <summary>A click beside the flower, or Esc.</summary>
    public event Action? Dismissed;
    /// <summary>Where the pointer was when it last opened; null when no compositor event came.</summary>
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
        void At(object? _, PointerEventArgs e) => _pointer?.TrySetResult(_win.PointToScreen(e.GetPosition(_win)));
        _win.PointerEntered += At;
        _win.PointerMoved += At;
        _win.Activated += (_, _) => _active?.TrySetResult();
        _win.PointerPressed += (_, _) => { Close(); Dismissed?.Invoke(); };
        _win.KeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); Dismissed?.Invoke(); } };
        _alone.Tick += (_, _) => Close();
    }

    /// <summary>Show it and wait a moment for the pointer and, with <paramref name="focus"/>, for the keyboard (KWin and wlroots let only the active window read the clipboard).</summary>
    public async Task Open(bool focus)
    {
        _alone.Stop();
        var screens = _win.Screens.All.Select(s => s.Bounds).ToList();
        if (screens.Count == 0) return;
        var all = screens.Aggregate((a, b) => a.Union(b));
        double scale = _win.Screens.Primary?.Scaling ?? 1;
        _pointer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _active = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_win.IsVisible)
        {
            if (_win.TryGetPlatformHandle()?.Handle is { } h && h != IntPtr.Zero) X11.OverrideRedirect(_input.Display, h, Session.Unmanaged(drag: false));
            (_win.Width, _win.Height) = (all.Width / scale, all.Height / scale);
            _win.Position = new PixelPoint(all.X, all.Y);
            _win.Show();
            _win.Position = new PixelPoint(all.X, all.Y);
        }
        _win.Activate();
        var limit = Task.Delay(400);
        await Task.WhenAny(_pointer.Task, limit);
        if (focus && !_win.IsActive) await Task.WhenAny(_active.Task, limit);
        // the compositor passes the selection on right after the focus
        if (focus) await Task.Delay(60);
        Pointer = _pointer.Task.IsCompletedSuccessfully && _pointer.Task.Result is { } p ? new ScreenPoint(p.X, p.Y) : null;
        if (Overlay.OverlayController.Diag) Log.Info($"underlay {all} scale {scale}: pointer {Pointer} active {_win.IsActive}");
        _alone.Start(); // unless a flower opens above it
    }

    public void Keep() => _alone.Stop();

    public void Close()
    {
        _alone.Stop();
        if (_win.IsVisible) _win.Hide();
    }
}
