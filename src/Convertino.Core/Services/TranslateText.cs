using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <summary>How an engine wants inline formatting marked: HTML it understands, strict XML, or bare numbers for a language model.</summary>
public enum TagStyle { Plain, Html, Xml }

/// <summary>A language of an engine. <paramref name="Code"/> in our spelling (<see cref="Languages.Norm"/>).</summary>
public sealed record Tongue(string Code, string Name, bool Source = true, bool Target = true);

/// <summary>One translation engine, wherever it runs.</summary>
public interface ITranslator
{
    string Id { get; }
    /// <summary>Whom the text goes to: "Google", "DeepL", the host of a server. Shown before anything is sent.</summary>
    string Company { get; }
    /// <summary>The text leaves this computer and the local network.</summary>
    bool Online { get; }
    TagStyle Tags { get; }
    /// <summary>Most texts and characters in one request, and how many requests at a time.</summary>
    (int Items, int Chars, int Parallel) Limits { get; }
    /// <summary>Finds out by itself what language a text is in.</summary>
    bool Detects => true;
    /// <summary>Part of the cache key: another model or server gives other words.</summary>
    string Key => Id;
    /// <summary>What has to be asked of the server before the first text. Opening an engine sends nothing yet: the user may still say no.</summary>
    Task Ready(CancellationToken ct) => Task.CompletedTask;
    /// <summary>Repeats addresses, codes and numbers by itself; for the others they are marked.</summary>
    bool Careful => false;
    /// <summary>It answered, but some of this text may be missing in the answer.</summary>
    bool Doubts(string text) => false;
    /// <param name="from">Null: the engine finds out.</param>
    Task<(IReadOnlyList<string> Texts, string? From)> Translate(IReadOnlyList<string> texts, string? from, string to, CancellationToken ct);
    Task<IReadOnlyList<Tongue>> Languages(CancellationToken ct);
}

/// <summary>An element around text (a link, a span). The same object twice in a row is one element.</summary>
/// <param name="Must">Means something, like a link: if the engine loses it the paragraph is translated bit by bit instead.</param>
public sealed record Wrap(object Source, bool Must = false);

/// <summary>What a stretch of text looks like: the elements it is in, and the run's own properties.</summary>
/// <param name="Keep">Like <see cref="Wrap.Must"/>, for a link that is a property of the run.</param>
public sealed record Look(string Key, IReadOnlyList<Wrap> Path, object? Data = null, bool Keep = false)
{
    public static readonly Look None = new("", []);
    public bool Must => Keep || Path.Any(p => p.Must);
}

/// <summary>Text in one look, or something that isn't text and only has a place in it (a picture, a footnote mark, a line break).</summary>
/// <param name="Show">What an atom says, for code and names that aren't translated: the engine sees the words, and what it makes of them is dropped.</param>
public readonly record struct Piece(string Text, Look Look, object? Atom = null, string? Show = null);

/// <summary>A paragraph, cell or subtitle: what is translated as one. <paramref name="put"/> always gets it back, translated or as it was.</summary>
public sealed class Segment(List<Piece> pieces, Action<IReadOnlyList<Piece>> put)
{
    public List<Piece> Pieces { get; } = pieces;
    public Action<IReadOnlyList<Piece>> Put { get; } = put;
    public string Text => string.Concat(Pieces.Select(p => p.Text));
    /// <summary>In how many places it stands (cells of a big sheet share one).</summary>
    public int Times { get; set; } = 1;

    public static Segment Plain(string text, Action<string> put) => new([new(text, Look.None)], p => put(string.Concat(p.Select(x => x.Text))));
}

/// <summary>
/// Segments in, translated segments out: marks the formatting with numbered tags, packs what an engine takes at once, asks for
/// every repeated text once, and puts the formatting back, also when the engine loses some of it.
/// </summary>
public sealed class TextTranslator(ITranslator engine, string? from, string to)
{
    // kept while the app runs, never on disk: the same file to another format, the same header on every page
    static readonly ConcurrentDictionary<(string Engine, string From, string To, string Text), string> Cache = new();
    // this file's own, which nothing clears while it is being worked on
    readonly ConcurrentDictionary<string, string> _answers = new();

    public string? From { get; private set; } = from;
    public int Done { get; private set; }
    /// <summary>Paragraphs the engine had no words for, left as they were.</summary>
    public int Kept { get; private set; }
    /// <summary>Paragraphs that came back, but maybe not all of them.</summary>
    public int Doubtful { get; private set; }

    /// <summary>An address or a code in the text: an atom on the way, text again in the end.</summary>
    sealed record Verbatim(string Text);

    static List<Piece> Marked(IEnumerable<Piece> pieces, bool numbers) => [.. pieces.SelectMany(x =>
    {
        var found = x.Atom == null ? Exact.Find(x.Text, numbers) : [];
        if (found.Count == 0) return (IEnumerable<Piece>)[x];
        var r = new List<Piece>();
        int at = 0;
        foreach (var (from, n) in found)
        {
            if (from > at) r.Add(x with { Text = x.Text[at..from] });
            r.Add(new("", x.Look, new Verbatim(x.Text.Substring(from, n)), x.Text.Substring(from, n)));
            at = from + n;
        }
        if (at < x.Text.Length) r.Add(x with { Text = x.Text[at..] });
        return r;
    })];
    static string Words(IEnumerable<Piece> pieces) => string.Concat(pieces.Select(x => x.Atom is Verbatim v ? v.Text : x.Atom != null ? " " : x.Text));

    /// <summary>One request's worth of a paragraph, and what its tags stand for.</summary>
    sealed class Part
    {
        public required List<Piece> Pieces;
        public string Markup = "";
        public readonly List<Look> Looks = [];
        public readonly Dictionary<int, Piece> Atoms = [];
        public Look Base = Look.None;
        public List<Piece>? Result;
        /// <summary>The next part goes on in the middle of a word.</summary>
        public bool Torn;
        /// <summary>Part of it stayed untranslated.</summary>
        public bool Kept;
    }

    static readonly Regex Address = new(@"^\S*(://|www\.|@)\S*$|^\S+\.(com|net|org|io|az|ru|tr|uk|de|eu|info|biz)(/\S*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Japanese goes on right after an address
    static bool Link(string w) => Address.IsMatch(w) && !w.Any(Languages.Wide);

    /// <summary>Anything to translate here? Not in numbers, codes like "AB-123", web and mail addresses.</summary>
    public static bool Worth(string s)
    {
        s = s.Trim();
        int letters = s.Count(char.IsLetter);
        if (letters == 0) return false;
        if (s.Contains(' ')) return !s.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => !w.Any(char.IsLetter) || Link(w));
        return !Link(s) && !(s.Any(char.IsDigit) && letters <= 6 && s.All(c => c < 128)) && (letters > 1 || s.Length == 1 && s[0] > 0x2E80);
    }

    Func<string, bool> _leave = _ => false;

    /// <summary>Look at the texts first: what language they are in, when nobody said (for an engine that has to be told), and whether there is anything to do.</summary>
    public void Settle(IReadOnlyList<Segment> segments)
    {
        if (From != null) { if (Languages.Same(From, to) && !(From != to && engine.Detects)) throw new AlreadyThere(Languages.Name(to)); return; }
        var (main, foreign) = Source(segments);
        if (main != null && Languages.Same(main, to) && foreign == null) throw new AlreadyThere(Languages.Name(to));
        var source = main != null && Languages.Same(main, to) ? foreign : main;
        // a page in two languages: what is in the wanted one already stays, unless the two are too close to tell apart
        if (source != null && !Close(source, to)) _leave = s => s.Count(char.IsLetter) >= 40 && Languages.Guess(s) is { } g && Languages.Same(g, to);
        if (!engine.Detects) From = source ?? throw new InvalidDataException(L.En("Couldn't tell what language this is in; choose it"));
    }

    /// <summary>What a text is in, going by its own words.</summary>
    public static string? Sniff(IReadOnlyList<Segment> segments) => Source(segments).Main;

    public async Task Run(IReadOnlyList<Segment> segments, Action<double> report, CancellationToken ct)
    {
        var work = new List<(Segment S, List<Piece> Head, List<Part> Parts, List<Piece> Tail)>();
        foreach (var s in segments)
        {
            var text = s.Text;
            if (!Worth(text) || _leave(text)) { s.Put(s.Pieces); continue; }
            var (head, core, tail) = Trim(Joined(s.Pieces));
            var parts = Split(core, 1800).Select(p => new Part { Pieces = engine.Careful ? p.Pieces : Marked(p.Pieces, false), Torn = p.Torn }).ToList();
            foreach (var p in parts) Mark(p);
            work.Add((s, head, parts, tail));
        }
        var all = work.SelectMany(w => w.Parts).ToList();
        long total = Math.Max(1, all.Sum(p => (long)p.Markup.Length));
        var asked = all.Where(p => p.Pieces.Any(x => Worth(x.Text)) || Worth(string.Concat(p.Pieces.Select(x => x.Text)))).ToHashSet();
        await Ask([.. asked.Select(p => p.Markup)], d => report(d * .97), ct);
        // what came back without something that matters is asked for again, piece by piece
        var broken = new List<Part>();
        foreach (var p in all) if (Cached(p.Markup) is not { } answer) (p.Result, p.Kept) = (p.Pieces, asked.Contains(p)); else if ((p.Result = Read(p, answer)) == null) broken.Add(p);
        if (broken.Count > 0)
        {
            await Ask([.. broken.SelectMany(p => p.Pieces).Where(x => x.Atom == null && Worth(x.Text)).Select(x => Escape(x.Text.Trim()))], _ => { }, ct);
            foreach (var p in broken)
                p.Result = [.. p.Pieces.Select(x =>
                {
                    if (x.Atom != null || !Worth(x.Text)) return x;
                    if (Cached(Escape(x.Text.Trim())) is not { } a) { p.Kept = true; return x; }
                    return x with { Text = x.Text[..(x.Text.Length - x.Text.TrimStart().Length)] + Clean(TagRx().Replace(a, ""), p).Trim() + x.Text[x.Text.TrimEnd().Length..] };
                })];
        }
        // a number that came back as another one: asked again with the numbers marked, and if that doesn't help left alone
        var wrong = asked.Where(p => !p.Kept && !Exact.Same(Words(p.Pieces), Words(p.Result!))).Select(p => (Old: p, New: new Part { Pieces = Marked(p.Pieces, true) })).ToList();
        if (wrong.Count > 0)
        {
            foreach (var (_, p) in wrong) Mark(p);
            await Ask([.. wrong.Select(w => w.New.Markup)], _ => { }, ct);
            foreach (var (old, p) in wrong)
                if (Cached(p.Markup) is { } answer && Read(p, answer) is { } r && Exact.Same(Words(p.Pieces), Words(r))) old.Result = r;
                else (old.Result, old.Kept) = (old.Pieces, true);
        }
        foreach (var (s, head, parts, tail) in work)
        {
            ct.ThrowIfCancellationRequested();
            var r = new List<Piece>(head);
            for (int i = 0; i < parts.Count; i++)
            {
                if (i > 0 && !parts[i - 1].Torn && !Languages.Unspaced(to)) r.Add(new(" ", parts[i].Base));
                r.AddRange(parts[i].Result!);
            }
            r.AddRange(tail);
            s.Put(Joined([.. r.Select(x => x.Atom is Verbatim v ? new Piece(Exact.Western(v.Text, to), x.Look) : x)]));
            if (parts.Any(p => p.Kept)) Kept += s.Times;
            else if (parts.Any(p => engine.Doubts(p.Markup))) Doubtful += s.Times;
            Done += s.Times;
        }
        report(1);
    }

    /// <summary>The language of most of it, and the biggest other one with at least a fifth of the letters.</summary>
    static (string? Main, string? Other) Source(IReadOnlyList<Segment> segments)
    {
        var by = new Dictionary<string, int>();
        var sample = new StringBuilder();
        int seen = 0;
        foreach (var s in segments)
        {
            var t = s.Text;
            int n = t.Count(char.IsLetter);
            if (n == 0) continue;
            if (sample.Length < 20_000) sample.Append(t).Append(' ');
            if (n < 40 || seen > 400_000) continue;
            seen += n;
            if (Languages.Guess(t) is { } g) by[g] = by.GetValueOrDefault(g) + n * Math.Min(s.Times, 1000);
        }
        var whole = Languages.Guess(sample.ToString());
        var main = by.Count > 0 && by.Values.Sum() > sample.Length / 4 ? by.MaxBy(x => x.Value).Key : whole;
        var other = by.Where(x => main != null && !Languages.Same(x.Key, main) && !Close(x.Key, main) && x.Value * 5 >= by.Values.Sum()).OrderByDescending(x => x.Value).Select(x => x.Key).FirstOrDefault();
        return (main, other);
    }

    /// <summary>Neighbours that a few words don't tell apart.</summary>
    static bool Close(string a, string b)
    {
        string[][] near = [["uk", "be", "ru", "bg", "mk", "sr"], ["hr", "bs", "sl", "sr"], ["id", "ms"], ["da", "nb", "sv"], ["cs", "sk", "pl", "sl"], ["pt", "gl", "es", "ca"], ["az", "tr"], ["de", "nl", "af"], ["zh-Hans", "zh-Hant"], ["fi", "et"], ["hi", "mr"], ["ar", "fa", "ur", "ug"], ["kk", "ky", "tt"]];
        a = Languages.Base(a); b = Languages.Base(b);
        return near.Any(g => g.Contains(a) && g.Contains(b));
    }

    // ---------- requests ----------

    (string, string, string, string) CacheKey(string markup) => (engine.Key, From ?? "", to, markup);
    string? Cached(string markup) => _answers.TryGetValue(markup, out var a) ? a : Cache.TryGetValue(CacheKey(markup), out a) ? _answers[markup] = a : null;
    bool Blank(string answer) => string.IsNullOrWhiteSpace(Clean(TagRx().Replace(answer, "")));

    async Task Ask(List<string> texts, Action<double> report, CancellationToken ct)
    {
        if (Cache.Count > 50_000) Cache.Clear();
        await Once(texts, report, ct);
        // nothing came back for a text that says something: once more, and then it stays as it was
        if (texts.Any(t => Cached(t) == null)) await Once(texts, _ => { }, ct);
    }

    async Task Once(List<string> texts, Action<double> report, CancellationToken ct)
    {
        long total = Math.Max(1, texts.Sum(t => (long)t.Length)), done = 0;
        var need = texts.Distinct().Where(t => Cached(t) == null).ToList();
        done = total - Math.Min(total, need.Sum(t => (long)t.Length));
        report((double)done / total);
        var (items, chars, parallel) = engine.Limits;
        var batches = new List<List<string>>();
        int size = 0;
        foreach (var t in need)
        {
            if (batches.Count == 0 || batches[^1].Count >= items || size + t.Length > chars) { batches.Add([]); size = 0; }
            batches[^1].Add(t);
            size += t.Length;
        }
        await Parallel.ForEachAsync(batches, new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = ct }, async (b, token) =>
        {
            var (answer, found) = await engine.Translate(b, From, to, token);
            if (answer.Count != b.Count) throw new InvalidDataException(L.En("{0} answered with something else than a translation", engine.Company));
            for (int i = 0; i < b.Count; i++) if (!Blank(answer[i])) { _answers[b[i]] = answer[i]; if (!engine.Doubts(b[i])) Cache[CacheKey(b[i])] = answer[i]; }
            if (found != null) lock (Detected) Detected[found] = Detected.GetValueOrDefault(found) + b.Sum(x => x.Length);
            report((double)Interlocked.Add(ref done, b.Sum(x => (long)x.Length)) / total);
        });
    }

    /// <summary>What the engine took the texts for, by letters.</summary>
    public Dictionary<string, int> Detected { get; } = [];
    public string? Heard => From ?? (Detected.Count > 0 ? Detected.MaxBy(d => d.Value).Key : null);

    // ---------- pieces ----------

    /// <summary>Neighbours in the same look become one: Word cuts a sentence into runs for no visible reason.</summary>
    static List<Piece> Joined(IReadOnlyList<Piece> pieces)
    {
        var r = new List<Piece>(pieces.Count);
        foreach (var p in pieces)
        {
            if (p.Atom == null && p.Text.Length == 0) continue;
            if (p.Atom == null && r.Count > 0 && r[^1].Atom == null && r[^1].Look.Key == p.Look.Key && SamePath(r[^1].Look, p.Look)) r[^1] = r[^1] with { Text = r[^1].Text + p.Text };
            else r.Add(p);
        }
        // a lone space in another look belongs to its neighbour
        for (int i = 1; i < r.Count; i++)
            if (r[i].Atom == null && r[i - 1].Atom == null && string.IsNullOrWhiteSpace(r[i].Text) && SamePath(r[i].Look, r[i - 1].Look))
            {
                r[i - 1] = r[i - 1] with { Text = r[i - 1].Text + r[i].Text };
                r.RemoveAt(i--);
                if (i >= 0 && i + 1 < r.Count && r[i + 1].Atom == null && r[i].Atom == null && r[i].Look.Key == r[i + 1].Look.Key && SamePath(r[i].Look, r[i + 1].Look)) { r[i] = r[i] with { Text = r[i].Text + r[i + 1].Text }; r.RemoveAt(i + 1); }
            }
        return r;
    }

    static bool SamePath(Look a, Look b) => a.Path.Count == b.Path.Count && a.Path.Zip(b.Path).All(p => ReferenceEquals(p.First.Source, p.Second.Source));

    /// <summary>How much of a text's start (or end) is spaces and emoji.</summary>
    static int Edge(string s, bool end)
    {
        bool Bare(int i) => char.IsWhiteSpace(s[i]) || s[i] is '\uFE0F' or '\u200D' || char.IsSurrogate(s[i]) && CharUnicodeInfo.GetUnicodeCategory(s, char.IsLowSurrogate(s[i]) && i > 0 ? i - 1 : i) is UnicodeCategory.OtherSymbol or UnicodeCategory.ModifierSymbol;
        int n = 0;
        while (n < s.Length && Bare(end ? s.Length - 1 - n : n)) n++;
        return n;
    }

    /// <summary>Spaces and pictures at either end are none of the engine's business.</summary>
    static (List<Piece> Head, List<Piece> Core, List<Piece> Tail) Trim(List<Piece> p)
    {
        List<Piece> head = [], tail = [];
        while (p.Count > 0 && (p[0].Atom != null || Edge(p[0].Text, false) == p[0].Text.Length)) { head.Add(p[0]); p.RemoveAt(0); }
        while (p.Count > 0 && (p[^1].Atom != null || Edge(p[^1].Text, true) == p[^1].Text.Length)) { tail.Insert(0, p[^1]); p.RemoveAt(p.Count - 1); }
        if (p.Count == 0) return (head, p, tail);
        var a = p[0].Text[Edge(p[0].Text, false)..];
        if (a.Length < p[0].Text.Length) { head.Add(p[0] with { Text = p[0].Text[..^a.Length] }); p[0] = p[0] with { Text = a }; }
        var z = p[^1].Text[..^Edge(p[^1].Text, true)];
        if (z.Length < p[^1].Text.Length) { tail.Insert(0, p[^1] with { Text = p[^1].Text[z.Length..] }); p[^1] = p[^1] with { Text = z }; }
        return (head, p, tail);
    }

    /// <summary>A paragraph longer than an engine likes, cut after sentences (or, failing that, words).</summary>
    static List<(List<Piece> Pieces, bool Torn)> Split(List<Piece> p, int max)
    {
        var r = new List<(List<Piece>, bool)>();
        while (p.Sum(x => x.Text.Length) > max)
        {
            var text = string.Concat(p.Select(x => x.Text));
            int cut = -1;
            for (int i = max - 1; i > max / 3 && cut < 0; i--) if (Sentences.EndsAt(text, i)) cut = i + 1;
            for (int i = max - 1; i > max / 3 && cut < 0; i--) if (text[i] == ' ') cut = i + 1;
            bool torn = cut < 0;
            if (torn) cut = char.IsLowSurrogate(text[max]) ? max - 1 : max;
            var first = new List<Piece>();
            int left = cut;
            while (left > 0)
            {
                var x = p[0];
                if (x.Atom != null || x.Text.Length <= left) { first.Add(x); left -= x.Text.Length; p.RemoveAt(0); continue; }
                first.Add(x with { Text = x.Text[..left] });
                p[0] = x with { Text = x.Text[left..] };
                left = 0;
            }
            // a cut beside a space may leave a piece with nothing in it
            for (; first.Count > 0 && first[^1].Atom == null; first.RemoveAt(first.Count - 1))
                if ((first[^1] = first[^1] with { Text = first[^1].Text.TrimEnd() }).Text.Length > 0) break;
            for (; p.Count > 0 && p[0].Atom == null; p.RemoveAt(0))
                if ((p[0] = p[0] with { Text = p[0].Text.TrimStart() }).Text.Length > 0) break;
            if (first.Count > 0) r.Add((first, torn));
        }
        if (p.Count > 0) r.Add((p, false));
        return r;
    }

    // ---------- tags ----------

    string Escape(string s) => engine.Tags == TagStyle.Plain ? PlainTag.Replace(s, m => "‹" + m.Value[1..^1] + "›") : s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
    string Clean(string s, Part? p = null)
    {
        s = Regex.Replace(engine.Tags == TagStyle.Plain ? s : WebUtility.HtmlDecode(s), @"[\r\n\t\v\f]+ *", " ");
        // a "<1>" the author wrote, which Escape kept apart from ours
        return p != null && engine.Tags == TagStyle.Plain && p.Pieces.Any(x => PlainTag.IsMatch(x.Text)) ? Regex.Replace(s, @"‹(\s*/?\s*\d{1,3}\s*/?\s*)›", "<$1>") : s;
    }

    /// <summary>The look most of the text has goes unmarked; every other one is a numbered pair of tags, an atom a single one.</summary>
    void Mark(Part p)
    {
        var looks = new List<(Look Look, int Letters)>();
        foreach (var x in p.Pieces.Where(x => x.Atom == null))
        {
            int i = looks.FindIndex(l => l.Look.Key == x.Look.Key && SamePath(l.Look, x.Look)), n = x.Text.Count(char.IsLetterOrDigit);
            if (i < 0) looks.Add((x.Look, n)); else looks[i] = (looks[i].Look, looks[i].Letters + n);
        }
        if (looks.Count > 0) p.Base = looks.MaxBy(l => l.Letters).Look;
        var sb = new StringBuilder();
        foreach (var x in p.Pieces)
        {
            if (x.Atom != null) { int n = p.Looks.Count; p.Looks.Add(Look.None); p.Atoms[n + 1] = x; sb.Append(x.Show is { Length: > 0 and < 100 } show ? Tagged(n + 1, Escape(show)) : engine.Tags switch { TagStyle.Html => $"<img id=\"g{n + 1}\">", TagStyle.Xml => $"<x{n + 1}/>", _ => $"<{n + 1}/>" }); continue; }
            // several bits in the same other look each get a number of their own, so they can change places
            if (x.Look.Key == p.Base.Key && SamePath(x.Look, p.Base)) { sb.Append(Escape(x.Text)); continue; }
            var (a, body, z) = (x.Text[..(x.Text.Length - x.Text.TrimStart().Length)], x.Text.Trim(), x.Text[x.Text.TrimEnd().Length..]);
            p.Looks.Add(x.Look);
            int id = p.Looks.Count;
            sb.Append(a).Append(Tagged(id, Escape(body))).Append(z);
        }
        p.Markup = sb.ToString();
        string Tagged(int id, string body) => engine.Tags switch { TagStyle.Html => $"<span id=\"g{id}\">{body}</span>", TagStyle.Xml => $"<g{id}>{body}</g{id}>", _ => $"<{id}>{body}</{id}>" };
    }

    Regex TagRx() => engine.Tags switch { TagStyle.Html => HtmlTag, TagStyle.Xml => XmlTag, _ => PlainTag };
    static readonly Regex PlainTag = new(@"<\s*(?<c>/?)\s*(?<n>\d{1,3})\s*(?<e>/?)\s*>", RegexOptions.CultureInvariant);
    static readonly Regex XmlTag = new(@"<(?<c>/?)[gx](?<n>\d{1,3})\s*(?<e>/?)>", RegexOptions.CultureInvariant);
    static readonly Regex HtmlTag = new(@"<(?<c>/?)(?<t>[a-zA-Z]+)(?:[^>]*?\bid\s*=\s*[""']?\s*g(?<n>\d{1,3})\b)?[^>]*?(?<e>/?)>", RegexOptions.CultureInvariant);

    /// <summary>The answer back in looks and atoms, or null when a link got lost.</summary>
    List<Piece>? Read(Part p, string answer)
    {
        var r = new List<Piece>();
        var open = new List<int>();
        var used = new HashSet<int>();
        var atoms = p.Atoms;
        var said = new Dictionary<int, string>();
        int at = 0;
        void Text(string s)
        {
            s = Clean(s, p);
            if (s.Length == 0) return;
            if (open.FirstOrDefault(atoms.ContainsKey) is > 0 and var shown) { said[shown] = said.GetValueOrDefault(shown) + s; return; }
            var look = open.Count > 0 ? p.Looks[open[^1] - 1] : p.Base;
            if (open.Count > 0) used.Add(open[^1]);
            r.Add(new(s, look));
        }
        foreach (Match m in TagRx().Matches(answer))
        {
            Text(answer[at..m.Index]);
            at = m.Index + m.Length;
            int n = m.Groups["n"].Success ? int.Parse(m.Groups["n"].Value) : 0;
            bool close = m.Groups["c"].Length > 0;
            if (!close && atoms.TryGetValue(n, out var atom)) { if (used.Add(n)) r.Add(atom); if (atom.Show is { Length: > 0 and < 100 } && m.Groups["e"].Length == 0) open.Add(n); continue; }
            if (close)
            {
                // HTML's closing tags have no number: the innermost one
                int k = n > 0 ? open.LastIndexOf(n) : m.Groups["t"].Value.Equals("span", StringComparison.OrdinalIgnoreCase) ? open.Count - 1 : -1;
                if (k >= 0) open.RemoveRange(k, open.Count - k);
            }
            else if (n > 0 && n <= p.Looks.Count && m.Groups["e"].Length == 0) open.Add(n);
        }
        Text(answer[at..]);
        // the tags around a code word moved, or its end got lost: what else is inside is text
        foreach (var (n, inside) in said)
        {
            var show = atoms[n].Show!.Trim();
            int i = inside.IndexOf(show, StringComparison.OrdinalIgnoreCase), e = i + show.Length;
            if (i < 0 || i > 0 && char.IsLetterOrDigit(inside[i - 1]) && char.IsLetterOrDigit(show[0]) || e < inside.Length && char.IsLetterOrDigit(inside[e]) && char.IsLetterOrDigit(show[^1]))
            {
                if (open.Contains(n) || Count(inside) > Count(show)) return null;
                continue;
            }
            int k = r.FindIndex(x => ReferenceEquals(x.Atom, atoms[n].Atom));
            if (inside[e..].Trim().Length > 0) r.Insert(k + 1, new(inside[e..], p.Base));
            if (inside[..i].Trim().Length > 0) r.Insert(k, new(inside[..i], p.Base));
        }
        static int Count(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        for (int n = 1; n <= p.Looks.Count; n++) if (!atoms.ContainsKey(n) && !used.Contains(n) && p.Looks[n - 1].Must) return null;
        if (r.All(x => x.Atom != null)) return null;
        Space(p, r);
        // the space between "bold" and "bold italic" is bold
        for (int i = 1; i + 1 < r.Count; i++)
            if (r[i].Atom == null && r[i - 1].Atom == null && r[i + 1].Atom == null && string.IsNullOrWhiteSpace(r[i].Text))
            {
                var (a, b) = r[i - 1].Look.Path.Count <= r[i + 1].Look.Path.Count ? (r[i - 1].Look, r[i + 1].Look) : (r[i + 1].Look, r[i - 1].Look);
                if (a.Path.Count > r[i].Look.Path.Count && a.Path.Zip(b.Path).All(p => ReferenceEquals(p.First.Source, p.Second.Source))) r[i] = r[i] with { Look = a };
            }
        foreach (var (n, atom) in atoms) if (!used.Contains(n)) Place(p, r, atom);
        Around(p, r);
        var (head, core, tail) = Trim(Joined(r));
        // a space between a code word at the edge and the text stays, one outside of both goes
        return [.. head.SkipWhile(x => x.Atom == null), .. core, .. tail.Take(tail.FindLastIndex(x => x.Atom != null) + 1)];
    }

    /// <summary>Engines swallow the space beside a tag: "the<1>red</1>car". Put it back where the original had one at every tag.</summary>
    void Space(Part p, List<Piece> r)
    {
        if (Languages.Unspaced(to)) return;
        static bool Touch(Piece a, Piece b) => a.Atom == null && b.Atom == null && a.Text.Length > 0 && b.Text.Length > 0 && char.IsLetterOrDigit(a.Text[^1]) && char.IsLetterOrDigit(b.Text[0]);
        bool glued = false; // a tag inside a word, as in H<1>2</1>O
        for (int i = 1; i < p.Pieces.Count; i++)
            if (Touch(p.Pieces[i - 1], p.Pieces[i])) glued = true;
        if (glued || From != null && Languages.Unspaced(From)) return;
        for (int i = 1; i < r.Count; i++)
            if (Touch(r[i - 1], r[i])) r[i - 1] = r[i - 1] with { Text = r[i - 1].Text + " " };
    }

    /// <summary>The same beside a code word, an address or a picture, wherever it is now: a space where it stood apart from the words.</summary>
    void Around(Part p, List<Piece> r)
    {
        if (Languages.Unspaced(to)) return;
        for (int i = 0; i < r.Count; i++)
        {
            if (r[i].Atom is not { } a) continue;
            int was = p.Pieces.FindIndex(x => ReferenceEquals(x.Atom, a));
            if (was < 0) continue;
            // at either end of the text a word stands apart, a picture or a line break needn't
            bool word = p.Pieces[was].Show is { Length: > 0 } || a is Verbatim;
            bool Apart(int k, bool end) => k < 0 || k >= p.Pieces.Count ? word : p.Pieces[k].Atom == null && p.Pieces[k].Text is { Length: > 0 } t && (end ? t[^1] : t[0]) is var c && (char.IsWhiteSpace(c) || word && Languages.Wide(c));
            if (i + 1 < r.Count && r[i + 1].Atom == null && r[i + 1].Text is { Length: > 0 } next && (char.IsLetterOrDigit(next[0]) || next[0] is '(' or '—' or '–' or '«' or '“') && Apart(was + 1, false)) r.Insert(i + 1, new(" ", p.Base));
            if (i > 0 && r[i - 1].Atom == null && r[i - 1].Text is { Length: > 0 } before && (char.IsLetterOrDigit(before[^1]) || before[^1] is ',' or '.' or ';' or ':' or '!' or '?' or ')' or '—' or '–' or '»' or '”') && Apart(was - 1, true)) r.Insert(i++, new(" ", p.Base));
        }
    }

    /// <summary>A lost picture or footnote mark goes as far into the text as it was, between two words.</summary>
    static void Place(Part p, List<Piece> r, Piece atom)
    {
        int before = p.Pieces.TakeWhile(x => !ReferenceEquals(x.Atom, atom.Atom)).Sum(x => x.Text.Length), all = Math.Max(1, p.Pieces.Sum(x => x.Text.Length));
        int want = (int)((long)before * r.Sum(x => x.Text.Length) / all);
        for (int i = 0; i < r.Count; i++)
        {
            var t = r[i].Text;
            if (want > t.Length || r[i].Atom != null) { want -= t.Length; continue; }
            int cut = want;
            while (cut < t.Length && t[cut] != ' ') cut++;
            var x = r[i];
            r.RemoveAt(i);
            if (cut < t.Length) r.Insert(i, x with { Text = t[cut..] });
            r.Insert(i, atom);
            if (cut > 0) r.Insert(i, x with { Text = t[..cut] });
            return;
        }
        r.Add(atom);
    }
}

/// <summary>The file is in the wanted language already.</summary>
public sealed class AlreadyThere(string language) : IOException(L.En("This is in {0} already", language));

public static class Sentences
{
    static readonly HashSet<string> Short = new("mr mrs ms dr prof st vs etc e.g i.e no nr vol fig approx inc ltd co corp jr sr dept p pp ch sec cf al ca bzw z.b usw d.h u.a г гг ул д стр им т.е т.д т.п др проф руб тыс млн млрд см рис табл п пп ст hər vb və.s və.b m.s".Split(' '), StringComparer.OrdinalIgnoreCase);

    /// <summary>Does a sentence end with the character at <paramref name="i"/>?</summary>
    public static bool EndsAt(string s, int i)
    {
        char c = s[i];
        if (c is '。' or '！' or '？' or '।' or '۔' or '؟') return true;
        if (c is not ('.' or '!' or '?' or '…' or '"' or '”' or '»' or ')')) return false;
        if (i + 1 < s.Length && !char.IsWhiteSpace(s[i + 1])) return false;
        int e = i;
        while (e > 0 && s[e] is '"' or '”' or '»' or ')') e--;
        if (s[e] is not ('.' or '!' or '?' or '…')) return false;
        int n = i + 1;
        while (n < s.Length && (char.IsWhiteSpace(s[n]) || s[n] is '"' or '“' or '«' or '(' or '¿' or '¡' or '-' or '–' or '—')) n++;
        if (n < s.Length && char.IsLower(s[n])) return false;
        if (s[e] != '.') return true;
        int w = e;
        while (w > 0 && !char.IsWhiteSpace(s[w - 1]) && s[w - 1] is not ('(' or '"' or '“' or '«')) w--;
        var word = s[w..e];
        return !(word.Length == 1 && char.IsLetter(word[0])) && !Short.Contains(word) && !(word.All(char.IsDigit) && word.Length <= 2 && w == 0);
    }

    public static List<string> Of(string s)
    {
        var r = new List<string>();
        int from = 0;
        for (int i = 0; i < s.Length; i++)
            if (EndsAt(s, i)) { r.Add(s[from..(i + 1)]); from = i + 1; }
        if (from < s.Length) r.Add(s[from..]);
        return r;
    }
}
