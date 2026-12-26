using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Convertino.Native;
using Convertino.Overlay;
using Convertino.Ui;

namespace Convertino.Wayland;

/// <summary>
/// A small tab at the right edge of the screen, for desktops where nobody but the compositor sees a drag begin: drag files
/// onto it and the flower blooms beside it, drop them on it and the flower stays open to click. Off until the user wants
/// it. It is an ordinary X11 window, because every compositor tested passes native Wayland drags on to those.
/// </summary>
public sealed class DropTab
{
    const double W = 26, H = 112;
    readonly X11Input _input;
    readonly OverlayController _overlay;
    readonly TopLevel _host;
    Window? _win;
    Border? _face;

    /// <summary>A plain click on the tab (the panel: some desktops have no tray).</summary>
    public Action? Clicked { get; set; }

    public DropTab(X11Input input, OverlayController overlay)
    {
        _input = input;
        _overlay = overlay;
        _host = overlay.Host;
        Skin.Changed += Again;
        L.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(Again);
        if (_host.Screens is { } s) s.Changed += (_, _) => Place();
    }

    public bool Visible => _win != null;

    /// <summary>Shown or not, as the settings say now.</summary>
    public void Apply()
    {
        bool want = Settings.Current.DropTab && Settings.Current.Enabled;
        if (want && _win == null) Make();
        else if (!want && _win is { } w) { _win = null; w.Close(); }
    }

    void Again()
    {
        if (_win is not { } old) return;
        _win = null;
        old.Close();
        Make();
    }

    void Make()
    {
        var t = Skin.Current;
        var icon = new IconView { Key = "download", Width = 11, Height = 11, Brush = Skin.Solid_(t.AccentText) };
        var face = _face = new Border
        {
            Width = 16, Height = H - 12, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, CornerRadius = new CornerRadius(9, 0, 0, 9),
            Background = t.AccentGradient(), Opacity = .8, Child = icon, Cursor = new Cursor(StandardCursorType.Hand),
            BorderBrush = Skin.Solid_(Color.FromArgb(70, 255, 255, 255)), BorderThickness = new Thickness(1, 1, 0, 1),
            Transitions = [new DoubleTransition { Property = Avalonia.Layout.Layoutable.WidthProperty, Duration = TimeSpan.FromMilliseconds(120) }, new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(120) }],
        };
        var w = _win = new Window
        {
            WindowDecorations = WindowDecorations.None, TransparencyLevelHint = [WindowTransparencyLevel.Transparent], Background = Brushes.Transparent,
            Topmost = true, ShowInTaskbar = false, ShowActivated = false, Focusable = false, CanResize = false, Width = W, Height = H, Title = "Convertino drop tab",
            Content = new Panel { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Children = { face } },
        };
        w.Tag = this;
        ToolTip.SetTip(face, L.T("Drag files here for the flower · click for the panel"));
        DragDrop.SetAllowDrop(w, true);
        w.AddHandler(DragDrop.DragEnterEvent, (_, e) =>
        {
            Wide(true);
            e.DragEffects = _overlay.FromTab(e, Beside()) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });
        w.AddHandler(DragDrop.DragOverEvent, (_, e) => { e.DragEffects = _overlay.TabHolds ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; });
        w.AddHandler(DragDrop.DragLeaveEvent, (_, _) => { Wide(false); _overlay.LeftTab(); });
        w.AddHandler(DragDrop.DropEvent, (_, e) => { Wide(false); e.DragEffects = _overlay.DroppedOnTab(e) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; });
        w.PointerEntered += (_, _) => Wide(true);
        w.PointerExited += (_, _) => Wide(false);
        // GNOME can pass on the release that ends a drop here: a click also began on the tab
        bool pressed = false;
        w.PointerPressed += (_, e) => pressed = e.GetCurrentPoint(w).Properties.IsLeftButtonPressed;
        w.PointerReleased += (_, e) => { if (pressed && e.InitialPressMouseButton == MouseButton.Left) Clicked?.Invoke(); pressed = false; };
        if (w.TryGetPlatformHandle()?.Handle is { } h && h != IntPtr.Zero)
        {
            X11.OverrideRedirect(_input.Display, h, Session.Unmanaged(drag: true));
            X11.EveryDesktop(_input.Display, h);
        }
        Place();
        w.Show();
        Place();
    }

    void Wide(bool on)
    {
        if (_face is not { } f) return;
        f.Width = on ? W : 16;
        f.Opacity = on ? 1 : .8;
    }

    (PixelRect Work, double Scale) Screen()
    {
        var s = _host.Screens?.Primary ?? _host.Screens?.All.FirstOrDefault();
        return (s?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080), s?.Scaling ?? 1);
    }

    void Place()
    {
        if (_win == null) return;
        var (work, scale) = Screen();
        _win.Position = new PixelPoint(work.Right - (int)Math.Round(W * scale), work.Y + (work.Height - (int)Math.Round(H * scale)) / 2);
    }

    /// <summary>The flower's middle: its rim touches the tab, so a drag crosses from one to the other without a gap, and the first petal isn't already under the pointer.</summary>
    ScreenPoint Beside()
    {
        var (work, scale) = Screen();
        return new ScreenPoint(work.Right - (int)Math.Round((W + FlowerView.R2 + 12) * scale), work.Y + work.Height / 2);
    }
}
