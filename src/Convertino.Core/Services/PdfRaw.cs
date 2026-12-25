using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Convertino.Services.RawPdf;

// The objects of a PDF as they are written in the file. Whole numbers are longs, true/false bools, null is null.
readonly record struct Ref(int Num, int Gen);
/// <summary>Without the slash; one char per byte.</summary>
readonly record struct Name(string V);
/// <summary>A number with a point, kept as it was written so copying one never rounds it.</summary>
readonly record struct Real(string Text)
{
    public double Value => double.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : 0;
    public static Real Of(double v) => new((double.IsFinite(v) ? v : 0).ToString("0.####", CultureInfo.InvariantCulture));
}
/// <summary>Anything else where a value should be: endobj, stream …</summary>
readonly record struct Word(string V);

sealed class Str(byte[] bytes, bool hex = false)
{
    public byte[] Bytes = bytes;
    public bool Hex => hex;
    /// <summary>Where it stands in the file, brackets included.</summary>
    public int From, To;
    /// <summary>A hex string with something other than hex digits and blanks in it.</summary>
    public bool Odd;

    /// <summary>A text for people: UTF-16 or UTF-8 with a mark in front, else Latin letters.</summary>
    public string Text => Bytes is [0xFE, 0xFF, ..] ? Encoding.BigEndianUnicode.GetString(Bytes, 2, Bytes.Length - 2) : Bytes is [0xFF, 0xFE, ..] ? Encoding.Unicode.GetString(Bytes, 2, Bytes.Length - 2)
        : Bytes is [0xEF, 0xBB, 0xBF, ..] ? Encoding.UTF8.GetString(Bytes, 3, Bytes.Length - 3) : Encoding.Latin1.GetString(Bytes);
    public static Str Of(string s) => new(s.All(c => c is >= ' ' and < (char)127) ? Encoding.ASCII.GetBytes(s) : [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(s)]);
}

sealed class Arr : List<object?>
{
    public Arr() { }
    public Arr(IEnumerable<object?> all) : base(all) { }
}

sealed class Dict : Dictionary<string, object?>
{
    /// <summary>A key came twice: readers disagree about which one counts.</summary>
    public bool Twice;
    public Dict() { }
    public Dict(Dict from) : base(from) { }
    public object? At(string key) => TryGetValue(key, out var v) ? v : null;
}

/// <summary>A stream: its bytes stay in the file until somebody wants them.</summary>
sealed class Strm
{
    public required Dict D { get; init; }
    public Doc? Owner { get; init; }
    public Ref Id { get; init; }
    public int Off { get; init; }
    public int Len { get; init; }
    /// <summary>A new stream's bytes, already encoded the way its dictionary says.</summary>
    public byte[]? Own { get; init; }

    public static Strm Pack(Dict d, byte[] plain)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, true)) z.Write(plain);
        d["Filter"] = new Name("FlateDecode");
        return new() { D = d, Own = ms.ToArray() };
    }

    /// <summary>The bytes as stored (after decryption), still compressed.</summary>
    public ReadOnlyMemory<byte> Raw()
    {
        if (Own != null) return Own;
        var m = Owner!.Bytes.AsMemory(Off, Len);
        return Owner.Crypt is { } c && c.Covers(this) ? c.Decrypt(m.Span, Id, true) : m;
    }
}

/// <summary>Reads one value after another.</summary>
sealed class Lexer(byte[] b, int at, int end)
{
    public int At = at;
    /// <summary>A dictionary had a key twice, however deep.</summary>
    public bool Twice;
    /// <summary>Something was passed over or guessed: another reader may see something else here.</summary>
    public bool Loose;
    int _depth;
    const int Deepest = 500;

    public static bool Blank(int c) => c is 0 or 9 or 10 or 12 or 13 or 32;
    static bool Stop(int c) => c is '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%';
    static bool Digit(int c) => c is >= '0' and <= '9';

    public void Skip()
    {
        for (; At < end; At++)
        {
            if (b[At] == '%') { while (At < end && b[At] is not (10 or 13)) At++; At--; }
            else if (!Blank(b[At])) return;
        }
    }

    public bool Eat(ReadOnlySpan<byte> word)
    {
        Skip();
        if (!b.AsSpan(At, end - At).StartsWith(word)) return false;
        At += word.Length;
        return true;
    }

    public int? Int()
    {
        Skip();
        int from = At;
        while (At < end && Digit(b[At])) At++;
        return At > from && At - from <= 10 && int.TryParse(b.AsSpan(from, At - from), out var v) ? v : null;
    }

    public object? Value()
    {
        Skip();
        if (At >= end) throw new FormatException("the file ends early");
        int c = b[At];
        if (Digit(c) || c is '+' or '-' or '.') return Number();
        switch (c)
        {
            case '/': return Named();
            case '(': return Literal();
            case '<' when At + 1 < end && b[At + 1] == '<': At += 2; return Dictionary();
            case '<': return Hex();
            case '[':
            {
                At++;
                Deeper();
                var a = new Arr();
                while (true)
                {
                    Skip();
                    if (At >= end) throw new FormatException("an array without an end");
                    if (b[At] == ']') { At++; break; }
                    var v = Value();
                    if (v is Word w)
                    {
                        if (w.V is "endobj" or "endstream" or "obj") throw new FormatException("an array without an end");
                        Loose = true;
                        continue;
                    }
                    a.Add(v);
                }
                _depth--;
                return a;
            }
        }
        if (Stop(c)) { At++; return new Word(((char)c).ToString()); }
        int from = At;
        while (At < end && !Blank(b[At]) && !Stop(b[At])) At++;
        var s = Encoding.Latin1.GetString(b, from, At - from);
        return s switch { "true" => true, "false" => false, "null" => null, _ => new Word(s) };
    }

    void Deeper() { if (++_depth > Deepest) throw new IOException(L.En("This PDF is damaged, or made to crash programs: it wasn't opened")); }

    object Number()
    {
        int from = At;
        while (At < end && (Digit(b[At]) || b[At] is (byte)'+' or (byte)'-' or (byte)'.')) At++;
        var span = b.AsSpan(from, At - from);
        Loose |= span.LastIndexOfAny((byte)'+', (byte)'-') > 0 || span.Count((byte)'.') > 1 || !span.ContainsAnyInRange((byte)'0', (byte)'9');
        if (span.Contains((byte)'.') || !long.TryParse(span, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v)) return new Real(Encoding.ASCII.GetString(span));
        // "12 0 R"
        if (v is >= 0 and <= int.MaxValue && Digit(span[0]) && At < end && Blank(b[At]))
        {
            int keep = At;
            if (Int() is { } gen && gen <= 65535 && At < end && Blank(b[At]))
            {
                Skip();
                if (At < end && b[At] == 'R' && (At + 1 >= end || Blank(b[At + 1]) || Stop(b[At + 1]))) { At++; return new Ref((int)v, gen); }
            }
            At = keep;
        }
        return v;
    }

    static int Nibble(int c) => c switch { >= '0' and <= '9' => c - '0', >= 'a' and <= 'f' => c - 'a' + 10, >= 'A' and <= 'F' => c - 'A' + 10, _ => -1 };

    Name Named()
    {
        At++;
        var sb = new StringBuilder();
        while (At < end && !Blank(b[At]) && !Stop(b[At]))
        {
            if (b[At] == '#' && At + 2 < end && Nibble(b[At + 1]) is >= 0 and var hi && Nibble(b[At + 2]) is >= 0 and var lo) { sb.Append((char)(hi * 16 + lo)); At += 3; }
            else { Loose |= b[At] == '#'; sb.Append((char)b[At++]); }
        }
        return new(sb.ToString());
    }

    Str Literal()
    {
        int from = At++, deep = 1;
        var o = new List<byte>();
        for (; At < end; At++)
        {
            byte c = b[At];
            if (c == '(') deep++;
            else if (c == ')' && --deep == 0) { At++; return new([.. o]) { From = from, To = At }; }
            else if (c == '\r') { if (At + 1 < end && b[At + 1] == '\n') At++; c = (byte)'\n'; }
            else if (c == '\\' && At + 1 < end)
            {
                c = b[++At];
                if (c is >= (byte)'0' and <= (byte)'7')
                {
                    int v = 0, n = 0;
                    for (; n < 3 && At < end && b[At] is >= (byte)'0' and <= (byte)'7'; n++, At++) v = v * 8 + b[At] - '0';
                    At--;
                    c = (byte)v;
                }
                else if (c is (byte)'\r' or (byte)'\n') { if (c == '\r' && At + 1 < end && b[At + 1] == '\n') At++; continue; }
                else c = c switch { (byte)'n' => 10, (byte)'r' => 13, (byte)'t' => 9, (byte)'b' => 8, (byte)'f' => 12, _ => c };
            }
            o.Add(c);
        }
        throw new FormatException("a string without an end");
    }

    Str Hex()
    {
        int from = At++, half = -1;
        bool odd = false;
        var o = new List<byte>();
        for (; At < end && b[At] != '>'; At++)
        {
            int n = Nibble(b[At]);
            if (n < 0) { odd |= !Blank(b[At]); continue; }
            if (half < 0) half = n; else { o.Add((byte)(half * 16 + n)); half = -1; }
        }
        if (At >= end) throw new FormatException("a string without an end");
        if (half >= 0) o.Add((byte)(half * 16));
        Loose |= odd;
        return new([.. o], true) { From = from, To = ++At, Odd = odd };
    }

    Dict Dictionary()
    {
        Deeper();
        var d = new Dict();
        while (true)
        {
            Skip();
            if (At + 1 < end && b[At] == '>' && b[At + 1] == '>') { At += 2; break; }
            if (At >= end) throw new FormatException("a dictionary without an end");
            if (b[At] != '/')
            {
                // a stray value: past it, unless the object is over
                if (Value() is Word { V: "endobj" or "stream" or "endstream" or "obj" }) throw new FormatException("a dictionary without an end");
                Loose = true;
                continue;
            }
            var key = Named().V;
            Skip();
            if (At + 1 < end && b[At] == '>' && b[At + 1] == '>') { d[key] = null; Loose = true; continue; }
            var v = Value();
            if (v is Word w) { if (w.V is "endobj" or "stream") throw new FormatException("a dictionary without an end"); v = null; Loose = true; }
            if (!d.TryAdd(key, v)) { d.Twice = Twice = Loose = true; d[key] = v; }
        }
        _depth--;
        return d;
    }
}

/// <summary>
/// A PDF opened for reading its objects one by one, exactly as they are in the file. For what PDFsharp has no way to do: pages
/// taken over without decoding anything, changes appended behind a signature, and judging a signature by the bytes. Damaged
/// cross-reference tables are rebuilt by looking for the objects; <see cref="Repaired"/> says so.
/// </summary>
sealed class Doc
{
    /// <param name="Kind">1: at a place in the file. 2: number <paramref name="Index"/> in object stream <paramref name="Where"/>. 0: free.</param>
    public readonly record struct Entry(int Kind, int Where, int Index);
    /// <summary>One cross-reference section: where it is, whether it is a stream, and what it lists.</summary>
    /// <param name="Loose">It lists something twice, or in a way readers take differently.</param>
    public sealed record Section(int At, bool Stream, Dict Trailer, Dictionary<int, Entry> Entries, bool Loose);

    public byte[] Bytes { get; }
    /// <summary>Only this much of the bytes is looked at: an earlier state of the file, for signatures.</summary>
    public int End { get; }
    public Dictionary<int, Entry> Xref { get; private set; } = [];
    public Dict Trailer { get; private set; } = [];
    /// <summary>Newest first.</summary>
    public List<Section> Sections { get; } = [];
    public bool Repaired { get; private set; }
    /// <summary>Read, but something wasn't where the file said.</summary>
    public bool Odd { get; private set; }
    /// <summary>In what was read so far a dictionary had a key twice: readers disagree about which one counts.</summary>
    public bool Twice { get; private set; }
    /// <summary>Objects read so far that another program may read differently.</summary>
    public HashSet<int> Loose { get; } = [];
    public Crypt? Crypt { get; private set; }
    public int StartXref { get; private set; } = -1;

    readonly Dictionary<int, object?> _known = [];
    readonly Dictionary<int, List<(int Num, int At)>> _packs = [];
    readonly Dictionary<int, byte[]> _packed = [];
    readonly HashSet<int> _busy = [];

    public static string Damaged => L.En("This PDF is too damaged to read");

    public static Doc Open(string path, string? password = null)
    {
        if (new FileInfo(path).Length > 0x7fff_0000) throw new IOException(L.En("PDFs over 2 GB aren't supported here"));
        return new(File.ReadAllBytes(path), password);
    }

    /// <exception cref="PasswordNeeded">It is encrypted and this isn't the password.</exception>
    public Doc(byte[] bytes, string? password = null, int end = -1, bool repair = true)
    {
        Bytes = bytes;
        End = end < 0 ? bytes.Length : end;
        try
        {
            ReadChain();
            Unlock(password);
            foreach (var (n, e) in Xref) if (e.Kind == 1 && !Stands(n, e.Where)) throw new FormatException($"object {n} isn't where the table says");
            if (Get(Trailer.At("Root")) is not Dict root || Get(root.At("Pages")) is not Dict) throw new FormatException("no catalog");
        }
        catch (Exception ex) when (ex is FormatException or IndexOutOfRangeException or ArgumentException or OverflowException or InvalidDataException)
        {
            if (!repair) throw new IOException(Damaged, ex);
            Log.Info("pdf: rebuilding the cross-reference table (" + ex.Message + ")");
            Rebuild(password);
        }
    }

    void Unlock(string? password)
    {
        Crypt = null;
        if (!Trailer.ContainsKey("Encrypt")) return;
        var at = Trailer.At("Encrypt");
        if (Get(at) is not Dict d) throw new FormatException("no encryption dictionary");
        Crypt = Crypt.Of(this, d, at is Ref r ? r.Num : -1, password);
        _known.Clear(); // read before there was a key
    }

    bool Stands(int num, int at)
    {
        if (at < 0 || at >= End) return false;
        var x = new Lexer(Bytes, at, End);
        return x.Int() == num && x.Int() != null && x.Eat("obj"u8);
    }

    // ---------- where the objects are ----------

    void ReadChain()
    {
        int from = Math.Max(0, End - 2048), i = Bytes.AsSpan(from, End - from).LastIndexOf("startxref"u8);
        if (i < 0) throw new FormatException("no startxref");
        int at = new Lexer(Bytes, from + i + 9, End).Int() ?? throw new FormatException("no startxref");
        StartXref = at;
        var seen = new HashSet<int>();
        var next = new Queue<int>([at]);
        while (next.TryDequeue(out at))
        {
            if (!seen.Add(at)) continue;
            if (seen.Count > 5000) throw new FormatException("endless xref chain");
            var s = ReadSection(at);
            Sections.Add(s);
            if (Trailer.Count == 0) Trailer = s.Trailer;
            // a table made for old readers can point to a stream with the rest; that one goes before the older sections
            if (s.Trailer.At("XRefStm") is long hidden && seen.Add((int)hidden))
            {
                var h = ReadSection((int)hidden);
                Sections.Add(h);
            }
            if (Num(s.Trailer.At("Prev")) is { } prev) next.Enqueue((int)prev);
        }
        foreach (var s in Sections) foreach (var (n, e) in s.Entries) Xref.TryAdd(n, e);
    }

    static double? Num(object? v) => v switch { long l => l, Real r => r.Value, _ => null };

    Section ReadSection(int at)
    {
        if (at < 0 || at >= End) throw new FormatException("xref outside the file");
        var x = new Lexer(Bytes, at, End);
        var list = new Dictionary<int, Entry>();
        bool loose = false;
        if (x.Eat("xref"u8))
        {
            while (x.Int() is { } first)
            {
                int count = x.Int() ?? throw new FormatException("xref");
                for (int i = 0; i < count; i++)
                {
                    int where = x.Int() ?? throw new FormatException("xref"), gen = x.Int() ?? throw new FormatException("xref");
                    bool used = x.Eat("n"u8);
                    if (!used && !x.Eat("f"u8)) throw new FormatException("xref");
                    // some programs write objects they don't have as "in use at 0"
                    loose |= !list.TryAdd(first + i, used && where > 0 ? new(1, where, gen) : default) || used && where == 0;
                }
            }
            if (!x.Eat("trailer"u8) || x.Value() is not Dict t) throw new FormatException("no trailer");
            Twice |= x.Twice;
            return new(at, false, t, list, loose || x.Loose);
        }
        if (Read(at, out _) is not Strm s || s.D.At("W") is not Arr { Count: >= 3 } w) throw new FormatException("no xref here");
        var data = Decode(s);
        int[] width = [.. w.Take(3).Select(v => v is long l and >= 0 and <= 8 ? (int)l : throw new FormatException("xref"))];
        int row = width.Sum(), p = 0;
        if (row == 0) throw new FormatException("xref");
        var index = s.D.At("Index") as Arr ?? [0L, s.D.At("Size")];
        long rows = 0;
        for (int k = 0; k + 1 < index.Count; k += 2)
        {
            if (index[k] is not long first || index[k + 1] is not long count) throw new FormatException("xref");
            rows += count;
            for (long i = 0; i < count && p + row <= data.Length; i++)
            {
                long Field(int f) { long v = 0; for (int j = 0; j < width[f]; j++) v = v << 8 | data[p++]; return v; }
                long kind = width[0] == 0 ? 1 : Field(0), a = Field(1), c = Field(2);
                if (first + i is < 0 or > 20_000_000) throw new FormatException("xref");
                loose |= !list.TryAdd((int)(first + i), kind is 1 or 2 ? new((int)kind, checked((int)a), (int)Math.Min(c, int.MaxValue)) : default) || kind > 2;
            }
        }
        return new(at, true, s.D, list, loose || w.Count != 3 || index.Count % 2 != 0 || rows * row != data.Length);
    }

    /// <summary>The object that starts here.</summary>
    object? Read(int at, out Ref id)
    {
        var x = new Lexer(Bytes, at, End);
        if (x.Int() is not { } num || x.Int() is not { } gen || !x.Eat("obj"u8)) throw new FormatException("no object here");
        id = new(num, gen);
        var v = x.Value();
        Twice |= x.Twice;
        if (x.Loose) Loose.Add(num);
        if (v is Word w) { if (w.V != "endobj") Loose.Add(num); return null; } // "endobj": empty
        if (v is not Dict d || !x.Eat("stream"u8)) { if (!x.Eat("endobj"u8)) Loose.Add(num); return v; }
        int from = x.At;
        if (from < End && Bytes[from] == '\r') from++;
        if (from < End && Bytes[from] == '\n') from++;
        long len = d.At("Length") switch { long l => l, Ref r when !_busy.Contains(r.Num) && Xref.ContainsKey(r.Num) && Get(r) is long l => l, _ => -1 };
        bool Ends(long to)
        {
            if (to < from || to > End) return false;
            var e = new Lexer(Bytes, (int)to, End);
            while (e.At < End && Lexer.Blank(Bytes[e.At])) e.At++;
            return Bytes.AsSpan(e.At, End - e.At).StartsWith("endstream"u8);
        }
        if (len < 0 || !Ends(from + len))
        {
            Odd = true;
            int i = Bytes.AsSpan(from, End - from).IndexOf("endstream"u8);
            if (i < 0) i = Bytes.AsSpan(from, End - from).IndexOf("endobj"u8);
            if (i < 0) i = End - from;
            if (i > 0 && Bytes[from + i - 1] == '\n') i--;
            if (i > 0 && Bytes[from + i - 1] == '\r') i--;
            len = i;
        }
        return new Strm { D = d, Owner = this, Id = id, Off = from, Len = (int)len };
    }

    /// <summary>Follow references to a value. Something missing is null, as the format says.</summary>
    public object? Get(object? v)
    {
        for (int hops = 0; v is Ref r; hops++) { if (hops > 30) return null; v = Object(r.Num); }
        return v;
    }

    public Dict? DictAt(object? v) => Get(v) switch { Dict d => d, Strm s => s.D, _ => null };
    public Dict Root => DictAt(Trailer.At("Root")) ?? throw new IOException(Damaged);

    public object? Object(int num)
    {
        if (_known.TryGetValue(num, out var v)) return v;
        if (!Xref.TryGetValue(num, out var e) || e.Kind == 0 || !_busy.Add(num)) return null;
        try
        {
            if (e.Kind == 1)
            {
                v = Read(e.Where, out var id);
                if (id.Num != num) throw new FormatException($"object {num} isn't where the table says");
                if (Crypt != null && num != Crypt.Own) v = Crypt.Open(v, id);
            }
            else v = Packed(e.Where, num);
        }
        catch (FormatException ex) { Log.Info($"pdf: object {num}: {ex.Message}"); Odd = true; v = null; }
        finally { _busy.Remove(num); }
        return _known[num] = v;
    }

    object? Packed(int pack, int num)
    {
        if (!_packed.TryGetValue(pack, out var data))
        {
            if (Object(pack) is not Strm s || s.D.At("First") is not long first) throw new FormatException("no object stream");
            data = Decode(s);
            var x = new Lexer(data, 0, data.Length);
            var list = new List<(int, int)>();
            for (long i = 0, n = Get(s.D.At("N")) is long c ? c : 0; i < n && x.Int() is { } id && x.Int() is { } at; i++) list.Add((id, checked((int)(first + at))));
            _packs[pack] = list;
            _packed[pack] = data;
        }
        foreach (var (id, at) in _packs[pack])
            if (id == num && at < data.Length) { var x = new Lexer(data, at, data.Length); var v = x.Value(); Twice |= x.Twice; if (x.Loose || v is Word) Loose.Add(num); return v is Word ? null : v; }
        return null;
    }

    /// <summary>What an object stream says it holds, in its order.</summary>
    public List<int> Inside(int pack) { try { Packed(pack, -1); return [.. _packs[pack].Select(p => p.Num)]; } catch (Exception ex) when (ex is FormatException or OverflowException) { return []; } }

    /// <summary>Everything the object streams hold unpacked can go once the reading is over.</summary>
    public void Forget() { _packed.Clear(); _packs.Clear(); }

    // ---------- a broken file ----------

    void Rebuild(string? password)
    {
        Repaired = true;
        Xref = [];
        _known.Clear(); _packed.Clear(); _packs.Clear(); Sections.Clear(); Crypt = null;
        var found = new List<(int Num, int Gen, int At, bool Pack)>();
        Dict trailer = [];
        void Better(Dict t) { foreach (var key in new[] { "Root", "Info", "ID", "Encrypt" }) if (t.At(key) is { } v) trailer[key] = v; }
        for (int i = 0; i < End;)
        {
            int o = Bytes.AsSpan(i, End - i).IndexOf("obj"u8), t = Bytes.AsSpan(i, End - i).IndexOf("trailer"u8);
            if (o < 0 && t < 0) break;
            if (t >= 0 && (o < 0 || t < o))
            {
                i += t + 7;
                try { if (new Lexer(Bytes, i, End).Value() is Dict d) Better(d); } catch (FormatException) { }
                continue;
            }
            int at = i + o;
            i = at + 3;
            // backwards over "12 0 "
            int p = at - 1;
            int Back()
            {
                while (p >= 0 && Lexer.Blank(Bytes[p])) p--;
                int to = p;
                while (p >= 0 && Bytes[p] is >= (byte)'0' and <= (byte)'9') p--;
                return to - p is > 0 and < 10 ? int.Parse(Encoding.ASCII.GetString(Bytes, p + 1, to - p)) : -1;
            }
            if (Back() is not (>= 0 and < 65536 and var gen) || p < 0 || !Lexer.Blank(Bytes[p]) || Back() is not (>= 0 and < 20_000_000 and var num)) continue;
            try
            {
                var v = Read(p + 1, out _);
                bool pack = false;
                if (v is Strm s)
                {
                    i = Math.Max(i, s.Off + s.Len);
                    pack = s.D.At("Type") is Name { V: "ObjStm" };
                    if (s.D.At("Type") is Name { V: "XRef" }) { Better(s.D); continue; }
                }
                found.Add((num, gen, p + 1, pack));
            }
            catch (FormatException) { }
        }
        foreach (var f in found) Xref[f.Num] = new(1, f.At, f.Gen);
        Trailer = trailer;
        try { Unlock(password); } catch (FormatException ex) { throw new IOException(Damaged, ex); }
        // in the order of the file, so the newest state of an object wins
        Xref = [];
        foreach (var f in found)
        {
            Xref[f.Num] = new(1, f.At, f.Gen);
            if (!f.Pack) continue;
            _known.Remove(f.Num);
            try { Packed(f.Num, -1); } catch (Exception ex) when (ex is FormatException or OverflowException) { continue; }
            foreach (var (n, _) in _packs[f.Num]) Xref[n] = new(2, f.Num, 0);
        }
        _known.Clear();
        if (DictAt(Trailer.At("Root")) is not { } root || DictAt(root.At("Pages")) == null)
        {
            var cat = Xref.Keys.LastOrDefault(n => Object(n) is Dict d && d.At("Type") is Name { V: "Catalog" }, -1);
            if (cat < 0) throw new IOException(Damaged);
            Trailer["Root"] = new Ref(cat, 0);
        }
    }

    // ---------- the data of streams ----------

    const int Largest = 512 << 20;

    /// <summary>Unpacked, for the filters that carry structure and text (not pictures).</summary>
    public byte[] Decode(Strm s)
    {
        var data = s.Raw();
        var filters = Get(s.D.At("Filter")) switch { Name n => [n.V], Arr a => a.Select(Get).OfType<Name>().Select(n => n.V).ToArray(), _ => [] };
        var parms = Get(s.D.At("DecodeParms") ?? s.D.At("DP")) switch { Dict d => [d], Arr a => a.Select(DictAt).ToArray(), _ => Array.Empty<Dict?>() };
        for (int i = 0; i < filters.Length; i++)
            data = filters[i] switch
            {
                "FlateDecode" or "Fl" => Predict(Inflate(data), parms.ElementAtOrDefault(i)),
                "ASCIIHexDecode" or "AHx" => UnHex(data.Span),
                "ASCII85Decode" or "A85" => Un85(data.Span),
                "Crypt" => data,
                var f => throw new FormatException("filter " + f),
            };
        return data.ToArray();
    }

    byte[] Inflate(ReadOnlyMemory<byte> data)
    {
        using var o = new MemoryStream();
        // a broken file: in small sips, as nothing of the one that fails comes out
        var buf = new byte[Repaired ? 16 : 1 << 16];
        try
        {
            using var z = new ZLibStream(new MemoryStream(data.ToArray()), CompressionMode.Decompress);
            for (int n; (n = z.Read(buf)) > 0;) { o.Write(buf, 0, n); if (o.Length > Largest) throw new IOException(L.En("This PDF is damaged, or made to crash programs: it wasn't opened")); }
        }
        catch (InvalidDataException) when (o.Length > 0) { } // a bad end: what came before it counts
        catch (InvalidDataException ex) { throw new FormatException(ex.Message); }
        return o.ToArray();
    }

    byte[] Predict(byte[] d, Dict? p)
    {
        if (p == null || Get(p.At("Predictor")) is not long kind || kind < 2) return d;
        int N(string k, int or) => Get(p.At(k)) is long l and > 0 and < 100_000 ? (int)l : or;
        int colors = N("Colors", 1), bits = N("BitsPerComponent", 8), bpp = Math.Max(1, colors * bits / 8), row = (N("Columns", 1) * colors * bits + 7) / 8;
        if (kind == 2)
        {
            if (bits == 8) for (int i = 0; i < d.Length; i++) if (i % row >= bpp) d[i] += d[i - bpp];
            return d;
        }
        int rows = (d.Length + row) / (row + 1);
        var o = new byte[rows * row];
        for (int r = 0; r < rows; r++)
        {
            int f = r * (row + 1), t = r * row, n = Math.Min(row, d.Length - f - 1);
            for (int i = 0; i < n; i++)
            {
                int a = i >= bpp ? o[t + i - bpp] : 0, up = r > 0 ? o[t + i - row] : 0, c = r > 0 && i >= bpp ? o[t + i - row - bpp] : 0;
                int g = d[f] switch { 1 => a, 2 => up, 3 => (a + up) / 2, 4 => Paeth(a, up, c), _ => 0 };
                o[t + i] = (byte)(d[f + 1 + i] + g);
            }
        }
        return o;
        static int Paeth(int a, int b, int c) { int p = a + b - c, x = Math.Abs(p - a), y = Math.Abs(p - b), z = Math.Abs(p - c); return x <= y && x <= z ? a : y <= z ? b : c; }
    }

    static byte[] UnHex(ReadOnlySpan<byte> s)
    {
        var o = new List<byte>();
        int half = -1;
        foreach (var c in s)
        {
            if (c == '>') break;
            int n = Convert.ToChar(c) switch { >= '0' and <= '9' and var x => x - '0', >= 'a' and <= 'f' and var x => x - 'a' + 10, >= 'A' and <= 'F' and var x => x - 'A' + 10, _ => -1 };
            if (n < 0) continue;
            if (half < 0) half = n; else { o.Add((byte)(half * 16 + n)); half = -1; }
        }
        if (half >= 0) o.Add((byte)(half * 16));
        return [.. o];
    }

    static byte[] Un85(ReadOnlySpan<byte> s)
    {
        var o = new List<byte>();
        long v = 0;
        int n = 0;
        foreach (var c in s)
        {
            if (c == '~') break;
            if (c == 'z' && n == 0) { o.AddRange([0, 0, 0, 0]); continue; }
            if (c is < 33 or > 117) continue;
            v = v * 85 + c - 33;
            if (++n < 5) continue;
            o.AddRange([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
            (v, n) = (0, 0);
        }
        if (n > 1)
        {
            for (int i = n; i < 5; i++) v = v * 85 + 84;
            for (int i = 0; i < n - 1; i++) o.Add((byte)(v >> 24 - 8 * i));
        }
        return [.. o];
    }

    // ---------- pages ----------

    /// <param name="Id">Null for a page written straight into the tree (against the rules, but it happens).</param>
    /// <param name="All">Its own entries and those it inherits.</param>
    public sealed record Page(Ref? Id, Dict All);

    static readonly string[] Handed = ["Resources", "MediaBox", "CropBox", "Rotate"];

    /// <summary>Entries of the page tree that <see cref="Pages"/> could make nothing of.</summary>
    public int Unread { get; private set; }

    /// <summary>All pages in their order. One that is listed twice is there twice.</summary>
    public List<Page> Pages()
    {
        var list = new List<Page>();
        // only what is above: a loop has to end, but the same page may come again
        var seen = new HashSet<int>();
        int steps = 0;
        Unread = 0;
        void Walk(object? at, Dict above, int depth)
        {
            if (depth > 200 || list.Count >= 200_000 || ++steps > 1_000_000) { Unread++; return; }
            if (at is Ref r && !seen.Add(r.Num)) { Unread++; return; }
            try { if (Get(at) is Dict d) Take(at, d, above, depth); else Unread++; }
            finally { if (at is Ref q) seen.Remove(q.Num); }
        }
        void Take(object? at, Dict d, Dict above, int depth)
        {
            var all = new Dict(d);
            foreach (var k in Handed) if (Get(d.At(k)) == null && above.At(k) is { } v) all[k] = v;
            if (Get(d.At("Kids")) is Arr kids && d.At("Type") is not Name { V: "Page" })
            {
                foreach (var kid in kids) Walk(kid, all, depth + 1);
                return;
            }
            list.Add(new(at as Ref?, all));
        }
        Walk(Root.At("Pages"), [], 0);
        if (list.Count == 0 && Repaired)
            foreach (var n in Xref.Keys.Order()) if (Object(n) is Dict d && d.At("Type") is Name { V: "Page" }) list.Add(new(new(n, 0), d));
        return list;
    }

    /// <summary>x1, y1, x2, y2 in order, or null when it isn't a box.</summary>
    public (double X1, double Y1, double X2, double Y2)? Box(object? v)
    {
        if (Get(v) is not Arr { Count: >= 4 } a) return null;
        var n = a.Take(4).Select(x => Num(Get(x))).ToArray();
        return n.Any(x => x == null) ? null : (Math.Min(n[0]!.Value, n[2]!.Value), Math.Min(n[1]!.Value, n[3]!.Value), Math.Max(n[0]!.Value, n[2]!.Value), Math.Max(n[1]!.Value, n[3]!.Value));
    }

    public int Turn(Dict page) => Num(Get(page.At("Rotate"))) is { } r ? ((int)Math.Round(r / 90) % 4 + 4) % 4 * 90 : 0;

    /// <summary>The part of the page that is shown.</summary>
    public PdfInk.Frame Frame(Dict page)
    {
        var (x1, y1, x2, y2) = Box(page.At("MediaBox")) ?? (0, 0, 612, 792);
        if (Box(page.At("CropBox")) is { } c)
        {
            var (a, b, d, e) = (Math.Max(x1, c.X1), Math.Max(y1, c.Y1), Math.Min(x2, c.X2), Math.Min(y2, c.Y2));
            if (d - a > 1 && e - b > 1) (x1, y1, x2, y2) = (a, b, d, e);
        }
        if (x2 - x1 < 1 || y2 - y1 < 1) (x1, y1, x2, y2) = (0, 0, 612, 792);
        return new(x1, y1, x2 - x1, y2 - y1, Turn(page));
    }

    /// <summary>The pairs of a name tree or number tree, in order.</summary>
    public List<(object Key, object? Value)> Tree(object? root, string leaf)
    {
        var list = new List<(object, object?)>();
        var seen = new HashSet<int>();
        void Walk(object? at, int depth)
        {
            if (depth > 100 || at is Ref r && !seen.Add(r.Num) || Get(at) is not Dict d) return;
            if (Get(d.At(leaf)) is Arr a) for (int i = 0; i + 1 < a.Count && list.Count < 2_000_000; i += 2) if (Get(a[i]) is { } key) list.Add((key, a[i + 1]));
            if (Get(d.At("Kids")) is Arr kids) foreach (var k in kids) Walk(k, depth + 1);
        }
        Walk(root, 0);
        return list;
    }
}
