using System.Text;
using System.Text.RegularExpressions;

namespace Convertino.Services.RawPdf;

/// <summary>
/// Puts pages of one or several PDFs into a new file. Only what the chosen pages reach is taken over, byte for byte, so nothing
/// of a deleted page stays inside the result; what ties pages together (links, bookmarks, forms, page labels, tags, layers) is
/// built anew for the pages that are there. Things that exist once per file (metadata, viewer settings, tags) come from the first file.
/// </summary>
sealed class Mix
{
    /// <param name="Page">Counted from 0.</param>
    /// <param name="Turn">Added to the page's own rotation.</param>
    /// <param name="Size">For pictures: the size the page gets, in points.</param>
    public sealed record Pick(Doc Doc, int Page, int Turn, (double W, double H)? Size = null);

    public sealed class Report
    {
        public int Signatures, Links, Attachments;
        public bool Xfa;
    }

    /// <summary>A field of a form, or one of the places it shows up at.</summary>
    sealed class Node
    {
        public required int Num;
        public required Dict D;
        public Node? Up;
        public List<Node> Kids = [];
        /// <summary>The page its widget is on; -1 on none.</summary>
        public int Page = -1;
        public bool Listed;
    }

    sealed class Side
    {
        public required Doc Doc;
        public required List<Doc.Page> Pages;
        public bool Base;
        public readonly Dictionary<int, int> PageAt = [];
        /// <summary>Page → its number in the new file (the first copy of it).</summary>
        public readonly Dictionary<int, int> Kept = [];
        public readonly Dictionary<int, int> Map = [];
        public readonly HashSet<int> Dead = [];
        public readonly Dictionary<int, Node> Fields = [];
        public readonly List<Node> Order = [];
        public readonly Dictionary<Dict, object?> Pruned = [];
        public Dictionary<string, object?>? Names;
        public readonly Dictionary<string, string> Fonts = [];
        public Dict? Form;
        public readonly Dictionary<Node, (int Num, Dict D, Arr Kids)> Form1 = [];
    }

    sealed record Slot(Side S, int Page, int Num, int Turn, bool First, (double W, double H)? Size) { public Dictionary<int, int>? Local; public Dictionary<Node, (int Num, Dict D, Arr Kids)> Fields = []; }

    /// <summary>In these lists a missing entry is left out; elsewhere the position counts and it becomes null.</summary>
    static readonly HashSet<string> Lists = ["Kids", "Fields", "K", "Annots", "CO", "OCGs", "Order", "ON", "OFF", "Locked", "AF", "RBGroups"];

    readonly NewPdf _out;
    readonly List<Side> _sides = [];
    readonly Queue<(Side S, int From, int To)> _todo = [];
    readonly Arr _roots = [];
    readonly HashSet<string> _taken = [];
    readonly Report _report = new();
    readonly bool _whole;

    Mix(NewPdf o, bool whole) => (_out, _whole) = (o, whole);

    /// <param name="whole">The document itself, changed; else a few pages taken out of it, which don't bring its attachments along.</param>
    /// <param name="first">The file that lends its metadata and settings; else that of the first page.</param>
    /// <param name="password">Encrypts the result: what it opens with, what lifts the restrictions, and those.</param>
    public static Report Write(IReadOnlyList<Pick> picks, Stream o, bool whole, (string User, string Owner, int Permissions)? password, Action<double>? progress, CancellationToken ct, Doc? first = null)
    {
        if (picks.Count == 0) throw new IOException(L.En("There are no pages left to save"));
        var docs = picks.Select(p => p.Doc).Distinct().OrderBy(d => d == first ? 0 : 1).ToList();
        bool pack = docs.Any(d => d.Sections.Any(s => s.Stream) || d.Xref.Values.Any(e => e.Kind == 2));
        Crypt? crypt = null;
        Dict? lockDict = null;
        if (password is { } pw) (crypt, lockDict) = Crypt.New(pw.User, pw.Owner, pw.Permissions);
        var mix = new Mix(new NewPdf(o, Version(docs, pack || crypt != null), pack, crypt), whole);
        var trailer = mix.Run(picks, docs, progress, ct);
        mix._out.Finish(trailer, lockDict, docs[0].Get(docs[0].Trailer.At("ID")) is Arr { Count: > 0 } id && docs[0].Get(id[0]) is Str s0 ? s0.Bytes : null);
        return mix._report;
    }

    static string Version(List<Doc> docs, bool atLeast15)
    {
        double best = atLeast15 ? 1.7 : 1.4;
        foreach (var d in docs)
        {
            var head = Encoding.ASCII.GetString(d.Bytes, 0, Math.Min(1024, d.Bytes.Length));
            foreach (var v in new[] { Regex.Match(head, @"%PDF-(\d\.\d)").Groups[1].Value, (d.Get(d.Root.At("Version")) as Name?)?.V })
                if (double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) && x is > 1 and < 3) best = Math.Max(best, x);
        }
        return best.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
    }

    Dict Run(IReadOnlyList<Pick> picks, List<Doc> docs, Action<double>? progress, CancellationToken ct)
    {
        foreach (var d in docs)
        {
            var s = new Side { Doc = d, Pages = d.Pages(), Base = _sides.Count == 0 };
            _sides.Add(s);
        }
        // a page that the file lists twice is copied like one that was asked for twice: they turn and go one by one
        var used = new HashSet<(Side, int)>();
        var slots = new List<Slot>();
        foreach (var p in picks)
        {
            var s = _sides[docs.IndexOf(p.Doc)];
            if (p.Page < 0 || p.Page >= s.Pages.Count) throw new IOException(L.En("This PDF has {0} pages", s.Pages.Count));
            int num = _out.Reserve();
            bool first = s.Kept.TryAdd(p.Page, num);
            if (s.Pages[p.Page].Id is { } id) { first &= used.Add((s, id.Num)); if (first) s.PageAt[id.Num] = p.Page; }
            slots.Add(new(s, p.Page, num, p.Turn, first, p.Size));
        }
        foreach (var s in _sides) for (int i = 0; i < s.Pages.Count; i++) if (s.Pages[i].Id is { } r) s.PageAt.TryAdd(r.Num, i);
        foreach (var s in _sides) Prepare(s);
        foreach (var slot in slots) Annots(slot);

        // the tree: groups of 64, so a viewer finds a page of a thousand quickly
        var level = slots.Select((s, i) => (s.Num, Count: 1)).ToList();
        var nodes = new List<(int Num, List<(int Num, int Count)> Kids, int[]? Leaf)>();
        for (bool first = true; ; first = false)
        {
            var up = new List<(int, int)>();
            int at = 0;
            foreach (var part in level.Chunk(64))
            {
                int n = _out.Reserve();
                nodes.Add((n, [.. part], first ? [.. Enumerable.Range(at, part.Length)] : null));
                at += part.Length;
                up.Add((n, part.Sum(p => p.Count)));
            }
            level = up;
            if (level.Count == 1) break;
        }
        var parentOf = new Dictionary<int, int>();
        foreach (var n in nodes) foreach (var k in n.Kids) parentOf[k.Num] = n.Num;
        foreach (var n in nodes)
        {
            var d = new Dict { ["Type"] = new Name("Pages"), ["Count"] = (long)n.Kids.Sum(k => k.Count), ["Kids"] = new Arr(n.Kids.Select(k => (object?)new Ref(k.Num, 0))) };
            if (parentOf.TryGetValue(n.Num, out var p)) d["Parent"] = new Ref(p, 0);
            _out.Write(n.Num, d);
        }

        for (int i = 0; i < slots.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke((double)i / slots.Count);
            WritePage(slots[i], parentOf[slots[i].Num]);
            Drain();
        }
        var root = Catalog(slots, new Ref(level[0].Num, 0));
        Drain();
        var trailer = new Dict { ["Root"] = _out.Add(root) };
        if (_sides[0].Doc.DictAt(_sides[0].Doc.Trailer.At("Info")) is { } info) trailer["Info"] = _out.Add(Copy(_sides[0], new Dict(info)));
        Drain();
        return trailer;
    }

    void Drain()
    {
        while (_todo.TryDequeue(out var t)) _out.Write(t.To, Copy(t.S, t.S.Doc.Object(t.From)));
    }

    // ---------- copying ----------

    object? Copy(Side s, object? v, string key = "", Dictionary<int, int>? local = null)
    {
        int n;
        switch (v)
        {
            case Ref r:
                if (s.PageAt.TryGetValue(r.Num, out var page)) return s.Kept.TryGetValue(page, out n) ? new Ref(n, 0) : null;
                if (local != null && local.TryGetValue(r.Num, out n)) return new Ref(n, 0);
                if (s.Map.TryGetValue(r.Num, out n)) return new Ref(n, 0);
                if (s.Dead.Contains(r.Num) || !s.Doc.Xref.TryGetValue(r.Num, out var e) || e.Kind == 0) return null;
                s.Map[r.Num] = n = _out.Reserve();
                _todo.Enqueue((s, r.Num, n));
                return new Ref(n, 0);
            case Arr a:
            {
                var o = new Arr();
                bool drop = Lists.Contains(key);
                foreach (var i in a) { var c = Copy(s, i, drop ? key : "", local); if (c != null || i == null || !drop) o.Add(c); }
                return o;
            }
            case Strm t:
                return new Strm { D = (Dict)Entries(s, t.D, local), Owner = t.Owner, Id = t.Id, Off = t.Off, Len = t.Len, Own = t.Own };
            case Dict d:
                if (d.At("S") is Name { V: "GoTo" } && d.ContainsKey("D"))
                {
                    if (Target(s, d.At("D")) is not { } to) return null;
                    var go = Entries(s, d, local, "D", "SD");
                    go["D"] = to;
                    return go;
                }
                return Entries(s, d, local);
            default: return v;
        }
    }

    Dict Entries(Side s, Dict d, Dictionary<int, int>? local, params ReadOnlySpan<string> without)
    {
        var o = new Dict();
        foreach (var (k, v) in d)
        {
            if (without.Contains(k)) continue;
            // the tags of the other files aren't taken over, so their pages mustn't point into the first one's
            if (!s.Base && k is "StructParents" or "StructParent") continue;
            var c = Copy(s, k == "K" && s.Pruned.TryGetValue(d, out var kids) ? kids : v, k, local);
            if (c != null || v == null) o[k] = c;
        }
        return o;
    }

    // ---------- where links lead ----------

    static string Bytes(object? v) => v switch { Str s => Encoding.Latin1.GetString(s.Bytes), Name n => n.V, _ => "" };

    /// <summary>A destination as [page, how to show it] in the new file; null when its page isn't there.</summary>
    Arr? Target(Side s, object? dest)
    {
        var d = s.Doc;
        for (int i = 0; i < 5; i++)
        {
            dest = d.Get(dest);
            if (dest is Dict box) dest = box.At("D");
            else if (dest is Str or Name)
            {
                if (s.Names == null)
                {
                    s.Names = [];
                    foreach (var (k, v) in d.DictAt(d.Root.At("Dests")) ?? []) s.Names.TryAdd(k, v);
                    foreach (var (k, v) in d.Tree(d.DictAt(d.Root.At("Names"))?.At("Dests"), "Names")) s.Names.TryAdd(Bytes(k), v);
                }
                if (!s.Names.TryGetValue(Bytes(dest), out dest)) return null;
            }
            else break;
        }
        if (dest is not Arr { Count: > 0 } a) return null;
        int page = a[0] is Ref r && s.PageAt.TryGetValue(r.Num, out var p) ? p : a[0] is long l and >= 0 && l < s.Pages.Count ? (int)l : -1;
        if (!s.Kept.TryGetValue(page, out var num)) return null;
        return [new Ref(num, 0), .. a.Skip(1).Select(v => d.Get(v) is var x and (Name or long or Real) ? x : null)];
    }

    // ---------- what is on a page besides its content ----------

    void Prepare(Side s)
    {
        var d = s.Doc;
        s.Form = d.DictAt(d.Root.At("AcroForm"));
        void Walk(object? at, Node? up, int depth)
        {
            if (at is not Ref r || depth > 60 || s.Fields.ContainsKey(r.Num) || d.Get(r) is not Dict f) return;
            var n = new Node { Num = r.Num, D = f, Up = up, Listed = true };
            s.Fields[r.Num] = n;
            s.Order.Add(n);
            up?.Kids.Add(n);
            if (d.Get(f.At("Kids")) is Arr kids) foreach (var k in kids) Walk(k, n, depth + 1);
        }
        if (d.Get(s.Form?.At("Fields")) is Arr fields) foreach (var f in fields) Walk(f, null, 0);

        for (int i = 0; i < s.Pages.Count; i++)
        {
            if (d.Get(s.Pages[i].All.At("Annots")) is not Arr annots) continue;
            foreach (var a in annots)
            {
                if (a is not Ref r) continue;
                if (!s.Kept.ContainsKey(i)) s.Dead.Add(r.Num);
                if (d.Get(r) is not Dict w || w.At("Subtype") is not Name { V: "Widget" }) continue;
                if (!s.Fields.TryGetValue(r.Num, out var n)) s.Fields[r.Num] = n = new Node { Num = r.Num, D = w, Up = Above(w) };
                n.Page = i;
            }
            // a widget the form doesn't list, but which names its field
            Node? Above(Dict w)
            {
                if (w.At("Parent") is not Ref p || d.Get(p) is not Dict f) return null;
                if (s.Fields.TryGetValue(p.Num, out var known)) return known;
                var n = new Node { Num = p.Num, D = f };
                s.Fields[p.Num] = n;
                n.Up = Above(f);
                return n;
            }
        }
        foreach (var page in Enumerable.Range(0, s.Pages.Count)) // an annotation may sit on two pages
            if (s.Kept.ContainsKey(page) && d.Get(s.Pages[page].All.At("Annots")) is Arr annots) foreach (var a in annots) if (a is Ref r) s.Dead.Remove(r.Num);

        // fields of the form that show up only on pages that go, go too; those that show up nowhere stay
        bool Alive(Node n)
        {
            if (n.Page >= 0) return s.Kept.ContainsKey(n.Page);
            if (n.Kids.Count > 0) return n.Kids.Count(Alive) > 0;
            return !(n.D.At("P") is Ref p && s.PageAt.TryGetValue(p.Num, out var at) && !s.Kept.ContainsKey(at));
        }
        foreach (var n in s.Order.Where(n => n.Up == null)) Mark(n);
        // a number for each field that stays, so whatever refers to one finds it
        void Mark(Node n) { if (!Alive(n)) s.Dead.Add(n.Num); else if (n.Page < 0) s.Map[n.Num] = _out.Reserve(); foreach (var k in n.Kids) Mark(k); }

        MergeFonts(s);
        if (s.Base) Prune(s);
    }

    static object? Handed(Doc d, Node? n, string key) { for (int i = 0; n != null && i < 60; i++, n = n.Up) if (d.Get(n.D.At(key)) is { } v) return v; return null; }
    static bool Signed(Doc d, Node n) => Handed(d, n, "FT") is Name { V: "Sig" } && Handed(d, n, "V") != null;

    /// <summary>Numbers for a page's annotations before anything is copied, so whatever refers to one finds it.</summary>
    void Annots(Slot slot)
    {
        var (s, d) = (slot.S, slot.S.Doc);
        if (d.Get(s.Pages[slot.Page].All.At("Annots")) is not Arr annots) return;
        var map = slot.First ? s.Map : slot.Local = [];
        foreach (var a in annots) if (a is Ref r && d.Get(r) is Dict) map.TryAdd(r.Num, _out.Reserve());
    }

    readonly HashSet<int> _written = [];

    void WritePage(Slot slot, int parent)
    {
        var (s, d) = (slot.S, slot.S.Doc);
        var from = s.Pages[slot.Page].All;
        var page = Entries(s, from, null, "Parent", "Annots", "Rotate", "B", slot.First ? "" : "StructParents", "Type", "TemplateInstantiated", "Tabs");
        page["Type"] = new Name("Page");
        page["Parent"] = new Ref(parent, 0);
        if (from.At("Tabs") is { } tabs) page["Tabs"] = d.Get(tabs);
        if ((d.Turn(from) + slot.Turn) % 360 is var turn && (turn != 0 || from.ContainsKey("Rotate"))) page["Rotate"] = (long)turn;
        if (d.Box(from.At("MediaBox")) == null) page["MediaBox"] = new Arr([0L, 0L, 612L, 792L]);
        if (slot.Size is { } size && d.Box(from.At("MediaBox")) is { } box)
        {
            double kx = size.W / Math.Max(1, box.X2 - box.X1), ky = size.H / Math.Max(1, box.Y2 - box.Y1);
            page["MediaBox"] = new Arr([0L, 0L, Real.Of(size.W), Real.Of(size.H)]);
            page.Remove("CropBox");
            page["Contents"] = new Arr([_out.Add(Strm.Pack([], Encoding.ASCII.GetBytes($"{PdfInk.M(kx)} 0 0 {PdfInk.M(ky)} 0 0 cm\n"))), .. d.Get(from.At("Contents")) is Arr c ? (Arr)Copy(s, c)! : page.At("Contents") is { } one ? new Arr([one]) : []]);
        }
        if (d.Get(from.At("Annots")) is Arr annots)
        {
            var list = new Arr();
            foreach (var a in annots)
            {
                if (d.Get(a) is not Dict w) continue;
                int num = a is Ref r ? (slot.Local ?? s.Map)[r.Num] : _out.Reserve();
                if (!_written.Add(num)) { list.Add(new Ref(num, 0)); continue; }
                if (Annot(slot, w, a is Ref id && s.Fields.TryGetValue(id.Num, out var n) ? n : null, num) is not { } made) { _out.Write(num, null); continue; }
                made["P"] = new Ref(slot.Num, 0);
                _out.Write(num, made);
                list.Add(new Ref(num, 0));
            }
            if (list.Count > 0) page["Annots"] = list;
        }
        _out.Write(slot.Num, page);
    }

    Dict? Annot(Slot slot, Dict w, Node? field, int num)
    {
        var (s, d) = (slot.S, slot.S.Doc);
        var skip = new List<string> { "P" };
        if (!slot.First) skip.Add("StructParent");
        if (field != null && Signed(d, field))
        {
            // its signature can't hold in another file; how it looks stays, as a plain stamp
            _report.Signatures++;
            if (d.DictAt(w.At("AP")) is not { } ap || !ap.ContainsKey("N")) return null;
            var stamp = new Dict { ["Type"] = new Name("Annot"), ["Subtype"] = new Name("Stamp"), ["Rect"] = Copy(s, w.At("Rect")), ["F"] = d.Get(w.At("F")) is long f ? f | 4 : 4L, ["AP"] = new Dict { ["N"] = Copy(s, ap.At("N")) } };
            return stamp;
        }
        bool link = d.Get(w.At("Subtype")) is Name { V: "Link" };
        Arr? to = null;
        if (w.ContainsKey("Dest"))
        {
            skip.Add("Dest");
            to = Target(s, w.At("Dest"));
            if (to == null && link) { _report.Links++; return null; }
        }
        if (link && d.DictAt(w.At("A")) is { } act && act.At("S") is Name { V: "GoTo" } && Target(s, act.At("D")) == null) { _report.Links++; return null; }
        if (field != null) skip.Add("Parent");
        var o = Entries(s, w, slot.Local, [.. skip]);
        if (to != null) o["Dest"] = to;
        if (field != null) Join(slot, field, o, new Ref(num, 0));
        return o;
    }

    // ---------- forms ----------

    /// <summary>Hang a widget (or a field) into the new form: under its own parent there, or at the top.</summary>
    void Join(Slot slot, Node n, Dict made, Ref at)
    {
        var (s, d) = (slot.S, slot.S.Doc);
        Fonts(s, made);
        if (n.Up is not { } up)
        {
            if (!n.Listed) return;
            Title(s, made);
            _roots.Add(at);
            return;
        }
        // the first copies of the pages share one form: a field with places on two pages stays one field
        var into = slot.First ? s.Form1 : slot.Fields;
        if (!into.TryGetValue(up, out var p))
        {
            if (!slot.First || !s.Map.TryGetValue(up.Num, out int num)) { num = _out.Reserve(); if (slot.First) s.Map[up.Num] = num; }
            into[up] = p = (num, Entries(s, up.D, slot.Local, "Kids", "Parent"), []);
            _fields.Add(p);
            Join(slot, up, p.D, new Ref(p.Num, 0));
        }
        made["Parent"] = new Ref(p.Num, 0);
        p.Kids.Add(at);
    }

    readonly List<(int Num, Dict D, Arr Kids)> _fields = [];

    /// <summary>Two files (or two copies of a page) with a field of the same name: they'd fill in each other, so the later one gets a number.</summary>
    void Title(Side s, Dict root)
    {
        var name = s.Doc.Get(root.At("T")) is Str t ? t.Text : "";
        string free = name;
        for (int i = 2; !_taken.Add(free); i++) free = $"{name}_{i}";
        if (free != name) root["T"] = Str.Of(free);
        if (!s.Base)
            foreach (var key in new[] { "DA", "Q" })
                if (!root.ContainsKey(key) && s.Doc.Get(s.Form?.At(key)) is { } v) { root[key] = v is Str x ? new Str(x.Bytes) : v; if (key == "DA") Fonts(s, root); }
    }

    Dict? _dr;

    /// <summary>The fonts forms write with: of all files in one list, under another name where two differ.</summary>
    void MergeFonts(Side s)
    {
        if (s.Form == null) return;
        var d = s.Doc;
        if (d.DictAt(s.Form.At("DR")) is not { } dr) return;
        if (_dr == null)
        {
            _dr = Entries(s, dr, null, "Font");
            if (d.DictAt(dr.At("Font")) is { } own) _dr["Font"] = Copy(s, new Dict(own));
            return;
        }
        if (d.DictAt(dr.At("Font")) is not { } fonts) return;
        if (_dr.At("Font") is not Dict all) _dr["Font"] = all = [];
        foreach (var (k, v) in fonts)
        {
            string name = k;
            for (int i = 2; all.ContainsKey(name); i++) name = $"{k}_{i}";
            all[name] = Copy(s, v);
            if (name != k) s.Fonts[k] = name;
        }
    }

    static void Fonts(Side s, Dict d)
    {
        if (s.Fonts.Count == 0 || d.At("DA") is not Str da) return;
        var text = Encoding.Latin1.GetString(da.Bytes);
        d["DA"] = new Str(Encoding.Latin1.GetBytes(Regex.Replace(text, @"/([^\s/\[\]()<>]+)(?=\s)", m => s.Fonts.TryGetValue(m.Groups[1].Value, out var to) ? "/" + to : m.Value)));
    }

    // ---------- tags ----------

    /// <summary>Which parts of the structure tree belong to pages that are gone: they hold text of those pages.</summary>
    void Prune(Side s)
    {
        var d = s.Doc;
        if (s.Kept.Count == s.Pages.Count || d.DictAt(d.Root.At("StructTreeRoot")) is not { } root) return;
        bool Page(object? pg) => pg is not Ref r || !s.PageAt.TryGetValue(r.Num, out var p) || s.Kept.ContainsKey(p);
        var seen = new HashSet<int>();
        // true: something of it is left; null: nothing to tell by (an empty cell)
        bool? Look(object? at, object? page, int depth)
        {
            if (at is Ref r && (!seen.Add(r.Num) || s.Dead.Contains(r.Num))) return false;
            if (depth > 300) throw new IOException(Doc.Damaged);
            var v = d.Get(at);
            if (v is long) return Page(page);
            if (v is not Dict e) return false;
            page = e.At("Pg") ?? page;
            if (e.At("Type") is Name { V: "MCR" }) return Page(page);
            if (e.At("Type") is Name { V: "OBJR" }) return e.At("Obj") is Ref o && !s.Dead.Contains(o.Num) && Page(page);
            bool? any = null;
            var k = d.Get(e.At("K"));
            if (k != null)
            {
                var left = new Arr();
                var maybe = false;
                foreach (var kid in k is Arr a ? a : new Arr([e.At("K")]))
                {
                    var l = Look(kid, page, depth + 1);
                    if (l == false) { any ??= false; continue; }
                    if (l == true) any = true; else maybe = true;
                    left.Add(kid);
                }
                s.Pruned[e] = left;
                if (any == null && !maybe) any = false;
            }
            else if (e.ContainsKey("Pg") && !Page(page)) any = false;
            if (any == false && at is Ref dead) s.Dead.Add(dead.Num);
            return any;
        }
        Look(new Dict(root), null, 0);
        // the copy above was only for looking: the same answer for the real one
        seen.Clear();
        var kept = new Arr();
        foreach (var kid in d.Get(root.At("K")) switch { Arr a => a, null => [], _ => new Arr([root.At("K")]) }) if (!(kid is Ref r && s.Dead.Contains(r.Num))) kept.Add(kid);
        s.Pruned[root] = kept;
    }

    object? Tags(Side s)
    {
        var d = s.Doc;
        if (d.DictAt(d.Root.At("StructTreeRoot")) is not { } root) return null;
        int num = _out.Reserve();
        if (d.Root.At("StructTreeRoot") is Ref r) s.Map[r.Num] = num;
        var o = Entries(s, root, null, "ParentTree", "IDTree");
        Arr Pairs(string tree, string leaf)
        {
            var list = new Arr();
            foreach (var (key, v) in d.Tree(root.At(tree), leaf))
            {
                var c = Copy(s, d.Get(v) is Arr a && !(v is Ref) ? a : v is Ref x && d.Get(v) is Arr b ? Shared(x, b) : v);
                if (c is null || c is Arr { Count: > 0 } all && all.TrueForAll(i => i == null)) continue;
                list.Add(key); list.Add(c);
            }
            return list;
        }
        // lists of a page's elements, written once even when two entries share one
        object? Shared(Ref at, Arr a)
        {
            if (s.Map.ContainsKey(at.Num)) return at;
            return a.TrueForAll(i => i is null || i is Ref e && s.Dead.Contains(e.Num)) ? null : at;
        }
        o["ParentTree"] = new Dict { ["Nums"] = Pairs("ParentTree", "Nums") };
        if (root.ContainsKey("IDTree")) o["IDTree"] = new Dict { ["Names"] = Pairs("IDTree", "Names") };
        _out.Write(num, o);
        return new Ref(num, 0);
    }

    // ---------- the document ----------

    static readonly string[] Rebuilt = ["Type", "Pages", "Outlines", "Names", "Dests", "AcroForm", "PageLabels", "Perms", "DSS", "Threads", "StructTreeRoot", "OpenAction", "OCProperties", "Version", "SpiderInfo", "Requirements", "Legal", "AF", "Collection"];

    Dict Catalog(List<Slot> slots, Ref pages)
    {
        var s0 = _sides[0];
        var d0 = s0.Doc;
        var root = Entries(s0, d0.Root, null, Rebuilt);
        root["Type"] = new Name("Catalog");
        root["Pages"] = pages;
        if (Tags(s0) is { } tags) root["StructTreeRoot"] = tags;
        var open = d0.Get(d0.Root.At("OpenAction"));
        if ((open is Arr or Str or Name ? Target(s0, open) : Copy(s0, open)) is { } action) root["OpenAction"] = action;

        // bookmarks of every file, one after another
        var marks = new List<(Dict D, List<object> Kids, bool Open)>();
        foreach (var s in _sides) marks.AddRange(Bookmarks(s));
        if (marks.Count > 0) root["Outlines"] = WriteBookmarks(marks);
        else if (root.At("PageMode") is Name { V: "UseOutlines" }) root.Remove("PageMode");

        // named places (other files may link to them) and attachments
        var names = d0.DictAt(d0.Root.At("Names")) is { } n0 ? Entries(s0, n0, null, "Dests", "EmbeddedFiles", "Pages", "Templates", "IDS", "URLS") : [];
        Target(s0, new Name("\0")); // reads the names
        if (s0.Names is { Count: > 0 } known)
        {
            var list = new Arr();
            foreach (var (k, v) in known.OrderBy(k => k.Key, StringComparer.Ordinal))
                if (Target(s0, v) is { } to) { list.Add(new Str(Encoding.Latin1.GetBytes(k))); list.Add(to); }
            if (list.Count > 0) names["Dests"] = new Dict { ["Names"] = list };
        }
        var files = new SortedDictionary<string, (Str Key, object? Spec)>(StringComparer.Ordinal);
        foreach (var s in _sides)
            foreach (var (key, spec) in s.Doc.Tree(s.Doc.DictAt(s.Doc.Root.At("Names"))?.At("EmbeddedFiles"), "Names"))
            {
                if (!_whole) { _report.Attachments++; continue; }
                var name = Bytes(key);
                var free = name;
                Str label = key as Str ?? new([]);
                for (int i = 2; files.ContainsKey(free); i++) { label = Str.Of($"{(key as Str)?.Text} ({i})"); free = Bytes(label); }
                files[free] = (label, Copy(s, spec));
            }
        if (files.Count > 0) names["EmbeddedFiles"] = new Dict { ["Names"] = new Arr(files.Values.SelectMany(f => new object?[] { f.Key, f.Spec })) };
        if (_whole) foreach (var key in new[] { "AF", "Collection" }) if (Copy(s0, d0.Root.At(key), key) is { } v) root[key] = v;
        if (names.Count > 0) root["Names"] = names;
        if (files.Count == 0 && root.At("PageMode") is Name { V: "UseAttachments" }) root.Remove("PageMode");

        if (Labels(slots) is { } labels) root["PageLabels"] = labels;
        if (Layers() is { } layers) root["OCProperties"] = layers;
        if (Form() is { } form) root["AcroForm"] = form;
        return root;
    }

    IEnumerable<(Dict, List<object>, bool)> Bookmarks(Side s)
    {
        var d = s.Doc;
        var seen = new HashSet<int>();
        int budget = 200_000;
        List<(Dict, List<object>, bool)> Level(object? first, int depth)
        {
            var list = new List<(Dict, List<object>, bool)>();
            if (depth > 100) return list;
            for (var at = first; at is Ref r && seen.Add(r.Num) && budget-- > 0 && d.Get(at) is Dict b; at = b.At("Next"))
            {
                bool had = b.At("First") is Ref;
                var kids = Level(b.At("First"), depth + 1);
                var act = d.DictAt(b.At("A"));
                bool leads = b.ContainsKey("Dest") || act?.At("S") is Name { V: "GoTo" };
                var to = !leads ? null : Target(s, b.ContainsKey("Dest") ? b.At("Dest") : act!.At("D"));
                var o = Entries(s, b, null, "First", "Last", "Next", "Prev", "Parent", "Count", "Dest", "SE", leads ? "A" : "");
                // its page is gone: a heading with something left under it leads there, else it goes too
                if (leads && to == null) { if (kids.Count == 0) continue; to = Lead(kids); }
                if (!leads && act == null && had && kids.Count == 0) continue;
                if (to != null) o["Dest"] = to;
                list.Add((o, [.. kids.Select(k => (object)k)], !(d.Get(b.At("Count")) is long and < 0)));
            }
            return list;
        }
        static Arr? Lead(List<(Dict D, List<object> Kids, bool)> kids)
        {
            foreach (var k in kids) if ((k.D.At("Dest") as Arr ?? Lead([.. k.Kids.Cast<(Dict, List<object>, bool)>()])) is { } to) return [.. to];
            return null;
        }
        return Level(d.DictAt(d.Root.At("Outlines"))?.At("First"), 0);
    }

    Ref WriteBookmarks(List<(Dict D, List<object> Kids, bool Open)> top)
    {
        int root = _out.Reserve();
        // how many lines it opens to
        int Level(List<(Dict D, List<object> Kids, bool Open)> list, int parent, Dict into)
        {
            var nums = list.Select(_ => _out.Reserve()).ToArray();
            int lines = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var (d, kids, open) = list[i];
                d["Parent"] = new Ref(parent, 0);
                if (i > 0) d["Prev"] = new Ref(nums[i - 1], 0);
                if (i + 1 < list.Count) d["Next"] = new Ref(nums[i + 1], 0);
                lines++;
                if (kids.Count > 0)
                {
                    int under = Level([.. kids.Cast<(Dict, List<object>, bool)>()], nums[i], d);
                    d["Count"] = (long)(open ? under : -under);
                    if (open) lines += under;
                }
                _out.Write(nums[i], d);
            }
            into["First"] = new Ref(nums[0], 0);
            into["Last"] = new Ref(nums[^1], 0);
            return lines;
        }
        var o = new Dict { ["Type"] = new Name("Outlines") };
        o["Count"] = (long)Level(top, root, o);
        _out.Write(root, o);
        return new(root, 0);
    }

    /// <summary>A page keeps the number printed on it ("iv", "A-3") wherever it goes.</summary>
    Dict? Labels(List<Slot> slots)
    {
        if (!_sides.Any(s => s.Doc.Root.ContainsKey("PageLabels"))) return null;
        var of = _sides.ToDictionary(s => s, s => LabelsOf(s.Doc, s.Pages.Count));
        var nums = new Arr();
        PageLabel? last = null;
        for (int i = 0; i < slots.Count; i++)
        {
            var l = of[slots[i].S][slots[i].Page];
            if (last is { } p && l.Style == p.Style && Same(l.Prefix, p.Prefix) && (l.Style == null || l.No == p.No + 1)) { last = l; continue; }
            var d = new Dict();
            if (l.Style != null) { d["S"] = new Name(l.Style); d["St"] = (long)l.No; }
            if (l.Prefix != null) d["P"] = new Str(l.Prefix);
            nums.Add((long)i);
            nums.Add(d);
            last = l;
        }
        return new Dict { ["Nums"] = nums };
        static bool Same(byte[]? a, byte[]? b) => (a ?? []).AsSpan().SequenceEqual(b);
    }

    public readonly record struct PageLabel(string? Style, byte[]? Prefix, int No)
    {
        public string Text => (Prefix == null ? "" : new Str(Prefix).Text) + Style switch { "D" => No.ToString(), "r" => Roman(No).ToLowerInvariant(), "R" => Roman(No), "a" => Letters(No).ToLowerInvariant(), "A" => Letters(No), _ => "" };
        static string Letters(int n) => n < 1 ? "" : new string((char)('A' + (n - 1) % 26), Math.Min(20, (n - 1) / 26 + 1));
        static string Roman(int n)
        {
            if (n is < 1 or > 9999) return n.ToString();
            var sb = new StringBuilder();
            foreach (var (v, t) in new[] { (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I") }) while (n >= v) { sb.Append(t); n -= v; }
            return sb.ToString();
        }
    }

    public static PageLabel[] LabelsOf(Doc d, int count)
    {
        var o = Enumerable.Range(1, count).Select(i => new PageLabel("D", null, i)).ToArray();
        var ranges = d.Tree(d.Root.At("PageLabels"), "Nums").Where(r => r.Key is long and >= 0).Select(r => ((long)r.Key, d.DictAt(r.Value))).OrderBy(r => r.Item1).ToList();
        for (int i = 0; i < ranges.Count; i++)
        {
            var (from, l) = ranges[i];
            long to = i + 1 < ranges.Count ? ranges[i + 1].Item1 : count;
            var style = d.Get(l?.At("S")) is Name n ? n.V : null;
            var prefix = (d.Get(l?.At("P")) as Str)?.Bytes;
            int st = d.Get(l?.At("St")) is long x and > 0 and < 1_000_000 ? (int)x : 1;
            for (long p = from; p < Math.Min(to, count); p++) o[p] = new(style, prefix, style == null ? 0 : (int)(st + p - from));
        }
        return o;
    }

    /// <summary>Layers: a page from another file must not suddenly show what is switched off there.</summary>
    Dict? Layers()
    {
        Dict? all = null;
        foreach (var s in _sides)
        {
            var d = s.Doc;
            if (d.DictAt(d.Root.At("OCProperties")) is not { } oc) continue;
            var mine = Entries(s, oc, null, "D");
            mine["OCGs"] = Copy(s, d.Get(oc.At("OCGs")) as Arr ?? [], "OCGs");
            var set = Entries(s, d.DictAt(oc.At("D")) ?? [], null, "ON", "OFF", "Order", "Locked", "RBGroups", "BaseState");
            foreach (var key in new[] { "ON", "OFF", "Order", "Locked", "RBGroups" }) if (d.Get(d.DictAt(oc.At("D"))?.At(key)) is Arr a) set[key] = Copy(s, a, key);
            // "everything off but these" said the other way round, so files can be put together
            if (d.Get(d.DictAt(oc.At("D"))?.At("BaseState")) is Name { V: "OFF" })
                set["OFF"] = new Arr(((Arr)mine["OCGs"]!).Where(g => !(set.At("ON") is Arr on && on.Contains(g))));
            mine["D"] = set;
            if (all == null) { all = mine; continue; }
            ((Arr)all["OCGs"]!).AddRange((Arr)mine["OCGs"]!);
            var d0 = (Dict)all["D"]!;
            foreach (var key in new[] { "ON", "OFF", "Order", "Locked", "RBGroups" })
                if (set.At(key) is Arr a) { if (d0.At(key) is Arr b) b.AddRange(a); else d0[key] = a; }
        }
        return all;
    }

    Dict? Form()
    {
        // fields without any place on a page: calculations and hidden values of the form
        foreach (var s in _sides)
        {
            var slot = new Slot(s, 0, 0, 0, true, null);
            foreach (var n in s.Order)
            {
                if (n.Kids.Count > 0 || n.Page >= 0 || s.Dead.Contains(n.Num)) continue;
                if (Signed(s.Doc, n)) { _report.Signatures++; continue; }
                if (n.Up is { } up && (up.Page >= 0 || Handed(s.Doc, up, "FT") is Name { V: "Sig" } && Signed(s.Doc, up))) continue;
                int num = s.Map[n.Num];
                var d = Entries(s, n.D, null, "Parent", "Kids", "P");
                Join(slot, n, d, new Ref(num, 0));
                _out.Write(num, d);
            }
        }
        foreach (var (num, d, kids) in _fields) { d["Kids"] = kids; _out.Write(num, d); }
        var first = _sides.FirstOrDefault(s => s.Form != null);
        if (first == null || _roots.Count == 0) return null;
        _report.Xfa = _sides.Any(s => s.Form?.ContainsKey("XFA") == true);
        var form = Entries(first, first.Form!, null, "Fields", "DR", "XFA", "SigFlags", "CO", "NeedAppearances");
        if (!first.Base) { form.Remove("DA"); form.Remove("Q"); }
        form["Fields"] = _roots;
        if (_dr != null) form["DR"] = _dr;
        if (_sides.Any(s => s.Doc.Get(s.Form?.At("NeedAppearances")) is true)) form["NeedAppearances"] = true;
        var order = new Arr();
        foreach (var s in _sides) if (s.Doc.Get(s.Form?.At("CO")) is Arr co) foreach (var c in co) if (c is Ref r && s.Map.TryGetValue(r.Num, out var to)) order.Add(new Ref(to, 0));
        if (order.Count > 0) form["CO"] = order;
        return form;
    }
}
