using System.Formats.Asn1;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Convertino.Services.RawPdf;

namespace Convertino.Services;

public static partial class Seals
{
    /// <summary>
    /// One revision appended to a file, against the state right before it; what followed a signature is judged one such step after
    /// the other. The rule: every object whose entry in the cross-reference table isn't the old one
    /// has to be claimed by a role, and there are only these: a further signature (its field, widget, look and value), an empty
    /// signature field that got signed, data for checking signatures (DSS), and the dates in the properties; and the places that
    /// lead to them: catalog, form, page, their lists. A signed object that was written again must be literally what it was
    /// except for the one entry its role is about. References are compared as written and never followed, a role is given only by
    /// the exact way from the trailer, and a signed object may have one only if nothing else in the signed document uses it.
    /// Whatever is left over, freed or not understood is a change.
    /// </summary>
    sealed class Later
    {
        public readonly List<string> Bad = [], Filled = [];
        public int Comments, Signed;
        /// <summary>Signatures of people, without time stamps for the document.</summary>
        public int People;
        public bool Meta, Data;
        /// <summary>Signatures that draw something, and on which page (from 0).</summary>
        public readonly List<(int Page, Seal By)> Drawn = [];
        /// <summary>Where what it added ends.</summary>
        public int To => _now.End;

        readonly Doc _now, _then;
        readonly int _from;
        readonly List<Seal> _all;
        /// <summary>Entry differs from the signed one.</summary>
        readonly HashSet<int> _changed = [];
        readonly HashSet<int> _claimed = [];
        /// <summary>Who refers to a changed object, in the signed document: the object it is in (-1: the trailer), the dictionary, the key.</summary>
        readonly Dictionary<int, List<Use>> _uses = [];
        readonly record struct Use(int Holder, Dict? In, string Key, bool First);
        /// <summary>The pages as signed, by a strict walk; each once.</summary>
        readonly List<(Ref Id, Dict D)> _pages = [];
        readonly HashSet<Dict> _pageDicts = new(ReferenceEqualityComparer.Instance), _nodes = new(ReferenceEqualityComparer.Instance);
        readonly HashSet<int> _nodeIds = [], _marks = [];
        /// <summary>The form's fields as signed: number → (what it is, its place in the tree).</summary>
        readonly Dictionary<int, Old> _fields = [];
        sealed record Old(Ref Id, Dict D, Old? Up, string Name, string? Kind, bool Filled);
        readonly HashSet<int> _fieldLists = [], _markLists = [];

        public Later(Doc now, Doc then, List<Seal> all) => (_now, _then, _from, _all) = (now, then, then.End, all);

        /// <summary>The revisions behind a place in the file, each judged. One that can't be told apart from what follows fails as a whole.</summary>
        public static List<Later> Steps(Doc doc, int from, string? password, List<Seal> all, CancellationToken ct)
        {
            var steps = new List<Later>();
            var tables = doc.Sections.Select(s => s.At).Where(a => a >= from).Order().ToList();
            var then = new Doc(doc.Bytes, password, from, false);
            for (int i = 0; ; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (!doc.Bytes.AsSpan(then.End, doc.End - then.End).ContainsAnyExcept(" \r\n\t\0"u8)) return steps;
                int end = i < tables.Count ? Close(doc, tables[i]) : -1;
                Doc? now = null;
                if (end > 0) try { now = i == tables.Count - 1 && end == doc.End ? doc : new Doc(doc.Bytes, password, end, false); } catch (IOException ex) { Log.Info("signature: " + ex.Message); }
                var step = new Later(now ?? doc, then, all);
                steps.Add(step);
                if (now == null) { step.Bad.Add(Improper); return steps; }
                step.Run();
                then = now;
            }
        }

        /// <summary>Behind the "%%EOF" of the revision with this table, its line end included.</summary>
        static int Close(Doc d, int table)
        {
            var b = d.Bytes;
            int i = b.AsSpan(table, d.End - table).IndexOf("startxref"u8);
            if (i < 0) return -1;
            var x = new Lexer(b, table + i + 9, d.End);
            if (x.Int() != table) return -1;
            while (x.At < d.End && Lexer.Blank(b[x.At])) x.At++;
            if (!b.AsSpan(x.At, d.End - x.At).StartsWith("%%EOF"u8)) return -1;
            x.At += 5;
            if (x.At < d.End && b[x.At] == '\r') x.At++;
            if (x.At < d.End && b[x.At] == '\n') x.At++;
            return x.At;
        }

        /// <summary>Not one of the additions that are known: the text says what.</summary>
        sealed class No(string why) : Exception(why);
        static string Improper => L.T("Something was added at the end that isn't a proper part of the document");
        static string Other => L.T("Something that isn't part of a later signature was added or replaced");
        static string Settings(string what) => L.T("The settings of the document were changed ({0})", what);

        public void Run()
        {
            try
            {
                Tail();
                Changes();
                Structure();
                Uses();
                Trailers();
                Catalog();
                Boxes();
            }
            catch (No ex) { if (ex.Message.Length > 0) Bad.Add(ex.Message); else Explain(); if (Nothing) Bad.Add(Other); return; }
            if (_changed.Any(n => !_claimed.Contains(n))) { Explain(); if (Nothing) Bad.Add(Other); return; }
            foreach (int n in _changed) _now.Object(n);
            if (_changed.Overlaps(_now.Loose) || _now.Twice) Bad.Add(L.T("The inside of the file is damaged, so different programs may show different things"));
        }

        bool Nothing => Bad.Count == 0 && Filled.Count == 0 && Comments == 0;

        // ---------- the bytes behind the signature ----------

        /// <summary>
        /// Everything behind the signature read from its first byte to the last: objects, tables, "startxref" and nothing else, each
        /// where its one table says, and that table leads to exactly the ones that were there.
        /// </summary>
        void Tail()
        {
            var late = _now.Sections.TakeWhile(s => s.At >= _from).ToList();
            if (_now.Repaired || late.Count != 1 || !_now.Sections.Skip(late.Count).Select(s => s.At).SequenceEqual(_then.Sections.Select(s => s.At))) throw new No(Improper);
            int size = _then.Sections.Max(s => s.Trailer.At("Size") is long l and < int.MaxValue ? (int)l : 0);
            var places = new Dictionary<int, (int Num, int Gen)>();
            for (int i = 0; i < late.Count; i++)
            {
                var s = late[i];
                if (s.Loose || s.Trailer.ContainsKey("XRefStm") || s.Trailer.At("Prev") is not long prev || prev != _now.Sections[i + 1].At || prev >= s.At) throw new No(Improper);
                if (s.Trailer.At("Size") is not long all || all < size || s.Entries.Keys.Any(n => n >= all)) throw new No(Improper);
                foreach (var (n, e) in s.Entries)
                {
                    // the entry of an object that is where it always was says nothing new
                    if (e.Kind != 1 || e.Where < _from && _then.Xref.TryGetValue(n, out var old) && old == e) continue;
                    if (e.Where < _from || !places.TryAdd(e.Where, (n, e.Index)) && places[e.Where] != (n, e.Index)) throw new No(Improper);
                }
            }
            var tables = late.ToDictionary(s => s.At);
            var seen = new HashSet<int>();
            var b = _now.Bytes;
            for (int at = _from; at < _now.End;)
            {
                if (Lexer.Blank(b[at])) { at++; continue; }
                var rest = b.AsSpan(at, _now.End - at);
                if (rest.StartsWith("%%EOF"u8)) { at += 5; if (at < _now.End && b[at] is not (10 or 13)) throw new No(Improper); continue; }
                if (rest.StartsWith("startxref"u8))
                {
                    var x = new Lexer(b, at + 9, _now.End);
                    if (x.Int() is not { } where || !tables.ContainsKey(where) || where > at) throw new No(Improper);
                    at = x.At;
                    continue;
                }
                if (rest.StartsWith("xref"u8))
                {
                    if (!tables.TryGetValue(at, out var t) || t.Stream) throw new No(Improper);
                    seen.Add(at);
                    at = Table(at);
                    continue;
                }
                bool known = places.TryGetValue(at, out var id);
                if (tables.TryGetValue(at, out var own) && own.Stream) { seen.Add(at); if (!known) { known = true; id = (-1, 0); } }
                if (!known) throw new No(Improper);
                seen.Add(at);
                at = Thing(at, id.Num, id.Gen);
            }
            if (places.Keys.Concat(tables.Keys).Any(p => !seen.Contains(p))) throw new No(Improper);
        }

        /// <summary>A table with rows of exactly 20 bytes, as other readers jump right to a row.</summary>
        int Table(int at)
        {
            var b = _now.Bytes;
            var x = new Lexer(b, at + 4, _now.End);
            while (x.Int() is not null)
            {
                int count = x.Int() ?? throw new No(Improper);
                x.Skip();
                for (int i = 0; i < count; i++, x.At += 20)
                {
                    if (x.At + 20 > _now.End) throw new No(Improper);
                    var row = b.AsSpan(x.At, 20);
                    if (row[..10].ContainsAnyExceptInRange((byte)'0', (byte)'9') || row[10] != ' ' || row[11..16].ContainsAnyExceptInRange((byte)'0', (byte)'9') || row[16] != ' ' || row[17] is not ((byte)'n' or (byte)'f') || !Lexer.Blank(row[18]) || row[19] is not (10 or 13)) throw new No(Improper);
                }
            }
            if (!x.Eat("trailer"u8) || x.Value() is not Dict || x.Loose) throw new No(Improper);
            return x.At;
        }

        /// <summary>One object, written without anything that readers take differently. Returns where it ends.</summary>
        int Thing(int at, int num, int gen)
        {
            var b = _now.Bytes;
            var x = new Lexer(b, at, _now.End);
            if (x.Int() is not { } n || num >= 0 && n != num || x.Int() != gen || !x.Eat("obj"u8)) throw new No(Improper);
            object? v;
            try { v = x.Value(); } catch (FormatException) { throw new No(Improper); }
            if (x.Loose || v is Word or Ref) throw new No(Improper);
            if (v is Dict d && x.Eat("stream"u8))
            {
                if (x.At < _now.End && b[x.At] == '\r') x.At++;
                if (x.At >= _now.End || b[x.At] != '\n') throw new No(Improper);
                long len = d.At("Length") switch { long l => l, Ref r when _now.Object(r.Num) is long l => l, _ => -1 };
                if (len < 0 || x.At + 1 + len > _now.End) throw new No(Improper);
                x.At += 1 + (int)len;
                while (x.At < _now.End && Lexer.Blank(b[x.At])) x.At++;
                if (!b.AsSpan(x.At, _now.End - x.At).StartsWith("endstream"u8)) throw new No(Improper);
                x.At += 9;
            }
            if (!x.Eat("endobj"u8)) throw new No(Improper);
            return x.At;
        }

        // ---------- which objects are not the signed ones ----------

        void Changes()
        {
            Doc.Entry Was(int n) => _then.Xref.GetValueOrDefault(n);
            foreach (int n in _then.Xref.Keys.Union(_now.Xref.Keys)) if (Was(n) != _now.Xref.GetValueOrDefault(n)) _changed.Add(n);
            foreach (var (n, e) in _now.Xref) if (e.Kind == 2 && _changed.Contains(e.Where)) _changed.Add(n);
            foreach (int n in _changed.ToList())
            {
                Doc.Entry a = Was(n), b = _now.Xref.GetValueOrDefault(n);
                if (a.Kind == 0 && b.Kind == 0) { _changed.Remove(n); continue; }
                if (b.Kind == 0) continue; // gone: nothing claims it
                // written again just as it was
                if (a.Kind != 0 && Gen(_then, n) == Gen(_now, n) && Exact(_then.Object(n), _now.Object(n)) && !_now.Loose.Contains(n)) _changed.Remove(n);
            }
            // what only holds other objects
            foreach (var s in _now.Sections.TakeWhile(s => s.At >= _from))
            {
                if (s.Stream && new Lexer(_now.Bytes, s.At, _now.End).Int() is { } own)
                {
                    if (New(own) && _now.Xref.GetValueOrDefault(own) is { Kind: 1 } e && e.Where == s.At) Claim(own);
                    else if (_then.Xref.GetValueOrDefault(own).Kind != 0) throw new No(Improper);
                    if (_now.Xref.GetValueOrDefault(own).Kind == 0) _strays.Add(own);
                }
                foreach (var g in s.Entries.Where(e => e.Value.Kind == 2).GroupBy(e => e.Value.Where))
                {
                    if (!New(g.Key)) { if (g.All(e => _then.Xref.GetValueOrDefault(e.Key) == e.Value)) continue; throw new No(Improper); }
                    if (_now.Object(g.Key) is not Strm { D: var d } || d.At("Type") is not Name { V: "ObjStm" } || !Only(d, "Type", "N", "First", "Length", "Filter", "DecodeParms")) throw new No(Improper);
                    var inside = _now.Inside(g.Key);
                    if (d.At("N") is not long count || count != inside.Count || inside.Distinct().Count() != inside.Count || g.Count() != inside.Count || g.Any(e => e.Value.Index >= inside.Count || inside[e.Value.Index] != e.Key)) throw new No(Improper);
                    if (!_claimed.Contains(g.Key)) Claim(g.Key);
                }
            }
        }

        /// <summary>Numbers of cross-reference streams that no table lists.</summary>
        readonly HashSet<int> _strays = [];

        static int Gen(Doc d, int n) => d.Xref.GetValueOrDefault(n) is { Kind: 1 } e ? e.Index : 0;
        /// <summary>It didn't exist when it was signed.</summary>
        bool New(int n) => _then.Xref.GetValueOrDefault(n).Kind == 0 && _now.Xref.GetValueOrDefault(n).Kind != 0;
        void Claim(int n) { if (!_changed.Contains(n) || _now.Xref.GetValueOrDefault(n).Kind == 0 || !_claimed.Add(n)) throw new No(""); }

        static bool Only(Dict d, params ReadOnlySpan<string> keys) { foreach (var k in d.Keys) if (!keys.Contains(k)) return false; return true; }

        /// <summary>The very same, as written: a reference is equal to the same reference, wherever it leads.</summary>
        static bool Exact(object? x, object? y) => (x, y) switch
        {
            (null, null) => true,
            (Str s, Str t) => s.Bytes.AsSpan().SequenceEqual(t.Bytes),
            (Arr s, Arr t) => Prefix(s, t) && s.Count == t.Count,
            (Dict s, Dict t) => Except(s, t),
            (Strm s, Strm t) => Exact(s.D, t.D) && s.Raw().Span.SequenceEqual(t.Raw().Span),
            _ => Equals(x, y),
        };
        static bool Prefix(Arr s, Arr t) { if (s.Count > t.Count) return false; for (int i = 0; i < s.Count; i++) if (!Exact(s[i], t[i])) return false; return true; }
        static bool Except(Dict s, Dict t, params ReadOnlySpan<string> but)
        {
            foreach (var (k, v) in s) if (!but.Contains(k) && !(t.TryGetValue(k, out var w) && Exact(v, w))) return false;
            foreach (var k in t.Keys) if (!but.Contains(k) && !s.ContainsKey(k)) return false;
            return true;
        }

        // ---------- the signed document ----------

        /// <summary>The pages and fields as signed. What isn't built by the rules gets no role, so nothing about it may change.</summary>
        void Structure()
        {
            void Pages(object? at, int depth)
            {
                if (depth > 200 || at is not Ref r || _then.Object(r.Num) is not Dict d) return;
                if (d.At("Type") is Name { V: "Pages" }) { if (_nodeIds.Add(r.Num)) { _nodes.Add(d); if (_then.Get(d.At("Kids")) is Arr kids) foreach (var k in kids) Pages(k, depth + 1); } }
                else if (d.At("Type") is Name { V: "Page" } && !d.ContainsKey("Kids") && _pageDicts.Add(d))
                {
                    _pages.Add((r, d));
                    if (d.At("Annots") is Ref list) _markLists.Add(list.Num);
                    if (_then.Get(d.At("Annots")) is Arr a) foreach (var x in a) if (x is Ref m) _marks.Add(m.Num);
                }
            }
            Pages(_then.Root.At("Pages"), 0);
            void Fields(object? at, Old? up, int depth)
            {
                if (depth > 60 || at is not Ref r || _then.Object(r.Num) is not Dict d || _fields.ContainsKey(r.Num)) return;
                var name = (_then.Get(d.At("T")) as Str)?.Text;
                var f = new Old(r, d, up, name == null ? up?.Name ?? "" : up is { Name.Length: > 0 } ? up.Name + "." + name : name, _then.Get(d.At("FT")) is Name n ? n.V : up?.Kind, up?.Filled == true || d.ContainsKey("V"));
                _fields[r.Num] = f;
                if (d.At("Kids") is Ref list) _fieldLists.Add(list.Num);
                if (_then.Get(d.At("Kids")) is Arr kids) foreach (var k in kids) Fields(k, f, depth + 1);
            }
            if (_then.DictAt(_then.Root.At("AcroForm")) is not { } form) return;
            if (form.At("Fields") is Ref all) _fieldLists.Add(all.Num);
            if (_then.Get(form.At("Fields")) is Arr fields) foreach (var f in fields) Fields(f, null, 0);
        }

        /// <summary>Everything in the signed document that mentions a changed object.</summary>
        void Uses()
        {
            void See(int holder, Dict? d, string key, object? v, bool first)
            {
                switch (v)
                {
                    case Ref r:
                        if (_strays.Contains(r.Num)) throw new No(Other);
                        if (_changed.Contains(r.Num)) (_uses.TryGetValue(r.Num, out var l) ? l : _uses[r.Num] = []).Add(new(holder, d, key, first));
                        break;
                    case Arr a: for (int i = 0; i < a.Count; i++) See(holder, d, key, a[i], i == 0 && a.Count > 1 && a[1] is Name); break;
                    case Dict x: foreach (var (k, w) in x) See(holder, x, k, w, false); break;
                    case Strm s: See(holder, d, key, s.D, false); break;
                }
            }
            foreach (var (n, e) in _then.Xref) if (e.Kind != 0 && !(e.Kind == 1 && _then.Sections.Any(s => s.Stream && s.At == e.Where))) See(n, null, "", _then.Object(n), false);
            foreach (var s in _then.Sections) See(-1, s.Trailer, "", s.Trailer, false);
            // a number that led nowhere when it was signed would suddenly show something
            if (_uses.Keys.Any(New)) throw new No(Other);
        }

        bool Used(int n, Func<Use, bool> fine) => _uses.GetValueOrDefault(n)?.All(fine) ?? true;

        /// <summary>
        /// The value behind an entry of a signed object, then and now. An object of its own there may be a new one or the signed one
        /// written again; the latter only if this entry is all that uses it.
        /// </summary>
        (object? Was, object? Is) Open(object? a, object? b, Func<Use, bool> fine)
        {
            object? was = a is Ref ra ? _then.Object(ra.Num) : a;
            if (b is not Ref r) { if (b is null or Word || a is Ref || was == null || was.GetType() == b.GetType()) return (was, b); throw new No(""); }
            if (_now.Xref.GetValueOrDefault(r.Num).Kind == 0) return (was, null);
            if (Gen(_now, r.Num) != r.Gen) throw new No(Other);
            var v = _now.Object(r.Num);
            if (v is Ref or Word || was is Ref) throw new No(Other);
            if (!_changed.Contains(r.Num)) return (was, v);
            if (!New(r.Num) && !(a is Ref old && old == r && Used(r.Num, fine))) throw new No("");
            if (was != null && v != null && was.GetType() != v.GetType()) throw new No("");
            Claim(r.Num);
            return (was, v);
        }

        /// <summary>The look of a signature and all it consists of. Signed fonts and such may be used in it, but nothing signed that was replaced.</summary>
        void Take(object? v, HashSet<int>? mine = null, int depth = 0)
        {
            mine ??= [];
            if (depth > 300) throw new No(Other);
            switch (v)
            {
                case Ref r:
                    if (_now.Xref.GetValueOrDefault(r.Num).Kind == 0 || Gen(_now, r.Num) != r.Gen) throw new No(Other);
                    if (!_changed.Contains(r.Num) || !mine.Add(r.Num)) return;
                    if (!New(r.Num)) throw new No("");
                    Claim(r.Num);
                    Take(_now.Object(r.Num), mine, depth + 1);
                    break;
                case Arr a: foreach (var x in a) Take(x, mine, depth + 1); break;
                case Dict d: foreach (var x in d.Values) Take(x, mine, depth + 1); break;
                case Strm s: Take(s.D, mine, depth + 1); break;
                case Word: throw new No(Other);
            }
        }

        /// <summary>A plain value: written in place, or a new object of its own. No streams, and nothing that leads into the signed document.</summary>
        object? Plain(object? v)
        {
            if (v is Ref r)
            {
                if (!New(r.Num) || Gen(_now, r.Num) != r.Gen) throw new No(Other);
                Claim(r.Num);
                v = _now.Object(r.Num);
            }
            return v is Ref or Strm or Word or null ? throw new No(Other) : v;
        }

        /// <summary>Every entry known, and of the kind it has to be.</summary>
        void Kinds(Dict d, Func<string, object, bool> known, params ReadOnlySpan<string> but)
        {
            foreach (var (k, v) in d) if (!but.Contains(k) && !known(k, Plain(v)!)) throw new No(Other);
        }
        static bool Number(object? v) => v is long or Real;
        bool All(object? v, Func<object, bool> one) => v is Arr a && a.All(x => one(Plain(x)!));
        bool Each(object v, Func<string, object, bool> known) { if (v is not Dict d) return false; Kinds(d, known); return true; }
        /// <summary>Notes a program makes about itself: names, texts and numbers, however nested.</summary>
        bool Notes(object v, int depth = 0) => depth < 20 && v switch { Dict d => d.Values.All(x => Notes(Plain(x)!, depth + 1)), Arr a => a.All(x => Notes(Plain(x)!, depth + 1)), _ => v is Name or Str or long or Real or bool };

        // ---------- the roles ----------

        void Trailers()
        {
            Dict a = _then.Trailer, b = _now.Trailer;
            if (!Exact(a.At("Root"), b.At("Root")) || a.At("Root") is not Ref) throw new No(Settings("Root"));
            if (!Exact(a.At("Encrypt"), b.At("Encrypt"))) throw new No(Settings("Encrypt"));
            if (_then.Get(a.At("ID")) is Arr { Count: > 0 } id && !(_now.Get(b.At("ID")) is Arr { Count: > 0 } now && Exact(id[0], now[0]))) throw new No(Settings("ID"));
            if (a.At("Info") == null && b.At("Info") == null) return;
            var (was, info) = Open(a.At("Info"), b.At("Info"), u => u.Holder == -1 && u.Key == "Info");
            if (info is not Dict y || was is not (null or Dict)) throw new No(Settings("Info"));
            var x = was as Dict ?? [];
            if (!Except(x, y, "ModDate", "Producer") || y.At("ModDate") is not (null or Str) || y.At("Producer") is not (null or Str)) throw new No(Settings("Info"));
            Meta |= !Except(x, y);
        }

        void Catalog()
        {
            var id = (Ref)_then.Trailer.At("Root")!;
            if (_then.Object(id.Num) is not Dict a || _now.Object(id.Num) is not Dict b) throw new No(Settings("Root"));
            if (_changed.Contains(id.Num))
            {
                if (New(id.Num) || !Used(id.Num, u => u.Holder == -1 && u.Key == "Root" || u.Key == "Data" && u.In?.ContainsKey("TransformMethod") == true)) throw new No("");
                Claim(id.Num);
                foreach (var k in a.Keys.Union(b.Keys))
                    if (k is not ("AcroForm" or "DSS" or "Extensions" or "Version" or "Metadata") && !(a.TryGetValue(k, out var v) && b.TryGetValue(k, out var w) && Exact(v, w)))
                        throw new No(k == "Pages" ? L.T("Pages were added, removed or moved") : Settings(k));
                if (!Exact(a.At("Version"), b.At("Version")) && !(b.At("Version") is Name { V: [>= '1' and <= '2', '.', >= '0' and <= '9'] and var after } && string.CompareOrdinal(after, (a.At("Version") as Name?)?.V ?? "") > 0)) throw new No(Settings("Version"));
            }
            Func<Use, bool> At(string key) => u => ReferenceEquals(u.In, a) && u.Key == key;
            if (a.ContainsKey("Extensions") || b.ContainsKey("Extensions"))
            {
                var (was, v) = Open(a.At("Extensions"), b.At("Extensions"), At("Extensions"));
                if (v is not Dict x || was is Dict old && old.Keys.Any(k => !x.ContainsKey(k))) throw new No(Settings("Extensions"));
                foreach (var (_, e) in x)
                    foreach (var one in Plain(e) is Arr several ? several : [e])
                        if (!Each(one is Ref ? Plain(one)! : one!, (k, y) => k switch { "Type" => y is Name { V: "DeveloperExtensions" }, "BaseVersion" => y is Name, "ExtensionLevel" => y is long, "URL" or "ExtensionRevision" => y is Str, _ => false })) throw new No(Settings("Extensions"));
            }
            if (a.ContainsKey("Metadata") || b.ContainsKey("Metadata"))
            {
                var (was, v) = Open(a.At("Metadata"), b.At("Metadata"), At("Metadata"));
                if (!ReferenceEquals(was, v) && !(was is Strm s && v is Strm t && (Exact(s, t) || Dates(s, t)))) throw new No(Settings("Metadata"));
            }
            if (a.ContainsKey("DSS") || b.ContainsKey("DSS")) Proofs(Open(a.At("DSS"), b.At("DSS"), At("DSS")));
            Form(a, b, At("AcroForm"));
        }

        /// <summary>XMP properties that say the same but for when and by which program the file was last written.</summary>
        bool Dates(Strm s, Strm t)
        {
            if (!Except(s.D, t.D, "Length", "Filter", "DecodeParms") || !Only(t.D, "Type", "Subtype", "Length", "Filter", "DecodeParms")) return false;
            SortedDictionary<string, string> Read(Doc d, Strm x)
            {
                using var r = XmlReader.Create(new MemoryStream(d.Decode(x)), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 10_000_000 });
                var o = new SortedDictionary<string, string>(StringComparer.Ordinal);
                void Walk(XElement e, string at, int depth)
                {
                    if (depth > 60) throw new XmlException("too deep");
                    void Put(string k, string v) { for (int i = 0; !o.TryAdd($"{k}#{i}", v); i++) { } }
                    foreach (var p in e.Attributes()) if (!p.IsNamespaceDeclaration && p.Name.LocalName is not "xmptk" && !Skip(p.Name)) Put($"{at}/{p.Name}", p.Value);
                    if (!e.HasElements) { if (e.Value.Trim().Length > 0) Put(at, e.Value.Trim()); }
                    else if (e.Nodes().OfType<XText>().Any(n => n.Value.Trim().Length > 0)) throw new XmlException("text between elements");
                    int li = 0;
                    foreach (var k in e.Elements()) if (!Skip(k.Name)) Walk(k, $"{at}/{k.Name}{(k.Name.LocalName == "li" ? li++ : "")}", depth + 1);
                }
                Walk(XDocument.Load(r).Root!, "", 0);
                return o;
            }
            static bool Skip(XName n) => (n.NamespaceName, n.LocalName) is ("http://ns.adobe.com/xap/1.0/", "ModifyDate" or "MetadataDate") or ("http://ns.adobe.com/pdf/1.3/", "Producer") or ("http://ns.adobe.com/xap/1.0/mm/", "InstanceID");
            try { if (!Read(_then, s).SequenceEqual(Read(_now, t))) return false; }
            catch (Exception ex) when (ex is XmlException or FormatException) { return false; }
            return Meta = true;
        }

        // ---- data for checking signatures later

        readonly HashSet<int> _data = [];

        void Proofs((object? Was, object? Is) dss)
        {
            if (dss.Is is not Dict b || dss.Was is not (null or Dict)) throw new No(Settings("DSS"));
            var a = dss.Was as Dict ?? [];
            if (!Only(b, "Type", "VRI", "Certs", "CRLs", "OCSPs") || b.TryGetValue("Type", out var t) && t is not Name { V: "DSS" } || a.Keys.Any(k => !b.ContainsKey(k))) throw new No(Settings("DSS"));
            foreach (var k in new[] { "Certs", "CRLs", "OCSPs" }) List(a, b, k);
            if (!b.ContainsKey("VRI")) return;
            var (was, v) = Open(a.At("VRI"), b.At("VRI"), u => ReferenceEquals(u.In, a) && u.Key == "VRI");
            if (v is not Dict all || was is not (null or Dict)) throw new No(Settings("DSS"));
            var before = was as Dict ?? [];
            if (before.Keys.Any(k => !all.ContainsKey(k))) throw new No(Settings("DSS"));
            foreach (var (k, one) in all)
            {
                if (k.Length != 40 || !k.All(char.IsAsciiHexDigit)) throw new No(Settings("DSS"));
                var (x, y) = Open(before.At(k), one, u => ReferenceEquals(u.In, before) && u.Key == k);
                if (y is not Dict e || x is not (null or Dict) || !Only(e, "Type", "Cert", "CRL", "OCSP", "TU", "TS") || e.At("Type") is not (null or Name { V: "VRI" }) || e.At("TU") is not (null or Str)) throw new No(Settings("DSS"));
                var old = x as Dict ?? [];
                if (old.Keys.Any(q => !e.ContainsKey(q))) throw new No(Settings("DSS"));
                foreach (var q in new[] { "Cert", "CRL", "OCSP" }) List(old, e, q);
                if (e.At("TS") is { } ts && !Exact(ts, old.At("TS"))) Piece(ts);
            }
            void List(Dict x, Dict y, string key)
            {
                if (!x.ContainsKey(key) && !y.ContainsKey(key)) return;
                var (p, q) = Open(x.At(key), y.At(key), u => ReferenceEquals(u.In, x) && u.Key == key);
                if (q is not Arr list || p is not (null or Arr)) throw new No(Settings("DSS"));
                var had = p as Arr ?? [];
                if (had.Any(o => !list.Contains(o))) throw new No(Settings("DSS"));
                foreach (var o in list) if (!had.Contains(o)) Piece(o);
            }
            void Piece(object? at)
            {
                if (at is not Ref r) throw new No(Settings("DSS"));
                if (!_changed.Contains(r.Num) || !_data.Add(r.Num)) return;
                if (!New(r.Num) || Gen(_now, r.Num) != r.Gen || _now.Object(r.Num) is not Strm s || !Only(s.D, "Length", "Filter", "DecodeParms")) throw new No(Settings("DSS"));
                try
                {
                    var der = _now.Decode(s);
                    AsnDecoder.ReadEncodedValue(der, AsnEncodingRules.BER, out _, out _, out int n);
                    if (der[0] != 0x30 || der.AsSpan(n).ContainsAnyExcept("\r\n\0"u8)) throw new No(Settings("DSS"));
                }
                catch (Exception ex) when (ex is FormatException or AsnContentException) { throw new No(Settings("DSS")); }
                Claim(r.Num);
                if (s.D.At("Length") is Ref len && _changed.Contains(len.Num)) Plain(len);
                Data = true;
            }
            Data |= !Exact(dss.Was, dss.Is);
        }

        // ---- further signatures

        /// <summary>Widget → (field it stands for, whether its look can be seen).</summary>
        readonly Dictionary<int, (Dict Widget, Seal? Own)> _widgets = [];

        void Form(Dict a, Dict b, Func<Use, bool> fine)
        {
            if (!a.ContainsKey("AcroForm") && !b.ContainsKey("AcroForm")) return;
            var (was, v) = Open(a.At("AcroForm"), b.At("AcroForm"), fine);
            if (v == null && was != null) throw new No(L.T("The form was removed after signing"));
            if (v is not Dict y || was is not (null or Dict)) throw new No(Settings("AcroForm"));
            var x = was as Dict ?? [];
            foreach (var k in x.Keys.Union(y.Keys))
            {
                if (k == "Fields" || Exact(x.At(k), y.At(k)) && x.ContainsKey(k) == y.ContainsKey(k)) continue;
                bool ok = k switch
                {
                    "SigFlags" => y.At(k) is long and >= 0 and <= 3 and var f && x.At(k) is null or long && (f & (x.At(k) is long g ? g : 0)) == (x.At(k) is long h ? h : 0),
                    // what goes with a new form; an old one could show its fields with it
                    "DA" => _fields.Count == 0 && y.At(k) is Str && !x.ContainsKey(k),
                    "DR" => _fields.Count == 0 && !x.ContainsKey(k) && Fonts(y.At(k)),
                    _ => false,
                };
                if (!ok) throw new No(Settings("AcroForm " + k));
            }
            var (p, q) = Open(x.At("Fields"), y.At("Fields"), u => ReferenceEquals(u.In, x) && u.Key == "Fields");
            if (q is not Arr list || p is not (null or Arr)) throw new No(Settings("AcroForm Fields"));
            var had = p as Arr ?? [];
            if (!Prefix(had, list)) throw new No(L.T("Form fields were rebuilt after signing: {0}", "Fields"));
            foreach (var f in _fields.Values) if (_changed.Contains(f.Id.Num) && !_claimed.Contains(f.Id.Num)) Fill(f);
            foreach (var f in list.Skip(had.Count)) Add(f);
        }

        /// <summary>The two fonts every program puts under these names, and nothing else.</summary>
        bool Fonts(object? dr)
        {
            object? Is(object? v) => Open(null, v, _ => false).Is;
            if (Is(dr) is not Dict d || !Only(d, "Font", "Encoding") || Is(d.At("Font")) is not Dict fonts) return false;
            foreach (var (k, v) in fonts)
                if (Is(v) is not Dict f || !Only(f, "Type", "Subtype", "BaseFont", "Name", "Encoding") || f.At("Subtype") is not Name { V: "Type1" } || (k, (f.At("BaseFont") as Name?)?.V) is not (("Helv", "Helvetica") or ("ZaDb", "ZapfDingbats")) || f.At("Encoding") is not (null or Name)) return false;
            return !d.ContainsKey("Encoding");
        }

        /// <summary>What a new signature field or its widget may say about itself; what it leads to is looked at apart from it.</summary>
        bool OfField(string key, object v) => key switch
        {
            "Type" => v is Name { V: "Annot" },
            "Subtype" => v is Name { V: "Widget" },
            "FT" => v is Name { V: "Sig" },
            "T" or "TU" or "TM" or "NM" or "M" or "DA" => v is Str,
            "F" or "Ff" => v is long,
            "Q" => v is >= 0L and <= 2L,
            "H" => v is Name { V: "N" or "I" or "O" or "P" or "T" },
            "Rect" => v is Arr { Count: 4 } && All(v, Number),
            "Border" => v is Arr { Count: 3 or 4 } a && a.Take(3).All(x => Number(Plain(x))) && a.Skip(3).All(x => All(Plain(x), Number)),
            "BS" => Each(v, (k, x) => k switch { "Type" => x is Name { V: "Border" }, "W" => Number(x), "S" => x is Name, "D" => All(x, Number), _ => false }),
            // colours and captions, no icons
            "MK" => Each(v, (k, x) => k switch { "R" or "TP" => x is long, "BC" or "BG" => All(x, Number), "CA" or "RC" or "AC" => x is Str, _ => false }),
            "Lock" => Each(v, (k, x) => Locks(k, x) || k == "Type" && x is Name { V: "SigFieldLock" }),
            _ => false,
        };
        bool Locks(string key, object v) => key switch { "Action" => v is Name { V: "All" or "Include" or "Exclude" }, "Fields" => All(v, x => x is Str), "P" => v is >= 1L and <= 3L, _ => false };

        /// <summary>A signature field that is new, with the widget in it or as its child.</summary>
        void Add(object? at)
        {
            var f = Fresh(at);
            if (_now.Get(f.At("FT")) is not Name { V: "Sig" }) throw new No(L.T("Form fields were added after signing"));
            if (f.ContainsKey("Parent") || _now.Get(f.At("T")) is not Str { Text: var name } || name.Contains('.') || _fields.Values.Any(o => o.Name == name || o.Name.StartsWith(name + "."))) throw new No(L.T("Form fields were rebuilt after signing: {0}", L.T("a signature")));
            var own = Value(f.At("V"));
            int num = ((Ref)at!).Num;
            if (f.At("Kids") is not { } kids) { Widget(num, f, own); return; }
            if (f.ContainsKey("AP") || f.ContainsKey("Rect") || Open(null, kids, _ => false).Is is not Arr { Count: 1 } one) throw new No(Other);
            var w = Fresh(one[0]);
            if (w.ContainsKey("T") || w.ContainsKey("V") || w.ContainsKey("FT") || w.ContainsKey("Kids") || w.At("Parent") is not Ref up || up != (Ref)at) throw new No(Other);
            Widget(((Ref)one[0]!).Num, w, own);
        }

        Dict Fresh(object? at)
        {
            if (at is not Ref r || !New(r.Num) || Gen(_now, r.Num) != r.Gen || _now.Object(r.Num) is not Dict d) throw new No(L.T("Form fields were added after signing"));
            Claim(r.Num);
            try { Kinds(d, OfField, "P", "V", "AP", "Parent", "Kids"); } catch (No) { throw new No(L.T("Form fields were added after signing")); }
            return d;
        }

        /// <summary>An empty signature field that was there got its signature.</summary>
        void Fill(Old f)
        {
            if (f.Kind != "Sig" || f.Filled || f.D.ContainsKey("V") || _now.Object(f.Id.Num) is not Dict d || Gen(_now, f.Id.Num) != Gen(_then, f.Id.Num)) throw new No("");
            if (!Except(f.D, d, "V", "AP", "M") || d.At("M") is not (null or Str) || !Used(f.Id.Num, Places)) throw new No("");
            if (Locked(_then, f.Name)) throw new No(L.T("A field that a signature had locked was signed afterwards: {0}", Quoted(f.Name)));
            Claim(f.Id.Num);
            var own = Value(d.At("V"));
            if (_then.Get(f.D.At("Kids")) is not Arr kids) { Widget(f.Id.Num, d, own, f.D); return; }
            if (d.ContainsKey("AP") || kids is not [Ref only] || !_fields.TryGetValue(only.Num, out var w) || w.D.ContainsKey("T")) throw new No("");
            if (!_changed.Contains(only.Num)) return;
            if (_now.Object(only.Num) is not Dict e || !Except(w.D, e, "AP", "M") || !Used(only.Num, Places)) throw new No("");
            Claim(only.Num);
            Widget(only.Num, e, own, w.D);
        }

        /// <summary>Where a field may be mentioned: in the lists it belongs to, by its parts, and in the tags.</summary>
        bool Places(Use u) => u.Key switch
        {
            "" => _fieldLists.Contains(u.Holder) || _markLists.Contains(u.Holder),
            "Fields" => ReferenceEquals(u.In, _then.DictAt(_then.Root.At("AcroForm"))),
            "Kids" or "Parent" => u.In != null && _fields.TryGetValue(u.Holder, out var f) && ReferenceEquals(f.D, u.In),
            "Annots" => u.In != null && _pageDicts.Contains(u.In),
            "Obj" => u.In?.At("Type") is Name { V: "OBJR" },
            _ => false,
        };

        /// <summary>What a signature may say besides its bytes.</summary>
        bool OfValue(string key, object v) => key switch
        {
            "Type" => v is Name { V: "Sig" or "DocTimeStamp" },
            "Filter" or "SubFilter" or "Prop_AuthType" => v is Name,
            "Name" or "M" or "Location" or "Reason" or "ContactInfo" => v is Str,
            "ByteRange" or "Changes" => All(v, x => x is long),
            "R" or "V" or "Prop_AuthTime" => v is long,
            "Cert" => v is Str || All(v, x => x is Str),
            "Prop_Build" => v is Dict && Notes(v),
            "Reference" => v is Arr refs && refs.All(x => Plain(x) is Dict d && Refers(d)),
            _ => false,
        };

        /// <summary>What the signer locks with it. "Data" leads to the signed document itself, which is as it was.</summary>
        bool Refers(Dict d)
        {
            if (d.TryGetValue("Data", out var at) && !(at is Ref r && r == (_then.Trailer.At("Root") as Ref?))) return false;
            Kinds(d, (k, v) => k switch
            {
                "Type" => v is Name { V: "SigRef" },
                "TransformMethod" => v is Name { V: "DocMDP" or "FieldMDP" },
                "TransformParams" => Each(v, (q, x) => Locks(q, x) || q == "Type" && x is Name { V: "TransformParams" } || q == "V" && x is Name),
                "DigestMethod" => v is Name, "DigestValue" => v is Str, "DigestLocation" => All(v, x => x is long),
                _ => false,
            }, "Data");
            return true;
        }

        /// <summary>The signature in a field: one of those found in this file, which holds itself.</summary>
        Seal Value(object? at)
        {
            if (Open(null, at, _ => false).Is is not Dict v) throw new No(L.T("Form fields were added after signing"));
            var own = v.At("Contents") is Str c && c.From >= _from ? _all.FirstOrDefault(s => s.From == c.From && s.To == c.To) : null;
            if (own is not { Intact: true }) throw new No(L.T("A signature was added later that doesn't hold itself"));
            Kinds(v, OfValue, "Contents");
            Signed++;
            if (!own.Clock) People++;
            return own;
        }

        void Widget(int num, Dict w, Seal own, Dict? old = null)
        {
            bool drawn = w.ContainsKey("AP") && !(old != null && Exact(old.At("AP"), w.At("AP")));
            if (drawn)
            {
                // only the usual look, a stream: a dictionary with more in it could mean something elsewhere
                if (Open(null, w.At("AP"), _ => false).Is is not Dict ap || !Only(ap, "N") || ap.At("N") is not Ref n || _now.Object(n.Num) is not Strm { D: var look } || look.At("Subtype") is not Name { V: "Form" }) throw new No(Other);
                Take(n);
            }
            if (old == null && w.ContainsKey("Subtype") && w.At("Subtype") is not Name { V: "Widget" }) throw new No(Other);
            _widgets[num] = (w, drawn && !Tiny(w.At("Rect")) ? own : null);
            if (old != null) Look(num, _pages.FindIndex(p => _then.Get(p.D.At("Annots")) is Arr a && a.OfType<Ref>().Any(r => r.Num == num)));
        }

        /// <summary>No room to show anything. What isn't plainly so counts as something to see.</summary>
        static bool Tiny(object? rect)
        {
            if (rect == null) return true;
            if (rect is not Arr { Count: 4 } a) return false;
            var n = a.Select(v => v switch { long l => l, Real r when double.TryParse(r.Text, System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var d) => d, _ => double.NaN }).ToArray();
            return Math.Abs(n[2] - n[0]) <= .5 || Math.Abs(n[3] - n[1]) <= .5;
        }

        readonly HashSet<int> _shown = [];

        void Look(int num, int page)
        {
            if (!_shown.Add(num)) throw new No(L.T("Page {0} was changed", page + 1));
            if (_widgets[num].Own is not { } own) return;
            Drawn.Add((page, own));
        }

        /// <summary>The pages: as they were, but for new signature widgets at the end of their list.</summary>
        void Boxes()
        {
            for (int i = 0; i < _pages.Count; i++)
            {
                var (id, a) = _pages[i];
                var b = a;
                if (_changed.Contains(id.Num))
                {
                    if (_now.Object(id.Num) is not Dict d || Gen(_now, id.Num) != Gen(_then, id.Num) || !Except(a, d, "Annots") || !Used(id.Num, Leads)) throw new No(L.T("Page {0} was changed", i + 1));
                    Claim(id.Num);
                    b = d;
                }
                else if (!(a.At("Annots") is Ref l && _changed.Contains(l.Num))) continue;
                int on = i;
                var (was, v) = Open(a.At("Annots"), b.At("Annots"), u => ReferenceEquals(u.In, a) && u.Key == "Annots");
                if (was is not (null or Arr) || v is not Arr list) throw new No(L.T("Page {0} was changed", i + 1));
                var had = was as Arr ?? [];
                if (!Prefix(had, list)) throw new No("");
                foreach (var x in list.Skip(had.Count))
                {
                    if (x is not Ref r || !New(r.Num) || !_widgets.TryGetValue(r.Num, out var w)) throw new No("");
                    if (w.Widget.At("Subtype") is not Name { V: "Widget" } || w.Widget.TryGetValue("P", out var p) && !(p is Ref home && home == id)) throw new No(L.T("Page {0} was changed", i + 1));
                    Look(r.Num, on);
                }
            }
            foreach (var (num, w) in _widgets)
                if (!_shown.Contains(num) && w.Widget.TryGetValue("P", out var p) && !(p is Ref r && _pages.Any(x => x.Id == r))) throw new No(Other);
        }

        /// <summary>Where a page may be mentioned: in the tree, by what lies on it, and as the target of links and tags.</summary>
        bool Leads(Use u) => u.Key switch
        {
            "Kids" => u.In != null && _nodes.Contains(u.In),
            "" => u.First || _then.Sections.Count > 0 && _nodes.Any(n => n.At("Kids") is Ref k && k.Num == u.Holder),
            "P" or "Pg" => u.In != null && !_nodes.Contains(u.In),
            "Data" => u.In?.ContainsKey("TransformMethod") == true,
            _ => u.First, // [page /Fit]: a destination, under whatever name
        };

        // ---------- saying what it was ----------

        /// <summary>For people: what kind of thing was changed. The verdict doesn't depend on it.</summary>
        void Explain()
        {
            foreach (int n in _changed.Where(n => !New(n)).Order())
            {
                int page = _pages.FindIndex(p => p.Id.Num == n);
                if (_nodeIds.Contains(n)) Bad.Add(L.T("Pages were added, removed or moved"));
                else if (_fields.TryGetValue(n, out var f))
                {
                    var d = _now.Object(n) as Dict;
                    if (f.Kind == "Sig") { if (f.Filled) Bad.Add(L.T("A signature that was there has been changed")); else if (d?.ContainsKey("V") != true) Bad.Add(L.T("Form fields were rebuilt after signing: {0}", Quoted(f.Name))); }
                    else if (d != null && Except(f.D, d, "V", "AP", "AS", "M", "MK", "I", "RV")) Filled.Add(Quoted(f.Name));
                    else Bad.Add(L.T("Form fields were rebuilt after signing: {0}", Quoted(f.Name)));
                }
                else if (_marks.Contains(n)) Comments++;
                else if (page >= 0 && _now.Object(n) is Dict now)
                {
                    if (!Except(_pages[page].D, now, "Annots")) Bad.Add(L.T("Page {0} was changed", page + 1));
                    else Lists(_pages[page].D.At("Annots"), now.At("Annots"));
                }
                else if (_markLists.Contains(n)) Lists(new Ref(n, 0), new Ref(n, 0));
                else if (_pages.FindIndex(p => p.D.Values.Any(v => v is Ref r && r.Num == n || v is Arr a && a.Contains(new Ref(n, 0)))) is >= 0 and var on) Bad.Add(L.T("Page {0} was changed", on + 1));
            }
            void Lists(object? a, object? b)
            {
                Arr x = _then.Get(a) as Arr ?? [], y = _now.Get(b) as Arr ?? [];
                Comments += x.Count(v => !y.Contains(v));
                foreach (var v in y.Where(v => !x.Contains(v)))
                    if (_now.Get(v) is not Dict d || d.At("Subtype") is not Name { V: "Widget" }) Comments++;
                    else if (_now.Get(d.At("FT")) is not Name { V: "Sig" }) Bad.Add(L.T("Form fields were added after signing"));
            }
        }
    }
}
