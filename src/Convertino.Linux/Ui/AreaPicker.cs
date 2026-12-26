using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Convertino.Services;

namespace Convertino.Ui;

/// <summary>
/// Picks an area for a recording where the screen isn't frozen for it (macOS): a see-through window over every screen,
/// dark but for the selection. A drag stays on the screen it began on; a click takes the whole of it, Esc cancels.
/// </summary>
public sealed class AreaPicker : Window
{
    static readonly IBrush Dim = new SolidColorBrush(Color.FromArgb(110, 0, 0, 0));
    readonly TaskCompletionSource<Spot?> _done;
    readonly Spot _screen;
    Point? _from;
    Point _to;

    /// <param name="prepare">Above everything, on every Space.</param>
    /// <param name="current">Gives the way to cancel, for the global Esc.</param>
    public static async Task<Spot?> Pick(TopLevel host, Action<Window> prepare, Action<Action?> current)
    {
        var done = new TaskCompletionSource<Spot?>();
        var windows = host.Screens!.All.Select(s => new AreaPicker(new Spot(s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height), done)).ToList();
        current(() => done.TrySetResult(null));
        try
        {
            foreach (var w in windows) { w.Show(); prepare(w); w.Position = new PixelPoint(w._screen.X, w._screen.Y); }
            windows[0].Activate();
            return await done.Task;
        }
        finally
        {
            current(null);
            foreach (var w in windows) w.Close();
        }
    }

    AreaPicker(Spot screen, TaskCompletionSource<Spot?> done)
    {
        (_screen, _done) = (screen, done);
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        Title = "Convertino";
        Cursor = new Cursor(StandardCursorType.Cross);
        Position = new PixelPoint(screen.X, screen.Y);
        (Width, Height) = (screen.W / DesktopScaling, screen.H / DesktopScaling);
        var view = new View(this);
        Content = view;
        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed) { _done.TrySetResult(null); return; }
            _from = _to = e.GetPosition(this);
        };
        PointerMoved += (_, e) => { if (_from != null) { _to = e.GetPosition(this); view.InvalidateVisual(); } };
        PointerReleased += (_, e) =>
        {
            if (_from == null) return;
            _to = e.GetPosition(this);
            _done.TrySetResult(Selected is { W: >= 4 } or { H: >= 4 } ? Selected : _screen);
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) _done.TrySetResult(null); };
    }

    Rect Drag => _from is { } f ? new Rect(new Point(Math.Min(f.X, _to.X), Math.Min(f.Y, _to.Y)), new Point(Math.Max(f.X, _to.X), Math.Max(f.Y, _to.Y))).Intersect(new Rect(Bounds.Size)) : default;

    Spot Selected
    {
        get
        {
            var d = Drag;
            double s = DesktopScaling;
            return new Spot(_screen.X + (int)Math.Round(d.X * s), _screen.Y + (int)Math.Round(d.Y * s), (int)Math.Round(d.Width * s), (int)Math.Round(d.Height * s));
        }
    }

    /// <summary>For the snapshots: as if dragged.</summary>
    internal static AreaPicker Dev(Rect? drag) => new(new Spot(0, 0, 900, 520), new()) { _from = drag?.TopLeft, _to = drag?.BottomRight ?? default };

    sealed class View(AreaPicker owner) : Control
    {
        public override void Render(DrawingContext dc)
        {
            var full = new Rect(Bounds.Size);
            var r = owner.Drag;
            bool any = r.Width > 1 || r.Height > 1;
            // all of it takes clicks, the bright part too: nothing at all there would let them through to the window below
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), null, full);
            var outside = any ? new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(full), new RectangleGeometry(r)) : (Geometry)new RectangleGeometry(full);
            dc.DrawGeometry(Dim, null, outside);
            var t = Skin.Current;
            if (any) dc.DrawRectangle(null, new Pen(t.AccentGradient(r), 1.5), r);
            var s = owner.Selected;
            var text = new FormattedText(any ? $"{s.W} × {s.H}" : L.T("Drag over what to record  ·  click: whole screen  ·  Esc: cancel"), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 12.5, new SolidColorBrush(t.Text));
            double w = text.Width + 20, h = text.Height + 10;
            double x = Math.Clamp(any ? r.Right - w : (full.Width - w) / 2, 6, Math.Max(6, full.Width - w - 6)), y = any ? r.Bottom + 10 + h < full.Height ? r.Bottom + 10 : r.Bottom - h - 10 : 40;
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(232, t.Window.R, t.Window.G, t.Window.B)), new Pen(new SolidColorBrush(Skin.WithA(t.SubText, .3)), 1), new Rect(x, y, w, h), h / 2, h / 2);
            dc.DrawText(text, new Point(x + 10, y + 5));
        }
    }
}
