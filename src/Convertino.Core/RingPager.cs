namespace Convertino;

/// <summary>
/// Which ring of the flower is showing and how the user moves between them, shared by the three overlays:
/// <list type="bullet">
/// <item>the trigger key again: flips forward when the key is released, so a trigger + Tab chord (Shift + Tab) isn't also a flip;</item>
/// <item>Tab / Shift + Tab: next / previous;</item>
/// <item>the mouse wheel: down = next, up = previous, one flip per burst of wheel events (a touchpad swipe or a
/// spun wheel sends dozens of them; the next flip needs a short pause in between);</item>
/// <item>letters and digits: only the petals of that name, from all rings (<see cref="PetalSearch"/>); Backspace takes one back.</item>
/// </list>
/// The rings wrap around: Convert → Tools → More tools → More formats → Convert.
/// </summary>
public sealed class RingPager
{
    /// <summary>Wheel events closer together than this belong to the same burst.</summary>
    public const int WheelGapMs = 220;
    /// <summary>The same Tab press can arrive twice (a global watcher and the window itself); also swallows key repeat.</summary>
    public const int TabGapMs = 140;

    IReadOnlyList<Ring> _rings = [], _all = [];
    string _latin = "", _local = "";
    int _home;
    bool _triggerPending;
    long _wheelAt = -WheelGapMs, _tabAt = -TabGapMs;

    public int Page { get; private set; }
    public int Count => _rings.Count;
    public IReadOnlyList<PetalAction> Current => _rings.Count == 0 ? [] : _rings[Page].Petals;
    public string Name => _rings.Count == 0 ? "" : _rings[Page].Name;
    /// <summary>The English name, for the log.</summary>
    public string Key => _rings.Count == 0 ? "" : _rings[Page].Key;

    public void Reset(Pages pages) { _rings = _all = pages.Rings; Page = 0; _triggerPending = false; _latin = _local = ""; }

    public void Clear() { _rings = _all = []; Page = 0; _triggerPending = false; _latin = _local = ""; }

    /// <summary>What was typed so far, as the hub shows it: in the layout's letters if they find something, else in Latin ones.</summary>
    public string Query { get; private set; } = "";
    public bool Searching => _latin.Length > 0;
    /// <summary>Petals on all rings together.</summary>
    public int Found => _rings.Sum(r => r.Petals.Count);

    /// <summary>A letter or digit key: <paramref name="latin"/> as on a US keyboard, <paramref name="local"/> as the user's layout has it. False when no petal would be left (the key is let go).</summary>
    public bool Type(char latin, char local)
    {
        _triggerPending = false; // Shift + letter: a capital, not a flip
        if (_all.Count == 0 || _latin.Length >= PetalSearch.MaxLength) return false;
        return Narrow(_latin + char.ToLowerInvariant(latin), _local + char.ToLowerInvariant(local));
    }

    /// <summary>Backspace: one letter less; the last one brings back the ring the search started from.</summary>
    public bool Erase()
    {
        if (_latin.Length == 0) return false;
        return Narrow(_latin[..^1], _local[..^1]);
    }

    bool Narrow(string latin, string local)
    {
        if (latin.Length == 0)
        {
            (_latin, _local, Query, _rings, Page) = ("", "", "", _all, Math.Min(_home, Math.Max(0, _all.Count - 1)));
            return true;
        }
        var petals = _all.SelectMany(r => r.Petals).ToList();
        var found = PetalSearch.Find(petals, latin, local);
        if (found.Count == 0) return false;
        if (_latin.Length == 0) _home = Page;
        (_latin, _local) = (latin, local);
        Query = PetalSearch.Find(petals, "", local).Count > 0 ? local : latin;
        // rings of the usual size, all under the text typed
        _rings = [.. new Pages(found, [], "", "").Rings.Select(r => r with { Name = Query, Key = "Search" })];
        Page = 0;
        return true;
    }

    /// <summary>Move by <paramref name="dir"/> (+1 next, −1 previous), wrapping. False when there's nothing to flip to.</summary>
    public bool Step(int dir)
    {
        if (dir == 0 || _rings.Count < 2) return false;
        Page = ((Page + dir) % _rings.Count + _rings.Count) % _rings.Count;
        return true;
    }

    // ---- input → direction to step (0 = nothing) ----

    /// <summary>The trigger key went down while the flower was open: flip once it comes back up.</summary>
    public void TriggerDown() => _triggerPending = true;

    public int TriggerUp()
    {
        bool flip = _triggerPending;
        _triggerPending = false;
        return flip ? +1 : 0;
    }

    public int Tab(bool back)
    {
        _triggerPending = false; // Shift + Tab: the Shift was part of the chord
        long now = Environment.TickCount64;
        bool dup = now - _tabAt < TabGapMs;
        _tabAt = now;
        return dup ? 0 : back ? -1 : +1;
    }

    /// <summary><paramref name="delta"/> &gt; 0 means the wheel turned down (towards the user).</summary>
    public int Wheel(double delta)
    {
        if (delta == 0) return 0;
        _triggerPending = false; // trigger held while turning the wheel: one flip, not two
        long now = Environment.TickCount64;
        bool burst = now - _wheelAt < WheelGapMs;
        _wheelAt = now;
        return burst ? 0 : delta > 0 ? +1 : -1;
    }
}
