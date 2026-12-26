using System.Text;

namespace Convertino.Services;

/// <summary>What of a document isn't read aloud.</summary>
/// <remarks>In the order it is told: first what nobody could read, last what a reader leaves out on purpose.</remarks>
public enum LeftOut { Pages, PartPages, Images, Slides, Objects, Fields, Hidden, Around, Pictures, Comments, SpeakerNotes, Notes, Sideways, Menus, Edges, Sounds, Marks, Addresses }

/// <summary>
/// The account of what was left out and how much of it, kept while a document is read and while it is spoken: the window, the
/// card and the command line say it, so that a missing part is never a surprise.
/// </summary>
public sealed class SpeakLeft
{
    readonly SortedDictionary<LeftOut, int> _parts = [];
    /// <summary>Words no voice here can say, by language; "" when that can't be told from the letters.</summary>
    readonly SortedDictionary<string, int> _unread = new(StringComparer.Ordinal);
    /// <summary>What isn't a number of words: a file that was skipped, marks that couldn't be written.</summary>
    readonly List<string> _more = [];

    public bool Any => _parts.Count + _unread.Count + _more.Count > 0;

    public void Add(LeftOut what, int n) { if (n > 0) _parts[what] = _parts.GetValueOrDefault(what) + n; }
    public void Add(LeftOut what, string text) => Add(what, Words(text));
    public void Unread(string language, int words) { if (words > 0) _unread[language] = _unread.GetValueOrDefault(language) + words; }
    public void Say(string sentence) { if (!_more.Contains(sentence)) _more.Add(sentence); }

    public void Add(SpeakLeft other)
    {
        foreach (var (k, n) in other._parts) Add(k, n);
        foreach (var (k, n) in other._unread) Unread(k, n);
        foreach (var s in other._more) Say(s);
    }

    /// <summary>Words, or characters in a script that doesn't part them.</summary>
    public static int Words(string s)
    {
        int n = 0;
        bool inside = false;
        foreach (var c in s.EnumerateRunes())
        {
            // an emoji isn't a word, a letter beyond the first 65536 characters is part of one
            bool wide = c.IsBmp ? Languages.Wide((char)c.Value) && Rune.IsLetter(c) : c.Value is >= 0x20000 and < 0x40000, word = Rune.IsLetterOrDigit(c) || inside && c.Value is '\'' or '’' or '-';
            if (wide || word && !inside) n++;
            inside = word && !wide;
        }
        return n;
    }

    /// <summary>"footnotes (340 words), 2 pages without readable text"; "" when nothing was left out.</summary>
    public string List
    {
        get
        {
            static string Of(string what, int n) => $"{what} ({L.N(n, "{0} word", "{0} words")})";
            string Part(KeyValuePair<LeftOut, int> p) => p.Key switch
            {
                LeftOut.Images => L.N(p.Value, "{0} picture without readable text", "{0} pictures without readable text"),
                LeftOut.Slides => L.N(p.Value, "{0} hidden slide", "{0} hidden slides"),
                LeftOut.Objects => L.N(p.Value, "{0} video or other object", "{0} videos or other objects"),
                LeftOut.Notes => Of(L.T("notes"), p.Value),
                LeftOut.Marks => L.N(p.Value, "{0} mark of a note", "{0} marks of notes"),
                LeftOut.Edges => Of(L.T("page headers and page numbers"), p.Value),
                LeftOut.Menus => Of(L.T("menus and lists of links"), p.Value),
                LeftOut.Around => Of(L.T("what stands around the article"), p.Value),
                LeftOut.Hidden => Of(L.T("hidden text"), p.Value),
                LeftOut.Fields => Of(L.T("form fields and buttons"), p.Value),
                LeftOut.Pictures => Of(L.T("text of pictures"), p.Value),
                LeftOut.Sounds => Of(L.T("descriptions of sounds"), p.Value),
                LeftOut.Sideways => Of(L.T("sideways text"), p.Value),
                LeftOut.Comments => Of(L.T("comments"), p.Value),
                LeftOut.SpeakerNotes => Of(L.T("speaker notes"), p.Value),
                LeftOut.Addresses => L.N(p.Value, "the end of {0} web address", "the ends of {0} web addresses"),
                LeftOut.Pages => L.N(p.Value, "{0} page without readable text", "{0} pages without readable text"),
                _ => L.N(p.Value, "part of {0} page", "parts of {0} pages"),
            };
            var r = _unread.Select(u => u.Key == "" ? L.N(u.Value, "{0} word in letters no voice here can read", "{0} words in letters no voice here can read") : L.T("{0} text, no voice here can read it: {1}", Languages.Name(u.Key), L.N(u.Value, "{0} word", "{0} words")));
            r = _parts.Where(p => p.Key <= LeftOut.Objects).Select(Part).Concat(r).Concat(_parts.Where(p => p.Key > LeftOut.Objects).Select(Part));
            return string.Join(", ", r);
        }
    }

    /// <summary>Whatever went wrong, then "Left out: …".</summary>
    public override string ToString() => string.Join(". ", _more.Concat(List is { Length: > 0 } l ? new[] { L.T("Left out: {0}", l) } : []));
}

/// <summary>A document ready to be spoken.</summary>
public sealed record SpeakRead(IReadOnlyList<SpeakChapter> Chapters, SpeakLeft Left);
