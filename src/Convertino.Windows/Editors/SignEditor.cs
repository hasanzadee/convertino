using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Convertino.Services;

namespace Convertino.Editors;

sealed class SignSurface : PageSurface
{
    public BitmapSource? Mark;
    public Rect At;
    int _corner = Nothing; // Moving, or the corner 0…3 being dragged
    const int Moving = -1, Nothing = -2;
    Point _from;
    Rect _was;

    public double Aspect => Mark == null ? 1 : Mark.PixelWidth / (double)Mark.PixelHeight;

    static Point[] Corners(Rect r) => [r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft];

    protected override void DrawOverlay(DrawingContext dc, Rect r)
    {
        if (Mark == null) return;
        var v = ToView(At);
        dc.PushClip(new RectangleGeometry(r));
        dc.DrawImage(Mark, v);
        dc.Pop();
        var accent = (Brush)Application.Current.Resources["Convertino.Accent"];
        dc.DrawRectangle(null, new Pen(accent, 1.2) { DashStyle = DashStyles.Dash }, v);
        foreach (var c in Corners(v)) dc.DrawEllipse(Brushes.White, new Pen(accent, 2), c, 5.5, 5.5);
    }

    int Hit(Point p)
    {
        if (Mark == null) return Nothing;
        var v = ToView(At);
        int c = Array.FindIndex(Corners(v), k => (k - p).Length < 14);
        return c >= 0 ? c : v.Contains(p) ? Moving : Nothing;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Mark == null) return;
        Focus();
        var p = e.GetPosition(this);
        _corner = Hit(p);
        if (_corner == Nothing) // a click puts it there
        {
            var i = ToImage(p);
            Move(new Point(i.X - At.Width / 2, i.Y - At.Height / 2));
            _corner = Moving;
        }
        (_from, _was) = (ToImage(p), At);
        CaptureMouse();
        e.Handled = true;
    }

    public void Move(Point to)
    {
        At = new Rect(Math.Clamp(to.X, -At.Width * .5, ImageSize.Width - At.Width * .5), Math.Clamp(to.Y, -At.Height * .5, ImageSize.Height - At.Height * .5), At.Width, At.Height);
        InvalidateVisual();
    }

    /// <summary>As wide as asked; the point given in fractions of the box stays where it is.</summary>
    public void Resize(double width, double fx, double fy)
    {
        width = Math.Clamp(width, 12, ImageSize.Width * 1.2);
        double h = width / Aspect;
        At = new Rect(At.X + (At.Width - width) * fx, At.Y + (At.Height - h) * fy, width, h);
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (!IsMouseCaptured)
        {
            Cursor = Hit(p) switch { Nothing => Cursors.Arrow, Moving => Cursors.SizeAll, 0 or 2 => Cursors.SizeNWSE, _ => Cursors.SizeNESW };
            return;
        }
        var d = ToImage(p) - _from;
        if (_corner == Moving) { Move(_was.TopLeft + d); return; }
        At = _was;
        bool left = _corner is 0 or 3, top = _corner is 0 or 1;
        Resize(_was.Width + Math.Max(left ? -d.X : d.X, (top ? -d.Y : d.Y) * Aspect), left ? 1 : 0, top ? 1 : 0);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { ReleaseMouseCapture(); _corner = Nothing; }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Mark == null) return;
        Resize(At.Width * (e.Delta > 0 ? 1.08 : 1 / 1.08), .5, .5);
        e.Handled = true;
    }
}

/// <summary>White paper to sign on with the mouse, a pen or a finger.</summary>
sealed class InkPad : FrameworkElement
{
    public List<List<(double X, double Y)>> Strokes { get; } = [];
    public string Ink = Signatures.Inks[0];
    public const double Pen = 3.2;

    public InkPad() { Cursor = Cursors.Pen; ClipToBounds = true; }

    protected override void OnRender(DrawingContext dc)
    {
        var all = new Rect(0, 0, ActualWidth, ActualHeight);
        dc.DrawRoundedRectangle(Brushes.White, null, all, 12, 12);
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(0xd0, 0xd0, 0xd0)), 1.5), new Point(all.Width * .12, all.Height * .72), new Point(all.Width * .88, all.Height * .72));
        var pen = new Pen(new SolidColorBrush(UiKit.Hex(Ink)), Pen) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        foreach (var s in Strokes)
        {
            if (s.Count == 1) { dc.DrawEllipse(pen.Brush, null, new Point(s[0].X, s[0].Y), Pen * .6, Pen * .6); continue; }
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(s[0].X, s[0].Y), false, false);
                for (int i = 1; i < s.Count - 1; i++) c.QuadraticBezierTo(new Point(s[i].X, s[i].Y), new Point((s[i].X + s[i + 1].X) / 2, (s[i].Y + s[i + 1].Y) / 2), true, true);
                c.LineTo(new Point(s[^1].X, s[^1].Y), true, true);
            }
            dc.DrawGeometry(null, pen, g);
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        Strokes.Add([(p.X, p.Y)]);
        CaptureMouse();
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured || Strokes.Count == 0) return;
        var p = e.GetPosition(this);
        var last = Strokes[^1][^1];
        if (Math.Abs(last.X - p.X) + Math.Abs(last.Y - p.Y) < 2) return;
        Strokes[^1].Add((p.X, p.Y));
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    public void Clear() { Strokes.Clear(); InvalidateVisual(); }
}

sealed class SignEditor : PdfEditor
{
    readonly PdfPages.Book _book;
    readonly SignSurface _page;
    readonly PageBar _bar;
    readonly InkPad _pad = new() { Margin = new Thickness(18) };
    readonly Grid _preview = new();
    readonly StackPanel _controls = new();
    readonly WrapPanel _sources = new(), _drawing = new();
    readonly TextBlock _hint = PdfEditors.Text(Ask, 14, true);
    readonly Border _hintBox;
    readonly ToggleButton _paper;
    readonly CheckMark _remember;
    byte[]? _mark;
    string? _file;
    Signatures.On _on = Signatures.On.This;

    static string Ask => L.T("Pick a picture of your signature or stamp, or draw it");

    public SignEditor(Job job, PdfPages.Book book) : base(job)
    {
        _book = book;
        _page = new SignSurface { Book = book };
        _bar = new PageBar(book.Count);
        _bar.Changed += () => _page.Show(_bar.Page);
        _page.Show(0);
        _hint.TextAlignment = TextAlignment.Center;
        _hintBox = new Border
        {
            Child = _hint, CornerRadius = new CornerRadius(10), Padding = new Thickness(18, 12, 18, 12), MaxWidth = 420, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        _hintBox.SetResourceReference(Border.BackgroundProperty, "Convertino.Window");
        _pad.Visibility = Visibility.Collapsed;
        _preview.Children.Add(_page);
        _preview.Children.Add(_hintBox);
        _preview.Children.Add(_pad);

        _paper = UiKit.Toggle(L.T("White → transparent"), true, on => { if (_file != null) _ = Pick(_file, on); }, L.T("For a photo of a signature on white paper"));
        _paper.Visibility = Visibility.Collapsed;
        _remember = new CheckMark(L.T("Remember on this computer"), false);

        _drawing.Children.Add(UiKit.Btn(L.T("Use this"), () => _ = Use()));
        _drawing.Children.Add(UiKit.Btn(L.T("Clear"), _pad.Clear));
        _drawing.Children.Add(UiKit.Btn(L.T("Back"), () => Draw(false)));
        foreach (var c in Signatures.Inks) _drawing.Children.Add(UiKit.Swatch(new SolidColorBrush(UiKit.Hex(c)), false, () => { _pad.Ink = c; _pad.InvalidateVisual(); }, size: 22));
        _drawing.Visibility = Visibility.Collapsed;
        _drawing.Margin = new Thickness(0, 0, 0, 8);

        var where = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        if (book.Count > 1)
        {
            where.Children.Add(UiKit.Chip(L.T("This page"), "signon", true, () => _on = Signatures.On.This));
            where.Children.Add(UiKit.Chip(L.T("All pages"), "signon", false, () => _on = Signatures.On.All));
            where.Children.Add(UiKit.Chip(L.T("Last page"), "signon", false, () => { _on = Signatures.On.Last; _bar.Page = book.Count - 1; }));
        }
        var row = new DockPanel();
        DockPanel.SetDock(_bar, Dock.Right);
        row.Children.Add(_bar);
        row.Children.Add(where);
        Sources();
        _controls.Children.Add(_sources);
        _controls.Children.Add(_drawing);
        _controls.Children.Add(row);
        _controls.Children.Add(PdfEditors.Text(L.T("A visual signature: a picture on the page, not a digital certificate"), 11.5));
    }

    void Sources()
    {
        _sources.Children.Clear();
        _sources.Margin = new Thickness(0, 0, 0, 4);
        _sources.Children.Add(UiKit.Btn(L.T("Picture…"), () => { if (PdfEditors.AskPicture(Shell) is { } f) _ = Pick(f); }));
        _sources.Children.Add(UiKit.Btn(L.T("Draw"), () => Draw(true)));
        _sources.Children.Add(_paper);
        bool any = false;
        foreach (var f in Signatures.Recent())
        {
            BitmapSource pic;
            try { pic = PdfEditors.Bitmap(File.ReadAllBytes(f)); } catch { continue; }
            any = true;
            var b = new Border
            {
                Child = new Image { Source = pic, Stretch = Stretch.Uniform, Margin = new Thickness(4, 2, 4, 2) }, Width = 74, Height = 32, CornerRadius = new CornerRadius(7),
                Background = Brushes.White, Margin = new Thickness(6, 0, 0, 6), Cursor = Cursors.Hand, ToolTip = L.T("Use again"),
            };
            b.MouseLeftButtonUp += (_, _) =>
            {
                try { var png = File.ReadAllBytes(f); _file = null; _paper.Visibility = Visibility.Collapsed; Put(png); }
                catch (Exception ex) { Log.Error("signature", ex); }
            };
            _sources.Children.Add(b);
        }
        _remember.Margin = new Thickness(10, 0, 8, 6);
        _sources.Children.Add(_remember);
        if (any) _sources.Children.Add(UiKit.Btn(L.T("Forget them"), () => { Signatures.Forget(); Sources(); }));
    }

    void Draw(bool on)
    {
        _pad.Visibility = _drawing.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _sources.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
    }

    async Task Use()
    {
        if (_pad.Strokes.Count == 0) return;
        var strokes = _pad.Strokes.Select(s => (IReadOnlyList<(double, double)>)s.ToList()).ToList();
        var ink = _pad.Ink;
        var png = await Task.Run(() => Signatures.FromStrokes(strokes, InkPad.Pen, ink));
        _file = null;
        _paper.Visibility = Visibility.Collapsed;
        Draw(false);
        if (png != null) Put(png);
    }

    public async Task Pick(string file, bool? paper = null)
    {
        try
        {
            bool p = paper ?? await Task.Run(() => Signatures.Opaque(file));
            var png = await Task.Run(() => Signatures.Prepare(file, p));
            _file = null; // the toggle mustn't start this again
            _paper.IsChecked = p;
            _paper.Visibility = Visibility.Visible;
            _file = file;
            Put(png);
        }
        catch (Exception ex)
        {
            Log.Error("signature", ex);
            _hint.Text = Jobs.Friendly(ex);
            _hintBox.Visibility = Visibility.Visible;
        }
    }

    void Put(byte[] png)
    {
        bool first = _mark == null;
        _mark = png;
        _page.Mark = PdfEditors.Bitmap(png);
        _hintBox.Visibility = Visibility.Collapsed;
        var page = _page.ImageSize;
        double w = first ? Math.Min(page.Width * .28, page.Height * .3 * _page.Aspect) : _page.At.Width, h = w / _page.Aspect;
        // where a signature usually goes: lower right
        var at = first ? new Point(page.Width * .62, page.Height * .84 - h / 2) : _page.At.TopLeft;
        _page.At = new Rect(at.X, at.Y, w, h);
        _page.InvalidateVisual();
    }

    public override string Title => L.T("Sign");
    public override FrameworkElement Preview => _preview;
    public override FrameworkElement Controls => _controls;
    internal override Task Ready => _page.Shown;

    public override void Reset()
    {
        _mark = null;
        _file = null;
        _page.Mark = null;
        _paper.Visibility = Visibility.Collapsed;
        _pad.Clear();
        Draw(false);
        _hint.Text = Ask;
        _hintBox.Visibility = Visibility.Visible;
        _page.InvalidateVisual();
    }

    public override void OnKey(KeyEventArgs e)
    {
        if (e.Key == Key.PageDown) { _bar.Page++; e.Handled = true; }
        else if (e.Key == Key.PageUp) { _bar.Page--; e.Handled = true; }
        else if (_page.Mark != null && _page.IsKeyboardFocused && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            _page.Move(_page.At.TopLeft + new Vector(e.Key == Key.Left ? -2 : e.Key == Key.Right ? 2 : 0, e.Key == Key.Up ? -2 : e.Key == Key.Down ? 2 : 0));
            e.Handled = true;
        }
    }

    protected override async Task Apply()
    {
        if (_pad.Visibility == Visibility.Visible && _pad.Strokes.Count > 0) await Use();
        if (_mark == null) throw new IOException(L.En("Pick a picture or draw the signature first"));
        var (w, h) = _book.Pages[_bar.Page];
        await Signatures.Run(Job, _mark, _bar.Page + 1, new RectD(_page.At.X / w, _page.At.Y / h, _page.At.Width / w, _page.At.Height / h), _on, _book.Count);
        if (_remember.On) Signatures.Remember(_mark);
    }
}
