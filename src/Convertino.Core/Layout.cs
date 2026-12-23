using Convertino.Services;

namespace Convertino;

/// <summary>The user's own arrangement of the petals of one kind of file. Ids it doesn't know (a petal from a later version) stay where the app puts them.</summary>
public sealed class PetalLayout
{
    /// <summary>Petal ids in the order wanted; each ring is ordered by it.</summary>
    public List<string> Order { get; set; } = [];
    public List<string> Hidden { get; set; } = [];
    /// <summary>These open first: they lead the first ring, whichever ring they come from.</summary>
    public List<string> Favourites { get; set; } = [];

    [System.Text.Json.Serialization.JsonIgnore] public bool IsEmpty => Order.Count == 0 && Hidden.Count == 0 && Favourites.Count == 0;
}

/// <summary>"Own petals": order, hide and favour petals per kind of file. Kept in the settings, applied when the flower opens.</summary>
public static class Layouts
{
    /// <summary>The settings key for these files: their kind, or "mixed".</summary>
    public static string KeyOf(IReadOnlyList<string> files)
    {
        var kinds = files.Select(Kinds.Of).Distinct().Take(2).ToList();
        return kinds.Count == 1 ? KeyOf(kinds[0]) : "mixed";
    }

    public static string KeyOf(Kind k) => k.ToString().ToLowerInvariant();

    static PetalLayout? Find(string key) => Settings.Current.Petals is { } all && all.TryGetValue(key, out var l) && l != null ? l : null;

    public static Pages Apply(IReadOnlyList<string> files, Pages p) => Settings.Current.Petals is { Count: > 0 } && Find(KeyOf(files)) is { } l ? Apply(p, l) : p;

    public static Pages Apply(Pages p, PetalLayout l)
    {
        if (l.IsEmpty) return p;
        var (order, hidden, favourites) = (l.Order ?? [], (l.Hidden ?? []).ToHashSet(), l.Favourites ?? []);
        // hand-edited or out of date: a flower with nothing on it would look broken, so then nothing is hidden
        if (All(p).All(a => hidden.Contains(a.Id))) hidden.Clear();
        List<PetalAction> Ring(List<PetalAction> ring) => Ordered(ring.Where(a => !hidden.Contains(a.Id)).ToList(), order);
        var rings = new[] { p.Convert, p.Recipes, p.Plugins, p.Tools, p.More, p.MoreFormats }.Select(Ring).ToArray();
        var first = favourites.Distinct().Select(id => rings.SelectMany(r => r).FirstOrDefault(a => a.Id == id)).OfType<PetalAction>().ToList();
        if (first.Count > 0) foreach (var r in rings) r.RemoveAll(first.Contains);
        return p with { Convert = [.. first, .. rings[0]], Recipes = rings[1], Plugins = rings[2], Tools = rings[3], More = rings[4], MoreFormats = rings[5] };
    }

    public static IEnumerable<PetalAction> All(Pages p) => [.. p.Convert, .. p.Recipes, .. p.Plugins, .. p.Tools, .. p.More, .. p.MoreFormats];

    /// <summary>The listed ones take the places they hold together, in the listed order; the others don't move.</summary>
    static List<PetalAction> Ordered(List<PetalAction> ring, List<string> order)
    {
        if (order.Count == 0) return ring;
        var listed = new Queue<PetalAction>(ring.Where(a => order.Contains(a.Id)).OrderBy(a => order.IndexOf(a.Id)));
        return [.. ring.Select(a => order.Contains(a.Id) ? listed.Dequeue() : a)];
    }

    // ---------- editing (panel and command line) ----------

    /// <summary>One petal in the editor's list.</summary>
    public sealed record Item(PetalAction Petal, string Ring, bool Hidden, bool Favourite);

    /// <summary>
    /// Every petal a kind can get, favourites first, then ring by ring in the user's order, hidden ones in their place.
    /// Made from stand-in files, one and several, so "Merge" is there too.
    /// </summary>
    public static List<Item> Items(Kind kind)
    {
        var l = Find(KeyOf(kind)) ?? new();
        var seen = new HashSet<string>();
        var rings = new (string Name, List<PetalAction> Petals)[] { ("Convert", []), ("Recipes", []), ("Plugins", []), ("Tools", []), ("More tools", []), ("More formats", []) };
        foreach (var files in Stand(kind))
        {
            var p = Catalog.Full(files);
            var lists = new[] { p.Convert, p.Recipes, p.Plugins, p.Tools, p.More, p.MoreFormats };
            for (int i = 0; i < rings.Length; i++)
                foreach (var a in lists[i]) if (seen.Add(a.Id)) rings[i].Petals.Add(a);
        }
        var all = rings.SelectMany(r => Ordered(r.Petals, l.Order).Select(a => new Item(a, r.Name, l.Hidden.Contains(a.Id), l.Favourites.Contains(a.Id)))).ToList();
        return [.. l.Favourites.Distinct().Select(id => all.FirstOrDefault(i => i.Petal.Id == id)).OfType<Item>(), .. all.Where(i => !i.Favourite)];
    }

    /// <summary>Stand-ins for a kind, and for text also a real little file: the line-ending and QR petals look inside.</summary>
    static List<IReadOnlyList<string>> Stand(Kind kind)
    {
        var list = Convertino.Recipes.Stand(kind).ToList();
        if (kind is Kind.Text or Kind.Markdown or Kind.Data or Kind.Excel or Kind.Web or Kind.Subtitles)
            foreach (var type in list.Where(f => f.Count == 1).Select(f => Kinds.Ext(f[0])).Where(e => e != "xlsx").ToList())
                try
                {
                    var file = Path.Combine(Directory.CreateDirectory(Path.Combine(Paths.Temp, "petals")).FullName, "sample." + type);
                    if (!File.Exists(file)) File.WriteAllText(file, "a\r\nb\n");
                    list.Add([file]);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("petal samples", ex); }
        return list;
    }

    /// <summary>Kinds the editor offers.</summary>
    public static List<(Kind Kind, string Name)> EditorKinds() => Convertino.Recipes.SampleKinds();

    public static bool Changed(Kind kind) => Find(KeyOf(kind)) is { IsEmpty: false };

    static void Edit(Kind kind, Action<PetalLayout> change)
    {
        // a new dictionary each time: the flower may be reading the old one
        var all = new Dictionary<string, PetalLayout>(Settings.Current.Petals ?? []);
        var was = Find(KeyOf(kind)) ?? new();
        var l = new PetalLayout { Order = [.. was.Order], Hidden = [.. was.Hidden], Favourites = [.. was.Favourites] };
        change(l);
        if (l.IsEmpty) all.Remove(KeyOf(kind)); else all[KeyOf(kind)] = l;
        Settings.Current.Petals = all;
        Settings.Current.Save();
    }

    /// <summary>Hide or show a petal. False (and nothing changes) when it's the last one showing.</summary>
    public static bool SetHidden(Kind kind, string id, bool hide)
    {
        // each stand-in on its own: a petal only several files get mustn't be all that's left for one
        if (hide && Stand(kind).Any(files => Layouts.All(Catalog.Full(files)).All(a => a.Id == id || Find(KeyOf(kind))?.Hidden.Contains(a.Id) == true))) return false;
        Edit(kind, l =>
        {
            l.Hidden.RemoveAll(x => x == id);
            if (hide) { l.Hidden.Add(id); l.Favourites.RemoveAll(x => x == id); }
        });
        return true;
    }

    public static void SetFavourite(Kind kind, string id, bool on) => Edit(kind, l =>
    {
        l.Favourites.RemoveAll(x => x == id);
        if (on) { l.Favourites.Add(id); l.Hidden.RemoveAll(x => x == id); }
    });

    /// <summary>One place up (−1) or down (+1), within its ring or among the favourites.</summary>
    public static bool Move(Kind kind, string id, int dir)
    {
        var items = Items(kind);
        if (items.Find(i => i.Petal.Id == id) is not { } me) return false;
        var peers = items.Where(i => i.Favourite == me.Favourite && (me.Favourite || i.Ring == me.Ring)).Select(i => i.Petal.Id).ToList();
        int at = peers.IndexOf(id), to = at + Math.Sign(dir);
        if (to < 0 || to >= peers.Count) return false;
        (peers[at], peers[to]) = (peers[to], peers[at]);
        Edit(kind, l =>
        {
            if (me.Favourite) { l.Favourites = peers; return; }
            l.Order = [.. l.Order.Where(x => !peers.Contains(x)), .. peers];
        });
        return true;
    }

    public static void Reset(Kind kind) => Edit(kind, l => { l.Order = []; l.Hidden = []; l.Favourites = []; });

    // ---------- command line ----------

    internal const string Usage = """
        usage: convertino petals <kind>                         the petals of a kind (image, pdf, video …) in your order
               convertino petals <kind> hide|show <petal>
               convertino petals <kind> favourite|unfavourite <petal>
               convertino petals <kind> up|down <petal>
               convertino petals <kind> reset
        """;

    public static int Command(string[] a, TextWriter o)
    {
        var kinds = EditorKinds();
        if (a.Length == 0) { o.WriteLine(Usage); o.WriteLine("kinds: " + string.Join(" ", kinds.Select(k => KeyOf(k.Kind)))); return 2; }
        if (kinds.FirstOrDefault(k => KeyOf(k.Kind) == a[0].ToLowerInvariant()) is not { Name: not null } k) { o.WriteLine($"'{a[0]}' isn't one of: {string.Join(" ", kinds.Select(x => KeyOf(x.Kind)))}"); return 2; }
        var kind = k.Kind;
        if (a.Length == 2 && a[1] == "reset") { Reset(kind); o.WriteLine($"{a[0]}: back to the usual petals"); return 0; }
        if (a.Length == 3)
        {
            var id = a[2];
            if (Items(kind).All(i => i.Petal.Id != id)) { o.WriteLine($"no petal '{id}' here"); return 2; }
            switch (a[1])
            {
                case "hide": if (!SetHidden(kind, id, true)) { o.WriteLine("that's the last petal showing: it stays"); return 1; } break;
                case "show": SetHidden(kind, id, false); break;
                case "favourite": SetFavourite(kind, id, true); break;
                case "unfavourite": SetFavourite(kind, id, false); break;
                case "up": Move(kind, id, -1); break;
                case "down": Move(kind, id, +1); break;
                default: o.WriteLine(Usage); return 2;
            }
        }
        else if (a.Length != 1) { o.WriteLine(Usage); return 2; }
        foreach (var i in Items(kind)) o.WriteLine($"{(i.Favourite ? "*" : i.Hidden ? "-" : " ")} {i.Petal.Id,-14} {i.Petal.EnglishLabel,-14} {(i.Favourite ? "favourite" : i.Ring)}{(i.Hidden ? ", hidden" : "")}");
        return 0;
    }
}
