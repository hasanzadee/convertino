namespace Convertino.Services;

/// <summary>
/// The table the pages lie on: where each one is, what the mouse does, how far it is scrolled. Coordinates are those of the
/// control, whatever toolkit draws it; both windows only paint what this says.
/// </summary>
public sealed class PageBoard(PageDeck deck)
{
    public PageDeck Deck => deck;
    public const double Pad = 14, Under = 40, Smallest = 70, Largest = 320;
    double _size = 150, _width = 400, _height = 300, _scroll;

    /// <summary>The square each page is fitted into.</summary>
    public double Size { get => _size; set { double at = Scroll / Math.Max(1, Total); _size = Math.Clamp(value, Smallest, Largest); Scroll = at * Total; } }
    public double Width => _width;
    public double Height => _height;
    public void Resize(double w, double h) { (_width, _height) = (Math.Max(1, w), Math.Max(1, h)); Scroll = _scroll; }
    public double CellW => _size + Pad * 2;
    public double CellH => _size + Pad + Under;
    public int Columns => Math.Max(1, (int)((_width - Pad) / CellW));
    public int Rows => Math.Max(1, (int)(_height / CellH));
    double Left => Math.Max(0, (_width - Math.Min(Columns, Math.Max(1, deck.Items.Count)) * CellW) / 2);
    public double Total => (deck.Items.Count + Columns - 1) / Columns * CellH + Pad;
    public double MaxScroll => Math.Max(0, Total - _height);
    public double Scroll { get => _scroll; set => _scroll = Math.Clamp(double.IsFinite(value) ? value : 0, 0, MaxScroll); }

    public RectD Cell(int i) => new(Left + i % Columns * CellW, Pad / 2 + i / Columns * CellH - _scroll, CellW, CellH);

    /// <summary>The page itself, as it is shown (turned).</summary>
    public RectD Paper(int i)
    {
        var c = Cell(i);
        var p = deck.Items[i];
        double k = _size / Math.Max(1, Math.Max(p.ViewW, p.ViewH)), w = Math.Max(4, p.ViewW * k), h = Math.Max(4, p.ViewH * k);
        return new(c.X + (c.Width - w) / 2, c.Y + Pad + (_size - h) / 2, w, h);
    }

    /// <summary>The pages that can be seen now, from–to (not included).</summary>
    public (int From, int To) Visible()
    {
        int from = Math.Max(0, (int)((_scroll - Pad) / CellH)) * Columns;
        return (Math.Min(from, deck.Items.Count), Math.Min(deck.Items.Count, ((int)((_scroll + _height) / CellH) + 1) * Columns));
    }

    public int Hit(double x, double y)
    {
        double cx = x - Left, cy = y + _scroll - Pad / 2;
        if (cx < 0 || cy < 0 || cx >= Columns * CellW) return -1;
        int i = (int)(cy / CellH) * Columns + (int)(cx / CellW);
        if (i >= deck.Items.Count) return -1;
        var c = Cell(i);
        return x > c.X + Pad * .6 && x < c.X + c.Width - Pad * .6 && y > c.Y + Pad * .5 && y < c.Y + c.Height - 2 ? i : -1;
    }

    /// <summary>The gap between two pages nearest to a point: 0 is before the first.</summary>
    public int GapAt(double x, double y)
    {
        int row = Math.Max(0, (int)((y + _scroll - Pad / 2) / CellH)), col = (int)Math.Clamp(Math.Round((x - Left) / CellW), 0, Columns);
        return Math.Clamp(row * Columns + col, 0, deck.Items.Count);
    }

    /// <summary>Where the line goes that shows it: at the end of a row when the mouse is there, not at the start of the next.</summary>
    public RectD GapLine(int gap)
    {
        if (deck.Items.Count == 0) return new(_width / 2, Pad, 3, Math.Max(10, _height - 2 * Pad));
        bool end = gap == deck.Items.Count || gap % Columns == 0 && gap > 0 && _x > Left + CellW * Columns * .5;
        var c = Cell(end ? gap - 1 : gap);
        return new((end ? c.X + c.Width : c.X) - 1.5, c.Y + Pad * .6, 3, c.Height - Pad);
    }

    /// <summary>Scrolls so that the page the keyboard is on can be seen.</summary>
    public void Reveal()
    {
        if (deck.Items.Count == 0) return;
        double top = Pad / 2 + deck.Caret / Columns * CellH;
        if (top < _scroll) Scroll = top - Pad / 2; else if (top + CellH > _scroll + _height) Scroll = top + CellH - _height + Pad / 2;
    }

    // ---------- mouse ----------

    int _pressed = -1;
    bool _down, _keep;
    double _fromX, _fromY, _x, _y;
    /// <summary>The pages are being carried to this gap; -1: they aren't.</summary>
    public int Gap { get; private set; } = -1;
    /// <summary>The rubber band, in coordinates of the control.</summary>
    public RectD? Band { get; private set; }
    public bool Busy => _down;
    public double X => _x;
    public double Y => _y;

    public void Down(double x, double y, bool add, bool range)
    {
        (_down, _fromX, _fromY, _x, _y) = (true, x, y + _scroll, x, y);
        _pressed = Hit(x, y);
        // pressing on one of several selected pages may be the start of carrying them all
        _keep = _pressed >= 0 && !add && !range && deck.Selected.Contains(deck.Items[_pressed].Id);
        if (_pressed >= 0) { if (!_keep) deck.Click(_pressed, add, range); }
        else if (!add && !range) deck.Clear();
    }

    /// <returns>Something looks different now.</returns>
    public bool Move(double x, double y)
    {
        (_x, _y) = (x, y);
        if (!_down) return false;
        bool far = Math.Abs(x - _fromX) + Math.Abs(y + _scroll - _fromY) > 6;
        if (_pressed >= 0)
        {
            if (Gap < 0 && (!far || !deck.Selected.Contains(deck.Items[_pressed].Id))) return false;
            Gap = GapAt(x, y);
            return true;
        }
        if (Band == null && !far) return false;
        double top = _fromY - _scroll;
        var b = new RectD(Math.Min(x, _fromX), Math.Min(y, top), Math.Abs(x - _fromX), Math.Abs(y - top));
        Band = b;
        var (from, to) = (0, deck.Items.Count);
        deck.Select(Enumerable.Range(from, to).Where(i => Paper(i) is var p && p.X < b.X + b.Width && p.X + p.Width > b.X && p.Y < b.Y + b.Height && p.Y + p.Height > b.Y), false);
        return true;
    }

    public void Up()
    {
        if (!_down) return;
        int gap = Gap, pressed = _pressed;
        bool band = Band != null;
        Cancel();
        if (gap >= 0) deck.MoveTo(gap);
        else if (_keep && !band && pressed < deck.Items.Count) deck.Click(pressed, false, false);
    }

    /// <returns>There was something to let go of.</returns>
    public bool Cancel()
    {
        bool was = Gap >= 0 || Band != null;
        (_down, _pressed, Gap, Band) = (false, -1, -1, null);
        return was;
    }

    /// <summary>Files are being dragged over it from outside; null: they left.</summary>
    public void Over(double x, double y, bool on) { (_x, _y) = (x, y); Gap = on ? GapAt(x, y) : -1; }

    /// <summary>To be called a few dozen times a second while something is carried: near an edge the table moves by itself.</summary>
    /// <returns>It moved.</returns>
    public bool Tick()
    {
        if (Gap < 0 && Band == null) return false;
        double edge = Math.Min(50, _height / 5), by = _y < edge ? -(edge - _y) / 3 : _y > _height - edge ? (_y - _height + edge) / 3 : 0, was = _scroll;
        if (by == 0) return false;
        Scroll += Math.Clamp(by, -30, 30);
        if (_scroll == was) return false;
        if (_down) Move(_x, _y); else Gap = GapAt(_x, _y);
        return true;
    }

    // ---------- words ----------

    /// <summary>What stands under the place number: where the page comes from.</summary>
    public string From(int i)
    {
        var p = deck.Items[i];
        if (p.Blank) return L.T("Blank page");
        if (p.Picture != null) return Path.GetFileName(p.Picture);
        var label = deck.Sources[p.Source].Pages[p.Page].Label;
        return deck.Sources.Count > 1 ? $"{label} · {deck.Sources[p.Source].Name}" : label == (i + 1).ToString() ? "" : L.T("was {0}", label);
    }

    public string Count => L.N(deck.Items.Count, "{0} page", "{0} pages") + (deck.Selected.Count > 0 ? " · " + L.N(deck.Selected.Count, "{0} selected", "{0} selected") : "");

    /// <summary>One colour per file, so it can be seen which page comes from where.</summary>
    public static string Colour(int source) => source < 0 ? "#8A8A8A" : Colours[source % Colours.Length];
    static readonly string[] Colours = ["#3B82F6", "#F59E0B", "#10B981", "#EC4899", "#8B5CF6", "#EF4444", "#14B8A6", "#A16207"];
}

/// <summary>
/// Small pictures of the pages, made only for those that can be seen (a file with a thousand pages opens at once), a few at a
/// time, the last ones kept.
/// </summary>
/// <param name="decode">PNG → what the toolkit draws; called off the UI thread.</param>
/// <param name="arrived">Called on whatever thread it was made on.</param>
public sealed class PageThumbs<T>(PageDeck deck, Func<byte[], T> decode, Action arrived) : IDisposable where T : class
{
    public const int Pixels = 360, Kept = 160;
    static readonly int Hands = Math.Clamp(Environment.ProcessorCount / 2, 1, 3);
    readonly Lock _lock = new();
    readonly Dictionary<(string, int), (T? Pic, long Used)> _have = [];
    readonly CancellationTokenSource _stop = new();
    List<PageItem> _want = [];
    readonly HashSet<(string, int)> _busy = [];
    long _clock;

    static (string, int) Key(PageDeck d, PageItem p) => p.Picture != null ? (p.Picture, -1) : (d.Sources[p.Source].Path, p.Page);

    /// <summary>The picture if it is there; null while it is being made (or for good when that didn't work).</summary>
    public T? Get(PageItem p)
    {
        if (p.Blank) return null;
        lock (_lock)
        {
            var k = Key(deck, p);
            if (!_have.TryGetValue(k, out var v)) return null;
            _have[k] = (v.Pic, ++_clock);
            return v.Pic;
        }
    }

    public bool Failed(PageItem p) { if (p.Blank) return false; lock (_lock) return _have.TryGetValue(Key(deck, p), out var v) && v.Pic == null; }

    /// <summary>What can be seen now, the most important first. Forgets what was asked for before and hasn't been started.</summary>
    public void Want(IEnumerable<PageItem> pages)
    {
        lock (_lock)
        {
            _want = [.. pages.Where(p => !p.Blank && !_have.ContainsKey(Key(deck, p)) && !_busy.Contains(Key(deck, p)))];
            while (_busy.Count < Hands && Next() is { } p) _ = Task.Run(() => Work(p));
        }
    }

    /// <summary>Takes one off the list; under the lock.</summary>
    PageItem? Next()
    {
        while (_want.Count > 0 && !_stop.IsCancellationRequested)
        {
            var p = _want[0];
            _want.RemoveAt(0);
            if (!_have.ContainsKey(Key(deck, p)) && _busy.Add(Key(deck, p))) return p;
        }
        return null;
    }

    async Task Work(PageItem? p)
    {
        while (p != null)
        {
            T? pic = null;
            try { pic = decode(await Png(p, Pixels, _stop.Token)); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Error("page picture", ex); }
            lock (_lock)
            {
                var k = Key(deck, p);
                _busy.Remove(k);
                if (_stop.IsCancellationRequested) return;
                _have[k] = (pic, ++_clock);
                if (_have.Count > Kept) foreach (var old in _have.OrderBy(h => h.Value.Used).Take(_have.Count - Kept).Select(h => h.Key).ToList()) _have.Remove(old);
                p = Next();
            }
            arrived();
        }
    }

    /// <summary>One page (without the turn it gets here), for the large view.</summary>
    public Task<byte[]> Png(PageItem p, int pixels, CancellationToken ct) =>
        p.Picture == null ? deck.Sources[p.Source].Render(p.Page, pixels, ct) : Task.Run(() =>
        {
            using var img = Images.Load(p.Picture);
            if (Math.Max(img.Width, img.Height) > pixels) img.Thumbnail((uint)pixels, (uint)pixels);
            return img.ToByteArray(ImageMagick.MagickFormat.Png);
        }, ct);

    public void Dispose() { _stop.Cancel(); lock (_lock) _want = []; }
}
