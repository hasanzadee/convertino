using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Convertino.Services;
using Convertino.Ui;
using ImageMagick;
using FontWeight = Avalonia.Media.FontWeight;

namespace Convertino.Editors;

// The Windows twins are in Convertino.Windows/Editors/PhotoEditors.cs: keep them alike.

/// <summary>What the photo windows share: a surface the editor paints on, a line of text that says how things stand.</summary>
abstract class PhotoEditor : Editor
{
    protected const int ViewSide = 1800;
    protected readonly string Src;
    /// <summary>The editor's own copy: work in the background may outlive the window.</summary>
    protected readonly MagickImage Img;
    protected readonly PhotoSurface Surface = new();
    protected readonly TextBlock Status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, MinHeight = 18 };
    protected readonly CancellationTokenSource Closing = new();

    protected PhotoEditor(string src, MagickImage img)
    {
        Src = src;
        Img = (MagickImage)img.Clone();
        Surface.ImageSize = new(Img.Width, Img.Height);
        Say("");
    }

    public override Control Preview => Surface;
    public override void Closed() => Closing.Cancel();

    protected static IBrush Accent => Draw.B(Skin.Current.AccentA);
    protected static IBrush Shade(byte a) => Draw.B(Color.FromArgb(a, 0, 0, 0));

    protected void Say(string text, bool warn = false)
    {
        Status.Text = text;
        Status.Foreground = warn ? Accent : Draw.B(Skin.Current.SubText);
        Status.FontWeight = warn ? FontWeight.SemiBold : FontWeight.Normal;
    }

    protected static Bitmap Bitmap(Pixels p)
    {
        using var i = p.ToImage();
        return Px.ToBitmap(i);
    }

    protected static Control Stack(params Control[] rows)
    {
        var s = new StackPanel { Spacing = 6 };
        s.Children.AddRange(rows);
        return s;
    }

    protected static Control Row(params Control[] items)
    {
        var w = new WrapPanel();
        foreach (var c in items)
        {
            c.Margin = new(c.Margin.Left, 0, c.Margin.Right, 4);
            w.Children.Add(c);
        }
        return w;
    }

    protected static Control Gap() => new Border { Width = 14 };

    /// <summary>Background work of a window that may be closed meanwhile: errors go to the status line, closing isn't one.</summary>
    protected async void Guard(Func<CancellationToken, Task> work)
    {
        try { await work(Closing.Token); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("photo editor", ex); Say(L.Saved(ex.Message), warn: true); }
    }

    protected static void Outside(DrawingContext dc, Rect all, Geometry inside) =>
        dc.DrawGeometry(Shade(150), null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(all), inside));

    protected static Geometry Path(IEnumerable<Point> points, bool closed)
    {
        var g = new StreamGeometry();
        using var c = g.Open();
        bool first = true;
        foreach (var p in points)
        {
            if (first) c.BeginFigure(p, closed);
            c.LineTo(first && !closed ? p + new Point(0.01, 0) : p); // a dot is a line too short to see, with round ends
            first = false;
        }
        c.EndFigure(closed);
        return g;
    }
}

/// <summary>An image surface whose drawing and pointer go to the editor, in image pixels.</summary>
sealed class PhotoSurface : ImageSurface
{
    public Action<DrawingContext, Rect>? Overlay;
    public Action<Point>? Down, Drag, Hover, RightClick;
    public Action? Up, Leave;
    public Action<bool>? Wheel;
    public double Zoom => ViewScale;
    bool _down;

    public PhotoSurface() => RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);

    static readonly Dictionary<StandardCursorType, Cursor> Cursors = [];
    public StandardCursorType Pointer { set => Cursor = Cursors.TryGetValue(value, out var c) ? c : Cursors[value] = new Cursor(value); }

    protected override void DrawOverlay(DrawingContext dc, Rect r) => Overlay?.Invoke(dc, r);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Focus();
        var p = ToImage(e.GetPosition(this));
        var k = e.GetCurrentPoint(this).Properties;
        if (k.IsRightButtonPressed) { RightClick?.Invoke(p); return; }
        if (!k.IsLeftButtonPressed) return;
        _down = true;
        e.Pointer.Capture(this);
        Down?.Invoke(p);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var p = ToImage(e.GetPosition(this));
        if (_down) Drag?.Invoke(p);
        Hover?.Invoke(p);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        End();
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) => End();
    void End() { if (_down) { _down = false; Up?.Invoke(); } }
    protected override void OnPointerExited(PointerEventArgs e) => Leave?.Invoke();
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e) { if (e.Delta.Y != 0) Wheel?.Invoke(e.Delta.Y > 0); }
}

// ======================================================================= erase

sealed class EraseEditor : PhotoEditor
{
    readonly EraseSession _s;
    readonly List<Point> _stroke = [];
    readonly Button _erase, _undo;
    readonly ToggleButton _before;
    readonly Slider _size;
    readonly Control _controls;
    Point? _at;
    bool _busy;

    public EraseEditor(string src, MagickImage img) : base(src, img)
    {
        _s = new(Img);
        Surface.Overlay = Draw;
        Surface.Down = p => { if (!_busy) { _stroke.Clear(); _stroke.Add(p); Surface.InvalidateVisual(); } };
        Surface.Drag = p => { if (_stroke.Count > 0) _stroke.Add(p); };
        Surface.Hover = p => { _at = p; Surface.InvalidateVisual(); };
        Surface.Leave = () => { _at = null; Surface.InvalidateVisual(); };
        Surface.Up = EndStroke;

        _size = Kit.Slider(0, 100, 40, _ => Surface.InvalidateVisual());
        Surface.Wheel = up => _size.Value += up ? 4 : -4;
        _erase = Kit.Btn(L.T("Erase"), () => Guard(_ => Fill()));
        _undo = Kit.Btn(L.T("Undo"), Undo);
        _before = Kit.Toggle(L.T("Before"), false, _ => Refresh());
        _controls = Stack(Row(Kit.Label(L.T("Brush")), _size, Gap(), _erase, _undo, _before), Status);
        Refresh();
    }

    public override void Opened() => Guard(EraseSession.WarmUp);

    /// <summary>In image pixels: from a hair to a fifth of the picture.</summary>
    double Radius => Math.Max(_s.W, _s.H) * (0.002 + 0.09 * _size.Value * _size.Value / 10000);

    void Draw(DrawingContext dc, Rect r)
    {
        using var clip = dc.PushClip(r);
        double w = Radius * 2 * Surface.Zoom;
        if (_stroke.Count > 0)
            dc.DrawGeometry(null, new Pen(Editors.Draw.B(Color.FromArgb(150, 0xe8, 0x43, 0x6b)), w, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), Path(_stroke.Select(Surface.ToView), closed: false));
        if (_at is { } at && !_busy)
        {
            var v = Surface.ToView(at);
            dc.DrawEllipse(null, new Pen(Shade(160), 3), v, w / 2, w / 2);
            dc.DrawEllipse(null, new Pen(Brushes.White, 1.3), v, w / 2, w / 2);
        }
    }

    void EndStroke()
    {
        if (_stroke.Count == 0) return;
        _s.BeginStroke();
        for (int i = 0; i < _stroke.Count; i++)
        {
            var (a, b) = (_stroke[Math.Max(0, i - 1)], _stroke[i]);
            _s.Stroke(a.X, a.Y, b.X, b.Y, Radius);
        }
        _stroke.Clear();
        _before.IsChecked = false;
        Refresh();
    }

    void Refresh()
    {
        var (b, w, h) = _s.View(ViewSide, _before.IsChecked == true);
        Surface.Image = Px.ToBitmap(b, w, h);
        Surface.InvalidateVisual();
        _erase.IsEnabled = _s.Painted && !_busy;
        _undo.IsEnabled = _s.CanUndo && !_busy;
        _before.IsEnabled = _s.Changed && !_busy;
        Say(_busy ? L.T("Erasing…") : _s.Painted ? L.T("Press Erase or Enter to fill it in") : _s.Changed ? L.T("Paint over anything else, or save")
            : L.T("Paint over what should disappear, a little past its edges and shadow"));
    }

    async Task Fill()
    {
        if (_busy || !_s.Painted) return;
        _busy = true;
        Refresh();
        try { await _s.Fill(Closing.Token); }
        finally { _busy = false; Refresh(); }
    }

    void Undo() { if (!_busy) { _s.Undo(); if (!_s.Changed) _before.IsChecked = false; Refresh(); } }

    public override string Title => L.T("Erase an object");
    public override Control Controls => _controls;
    public override void Reset() { if (!_busy) { _s.Reset(); _before.IsChecked = false; Refresh(); } }

    public override void OnKey(KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Guard(_ => Fill()); e.Handled = true; }
        else if (e.Key == Key.Z && Shortcut(e)) { Undo(); e.Handled = true; }
    }

    public override async Task<string?> Save()
    {
        if (_busy) return null;
        await Fill(); // painted but not erased yet: that's what they meant
        if (!_s.Changed) { Say(L.T("Nothing is erased yet: paint over something first"), warn: true); return null; }
        return await Task.Run(() => _s.Save(Src));
    }

    internal override void DevPrepare()
    {
        _s.BeginStroke();
        _s.Stroke(_s.W * .40, _s.H * .45, _s.W * .55, _s.H * .5, Radius);
        Refresh();
    }
}

// ======================================================================= faces

sealed class PickFacesEditor : PhotoEditor
{
    readonly Pixels _view;
    readonly double _k;
    readonly List<HideBox> _boxes = [];
    readonly Control _controls;
    readonly RadioButton _mosaic, _solid;
    List<HideBox>? _found;
    Point? _start;
    Rect _live;
    int _sel = -1;
    bool _showing;

    public PickFacesEditor(string src, MagickImage img) : base(src, img)
    {
        using (var small = EditOps.Downscaled(Img, ViewSide)) _view = Pixels.Of(small);
        _k = _view.W / (double)Img.Width;
        _mosaic = Kit.Chip(L.T("Mosaic"), "hs", true, () => Restyle(false));
        _solid = Kit.Chip(L.T("Solid"), "hs", false, () => Restyle(true));
        Surface.Overlay = Draw;
        Surface.Down = p => { _start = Clamp(p); _live = default; Select(At(p)); };
        Surface.Drag = p => { if (_start is { } s) { _live = Editors.Draw.Norm(s, Clamp(p)); Surface.InvalidateVisual(); } };
        Surface.Up = EndDrag;
        Surface.RightClick = p => Remove(At(p));
        _controls = Stack(Row(Kit.Label(L.T("Style")), _mosaic, _solid, Gap(), Kit.Btn(L.T("Remove"), () => Remove(_sel)),
            Kit.Btn(L.T("Remove all"), () => { _boxes.Clear(); _sel = -1; Refresh(); })), Status);
        Refresh();
    }

    bool _looking;

    public override void Opened() => Guard(async ct =>
    {
        Say(L.T("Looking for faces and plates…"));
        _looking = true;
        try { _found = await Hide.Find(Img, ct); } finally { _looking = false; }
        _boxes.InsertRange(0, _found);
        _sel = -1;
        Refresh();
    });

    int At(Point p) => _boxes.FindLastIndex(b => p.X >= b.Box.X && p.Y >= b.Box.Y && p.X <= b.Box.X + b.Box.Width && p.Y <= b.Box.Y + b.Box.Height);
    Point Clamp(Point p) => new(Math.Clamp(p.X, 0, Img.Width), Math.Clamp(p.Y, 0, Img.Height));

    void EndDrag()
    {
        if (_start != null && Math.Min(_live.Width, _live.Height) * Surface.Zoom > 5)
        {
            _boxes.Add(new(Editors.Draw.D(_live), _solid.IsChecked == true));
            _sel = _boxes.Count - 1;
            Refresh();
        }
        _start = null;
        _live = default;
        Surface.InvalidateVisual();
    }

    void Select(int i)
    {
        _sel = i;
        if (i >= 0)
        {
            _showing = true;
            (_boxes[i].Solid ? _solid : _mosaic).IsChecked = true;
            _showing = false;
        }
        Surface.InvalidateVisual();
    }

    void Restyle(bool solid)
    {
        if (_showing || _sel < 0) return;
        _boxes[_sel] = _boxes[_sel] with { Solid = solid };
        Refresh();
    }

    void Remove(int i)
    {
        if (i < 0 || i >= _boxes.Count) return;
        _boxes.RemoveAt(i);
        _sel = -1;
        Refresh();
    }

    string Counted => L.N(_boxes.Count, "{0} area", "{0} areas");

    void Refresh()
    {
        var p = _view.With((byte[])_view.Rgba.Clone(), _view.W, _view.H);
        Hide.Paint(p, _boxes.Select(b => b with { Box = new(b.Box.X * _k, b.Box.Y * _k, b.Box.Width * _k, b.Box.Height * _k) }));
        Surface.Image = Bitmap(p);
        Surface.InvalidateVisual();
        Say(_boxes.Count > 0 ? Counted + " · " + L.T("drag to add one, right-click removes")
            : _found is { Count: 0 } ? L.T("No faces or plates found: drag over what to hide") : L.T("Drag over what to hide"));
    }

    void Draw(DrawingContext dc, Rect r)
    {
        for (int i = 0; i < _boxes.Count; i++)
        {
            var v = Surface.ToView(Editors.Draw.R(_boxes[i].Box)).Intersect(r);
            if (v.Width <= 0 || v.Height <= 0) continue;
            dc.DrawRectangle(null, new Pen(Shade(130), i == _sel ? 4 : 2.5), v);
            dc.DrawRectangle(null, new Pen(i == _sel ? Accent : Brushes.White, i == _sel ? 2.4 : 1.2), v);
        }
        if (_live.Width > 0) dc.DrawRectangle(Editors.Draw.B(Color.FromArgb(70, 255, 255, 255)), new Pen(Brushes.White, 1.5, dashStyle: DashStyle.Dash), Surface.ToView(_live));
    }

    public override string Title => L.T("Blur faces and plates");
    public override Control Controls => _controls;
    public override string? Summary => Counted;
    public override void Reset() { _boxes.Clear(); if (_found != null) _boxes.AddRange(_found); _sel = -1; Refresh(); }
    public override void OnKey(KeyEventArgs e) { if (e.Key is Key.Delete or Key.Back) { Remove(_sel); e.Handled = true; } }

    public override async Task<string?> Save()
    {
        // half a result would look like all of it
        if (_looking) { Say(L.T("Looking for faces and plates…"), warn: true); return null; }
        if (_boxes.Count == 0) { Say(L.T("Nothing is marked: drag over what to hide"), warn: true); return null; }
        var boxes = _boxes.ToList();
        return await Task.Run(() => Hide.Save(Src, Img, boxes));
    }

    internal override void DevPrepare()
    {
        _boxes.Add(new(new(Img.Width * .1, Img.Height * .1, Img.Width * .15, Img.Height * .2), false));
        _boxes.Add(new(new(Img.Width * .5, Img.Height * .6, Img.Width * .2, Img.Height * .08), true));
        _sel = 1;
        Refresh();
    }
}

// ======================================================================= ID photo

sealed class IdPhotoEditor : PhotoEditor
{
    readonly Job? _job;
    readonly Control _controls;
    readonly RadioButton _asIs;
    IdFormat _format = IdPhoto.Formats[0];
    HeadLine? _head;
    RectD _crop, _start;
    Point _from;
    FixedCrop.Part _part;
    MagickImage? _cut;
    MagickColor? _back, _want;
    bool _sheet = true, _moved, _busy, _looked;

    public IdPhotoEditor(string src, MagickImage img, Job? job) : base(src, img)
    {
        _job = job;
        Surface.Overlay = Draw;
        Surface.Down = p => { _part = Hit(p); _from = p; _start = _crop; };
        Surface.Drag = p =>
        {
            if (_part == FixedCrop.Part.None) return;
            _moved = true;
            _crop = FixedCrop.Drag(_start, _part, p.X - _from.X, p.Y - _from.Y, Img.Width, Img.Height);
            Tell();
        };
        Surface.Up = () => _part = FixedCrop.Part.None;
        Surface.Hover = p =>
        {
            if (_part == FixedCrop.Part.None) Surface.Pointer = Hit(p) switch
            {
                FixedCrop.Part.Move => StandardCursorType.SizeAll,
                FixedCrop.Part.TopLeft => StandardCursorType.TopLeftCorner,
                FixedCrop.Part.BottomRight => StandardCursorType.BottomRightCorner,
                FixedCrop.Part.TopRight => StandardCursorType.TopRightCorner,
                FixedCrop.Part.BottomLeft => StandardCursorType.BottomLeftCorner,
                _ => StandardCursorType.Arrow,
            };
        };
        Surface.Wheel = up => { _moved = true; _crop = FixedCrop.Zoom(_crop, up ? 0.97 : 1 / 0.97, Img.Width, Img.Height); Tell(); };

        _asIs = Kit.Chip(L.T("As it is"), "idb", true, () => Background(null));
        var more = new List<Control>();
        if (Models.Offered("cutout"))
            more.AddRange([Kit.Label(L.T("Background")), _asIs, Kit.Chip(L.T("White"), "idb", false, () => Background(MagickColors.White)),
                Kit.Chip(L.T("Light grey"), "idb", false, () => Background(new MagickColor("#e6e6e6"))), Gap()]);
        more.Add(Kit.Toggle(L.T("Print sheet 10×15 cm"), true, v => _sheet = v));
        _controls = Stack(
            Row([.. IdPhoto.Formats.Select(f => Kit.Chip(L.T(f.Name), "idf", f == _format, () => { _format = f; Place(); }))]),
            Row([.. more]), Status);
        Show();
        Place();
    }

    public override void Opened() => Guard(async ct =>
    {
        try { _head = await IdPhoto.FindHead(Img, ct); }
        finally { _looked = true; }
        if (_moved) Tell(); else Place();
    });

    FixedCrop.Part Hit(Point p) => FixedCrop.Hit(_crop, p.X, p.Y, 16 / Surface.Zoom);

    void Place() { _moved = false; _crop = IdPhoto.Propose(_format, _head, Img.Width, Img.Height); Tell(); }

    void Tell()
    {
        Surface.InvalidateVisual();
        if (_busy) return;
        if (_head == null && !_looked && Finder.FacesReady) { Say(L.T("Looking for the face…")); return; }
        var (text, ok) = IdPhoto.Check(_format, _head, _crop);
        Say(text, warn: !ok);
    }

    void Show()
    {
        using var small = EditOps.Downscaled(_back != null ? _cut! : Img, ViewSide);
        if (_back != null) { small.BackgroundColor = _back; small.Alpha(AlphaAction.Remove); }
        Surface.Image = Px.ToBitmap(small);
        Surface.InvalidateVisual();
    }

    void Background(MagickColor? c)
    {
        _want = c;
        if (!_busy) Guard(async ct =>
        {
            if (_want != null && _cut == null)
            {
                _busy = true;
                bool loading = true;
                try
                {
                    if (_job != null) await IdPhoto.RequireCutout(_job, ct, s => { if (loading) Say(s); });
                    loading = false;
                    Say(L.T("Cutting out the background…"));
                    _cut = await Cutout.Remove(Img, ct);
                }
                catch
                {
                    _want = null;
                    _busy = false;
                    _asIs.IsChecked = true;
                    Tell();
                    throw;
                }
                finally { _busy = false; }
            }
            _back = _want; // another one may have been picked while this ran
            Show();
            Tell();
        });
    }

    void Draw(DrawingContext dc, Rect r)
    {
        var v = Surface.ToView(Editors.Draw.R(_crop));
        Outside(dc, r, new RectangleGeometry(v));
        if (_head != null)
            foreach (double y in new[] { _head.Crown, _head.Chin })
            {
                double vy = Surface.ToView(new Point(0, y)).Y;
                if (vy < v.Top || vy > v.Bottom) continue;
                dc.DrawLine(new Pen(Shade(110), 3), new(v.Left, vy), new(v.Right, vy));
                dc.DrawLine(new Pen(Brushes.White, 1.3, dashStyle: new DashStyle([5, 4], 0)), new(v.Left, vy), new(v.Right, vy));
            }
        dc.DrawRectangle(null, new Pen(Brushes.White, 1.6), v);
        foreach (var p in new[] { v.TopLeft, v.TopRight, v.BottomLeft, v.BottomRight }) dc.DrawEllipse(Brushes.White, new Pen(Shade(120), 1), p, 6, 6);
    }

    public override string Title => L.T("ID photo");
    public override Control Controls => _controls;
    public override string? Summary => L.T("ID photo") + " · " + L.T(_format.Name);
    public override void Reset() => Place();

    public override async Task<string?> Save()
    {
        if (_busy) return null;
        var (from, format, crop, back, sheet) = (_back != null ? _cut! : Img, _format, _crop, _back, _sheet);
        var made = await Task.Run(() => IdPhoto.Save(Src, from, format, crop, back, sheet));
        Extra.AddRange(made.Skip(1));
        return made[0];
    }

    internal override async Task DevPrepareAsync()
    {
        _head = await IdPhoto.FindHead(Img);
        _looked = true;
        Place();
    }

    internal override void DevVariant() => Background(MagickColors.White);
}

// ======================================================================= document

sealed class ScanEditor : PhotoEditor
{
    readonly Pixels _view;
    readonly double _k;
    readonly Bitmap _photo;
    readonly Control _controls;
    readonly ToggleButton _result;
    Scan.Pt[] _c, _first;
    ScanLook _look = ScanLook.Clean;
    bool _pdf, _moved, _found;
    int _drag = -1, _turn;

    public ScanEditor(string src, MagickImage img) : base(src, img)
    {
        using (var small = EditOps.Downscaled(Img, ViewSide)) _view = Pixels.Of(small);
        _k = _view.W / (double)Img.Width;
        _photo = Bitmap(_view);
        _first = Scan.Default(Img.Width, Img.Height);
        _c = [.. _first];
        _result = Kit.Toggle(L.T("Preview"), false, _ => Show());
        Surface.Overlay = Draw;
        Surface.Down = p => { if (Surface.Image == _photo && (_drag = Near(p)) >= 0) Move(p); };
        Surface.Drag = p => { if (_drag >= 0) Move(p); };
        Surface.Up = () => { _drag = -1; Surface.InvalidateVisual(); };
        Surface.Hover = p => Surface.Pointer = Surface.Image == _photo && Near(p) >= 0 ? StandardCursorType.SizeAll : StandardCursorType.Arrow;
        _controls = Stack(Row(
            Kit.Label(L.T("Look")),
            Kit.Chip(L.T("Even light"), "sl", true, () => Pick(ScanLook.Clean)),
            Kit.Chip(L.T("Black and white"), "sl", false, () => Pick(ScanLook.Bw)),
            Kit.Chip(L.T("As it is"), "sl", false, () => Pick(ScanLook.Photo)),
            Gap(), Kit.Label(L.T("Save as")),
            Kit.Chip(L.T("Picture"), "sf", true, () => _pdf = false),
            Kit.Chip("PDF", "sf", false, () => _pdf = true),
            Gap(), _result), Status);
        Show();
        Say(L.T("Looking for the page…"));
    }

    public override void Opened() => Guard(async ct =>
    {
        var p = await Task.Run(() => Scan.Find(Img, ct), ct);
        if (p != null) { _first = p.Corners; _found = true; if (!_moved) _c = [.. p.Corners]; }
        Tell();
        Show();
    });

    void Tell()
    {
        if (!Scan.Valid(_c)) Say(L.T("The corners don't make a page: drag them to the page's corners"), warn: true);
        else if (_found || _moved) Say(L.T("Drag the corners if they're off"));
        else Say(L.T("No page found: drag the corners to the page's corners"), warn: true);
    }

    void Pick(ScanLook l) { _look = l; if (_result.IsChecked == true) Show(); else _result.IsChecked = true; }

    int Near(Point p)
    {
        int best = -1;
        double d = 26 / Surface.Zoom;
        for (int i = 0; i < 4; i++)
        {
            double e = Math.Sqrt(Math.Pow(_c[i].X - p.X, 2) + Math.Pow(_c[i].Y - p.Y, 2));
            if (e < d) { d = e; best = i; }
        }
        return best;
    }

    void Move(Point p)
    {
        _moved = true;
        _c[_drag] = new(Math.Clamp(p.X, 0, Img.Width), Math.Clamp(p.Y, 0, Img.Height));
        Tell();
        Surface.InvalidateVisual();
    }

    /// <summary>The photo with its corners, or what will be saved.</summary>
    void Show() => Guard(async ct =>
    {
        int mine = ++_turn;
        var shown = _photo;
        var size = new Size(Img.Width, Img.Height);
        if (_result.IsChecked == true && Scan.Valid(_c))
        {
            var q = _c.Select(p => new Scan.Pt(p.X * _k, p.Y * _k)).ToArray();
            var look = _look;
            shown = await Task.Run(() => Bitmap(Scan.Straighten(_view, q, look, ct)), ct);
            if (mine != _turn) return;
            size = new(shown.PixelSize.Width, shown.PixelSize.Height);
        }
        Surface.Image = shown;
        Surface.ImageSize = size;
        Surface.InvalidateVisual();
    });

    void Draw(DrawingContext dc, Rect r)
    {
        if (Surface.Image != _photo) return;
        var v = _c.Select(p => Surface.ToView(new Point(p.X, p.Y))).ToArray();
        var g = Path(v, closed: true);
        Outside(dc, r, g);
        dc.DrawGeometry(null, new Pen(Shade(120), 4, lineJoin: PenLineJoin.Round), g);
        dc.DrawGeometry(null, new Pen(Accent, 2, lineJoin: PenLineJoin.Round), g);
        for (int i = 0; i < 4; i++) dc.DrawEllipse(i == _drag ? null : Brushes.White, new Pen(Accent, 2.5), v[i], 8, 8);
        if (_drag < 0) return;

        // a magnifier in the far corner: the pointer sits on what matters
        const double rad = 62, zoom = 3;
        var at = v[_drag];
        var mid = new Point(at.X < r.Left + r.Width / 2 ? r.Right - rad - 10 : r.Left + rad + 10, at.Y < r.Top + r.Height / 2 ? r.Bottom - rad - 10 : r.Top + rad + 10);
        var lens = new EllipseGeometry(new Rect(mid.X - rad, mid.Y - rad, rad * 2, rad * 2));
        dc.DrawGeometry(Brushes.Black, null, lens);
        using (dc.PushGeometryClip(lens))
        {
            dc.DrawImage(_photo, new Rect(mid.X - (at.X - r.X) * zoom, mid.Y - (at.Y - r.Y) * zoom, r.Width * zoom, r.Height * zoom));
            dc.DrawLine(new Pen(Accent, 1.3), new(mid.X - rad, mid.Y), new(mid.X + rad, mid.Y));
            dc.DrawLine(new Pen(Accent, 1.3), new(mid.X, mid.Y - rad), new(mid.X, mid.Y + rad));
        }
        dc.DrawGeometry(null, new Pen(Brushes.White, 2), lens);
    }

    public override string Title => L.T("Straighten a page");
    public override Control Controls => _controls;
    public override void Reset() { _c = [.. _first]; _moved = false; _result.IsChecked = false; Tell(); Show(); }

    public override async Task<string?> Save()
    {
        if (!Scan.Valid(_c)) { Tell(); return null; }
        var (c, look, pdf) = (_c.ToArray(), _look, _pdf);
        return await Task.Run(() => Scan.Save(Src, Img, c, look, pdf, Closing.Token));
    }

    internal override void DevPrepare()
    {
        if (Scan.Find(Img) is { } p) { _c = [.. p.Corners]; _found = true; }
        _drag = 1; // with the magnifier
        Tell();
    }

    internal override void DevVariant() { _drag = -1; _result.IsChecked = true; }
}
