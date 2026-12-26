using System.Security.Cryptography;
using System.Text;

namespace Convertino.Services.RawPdf;

/// <summary>Values as PDF text.</summary>
static class Text
{
    static void Ascii(Stream o, string s) { foreach (var c in s) o.WriteByte((byte)c); }

    public static void Put(Stream o, object? v, Func<byte[], byte[]>? hide = null)
    {
        switch (v)
        {
            case null: Ascii(o, "null"); break;
            case bool b: Ascii(o, b ? "true" : "false"); break;
            case long l: Ascii(o, l.ToString(System.Globalization.CultureInfo.InvariantCulture)); break;
            case Real r: Ascii(o, r.Text); break;
            case Ref r: Ascii(o, $"{r.Num} {r.Gen} R"); break;
            case Name n:
                o.WriteByte((byte)'/');
                foreach (var c in n.V)
                    if (c is <= ' ' or >= (char)127 or '#' or '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%') Ascii(o, $"#{(int)c & 255:X2}"); else o.WriteByte((byte)c);
                break;
            case Str s:
            {
                var bytes = hide == null ? s.Bytes : hide(s.Bytes);
                if (s.Hex) { Ascii(o, "<"); Ascii(o, Convert.ToHexString(bytes)); Ascii(o, ">"); break; }
                o.WriteByte((byte)'(');
                foreach (var c in bytes)
                {
                    if (c is (byte)'(' or (byte)')' or (byte)'\\') o.WriteByte((byte)'\\');
                    if (c == '\r') Ascii(o, "\\r"); else if (c == '\n') Ascii(o, "\\n"); else o.WriteByte(c);
                }
                o.WriteByte((byte)')');
                break;
            }
            case Arr a:
                o.WriteByte((byte)'[');
                for (int i = 0; i < a.Count; i++) { if (i > 0) o.WriteByte((byte)' '); Put(o, a[i], hide); }
                o.WriteByte((byte)']');
                break;
            case Dict d:
                Ascii(o, "<<");
                foreach (var (k, i) in d) { Put(o, new Name(k)); o.WriteByte((byte)' '); Put(o, i, hide); }
                Ascii(o, ">>");
                break;
            default: throw new InvalidOperationException("not a PDF value: " + v.GetType().Name);
        }
    }

    /// <summary>"12 0 obj … endobj".</summary>
    public static void Object(Stream o, Ref id, object? v, Crypt? crypt)
    {
        Ascii(o, $"{id.Num} {id.Gen} obj\n");
        Func<byte[], byte[]>? hide = crypt == null ? null : b => crypt.Encrypt(b, id, false);
        if (v is Strm s)
        {
            var data = s.Raw();
            if (crypt != null && crypt.Covers(s)) data = crypt.Encrypt(data.Span, id, true);
            Put(o, new Dict(s.D) { ["Length"] = (long)data.Length }, hide);
            Ascii(o, "\nstream\n");
            o.Write(data.Span);
            Ascii(o, "\nendstream");
        }
        else Put(o, v, hide);
        Ascii(o, "\nendobj\n");
    }

    /// <summary>A cross-reference stream for these places (kind, where, index).</summary>
    public static Strm Xref(Dict trailer, SortedDictionary<int, Doc.Entry> list)
    {
        var index = new Arr();
        using var rows = new MemoryStream();
        int from = -2, last = -2;
        foreach (var (n, e) in list)
        {
            if (n != last + 1) { if (from >= 0) { index.Add((long)from); index.Add((long)(last - from + 1)); } from = n; }
            last = n;
            rows.WriteByte((byte)e.Kind);
            for (int i = 3; i >= 0; i--) rows.WriteByte((byte)(e.Where >> 8 * i));
            rows.WriteByte((byte)(e.Index >> 8));
            rows.WriteByte((byte)e.Index);
        }
        index.Add((long)from);
        index.Add((long)(last - from + 1));
        return Strm.Pack(new Dict(trailer) { ["Type"] = new Name("XRef"), ["W"] = new Arr([1L, 4L, 2L]), ["Index"] = index }, rows.ToArray());
    }

    public static void Table(Stream o, SortedDictionary<int, Doc.Entry> list, Dict trailer)
    {
        Ascii(o, "xref\n");
        var nums = list.Keys.ToList();
        for (int i = 0; i < nums.Count;)
        {
            int j = i;
            while (j + 1 < nums.Count && nums[j + 1] == nums[j] + 1) j++;
            Ascii(o, $"{nums[i]} {j - i + 1}\n");
            for (; i <= j; i++) Ascii(o, list[nums[i]] is { Kind: 1 } e ? $"{e.Where:D10} {e.Index:D5} n\r\n" : "0000000000 65535 f\r\n");
        }
        Ascii(o, "trailer\n");
        Put(o, trailer);
        Ascii(o, "\n");
    }
}

/// <summary>A new PDF, written object by object. Small objects go into packed streams when the sources did that too.</summary>
sealed class NewPdf
{
    readonly Stream _o;
    readonly bool _pack;
    readonly Crypt? _crypt;
    readonly SortedDictionary<int, Doc.Entry> _at = new() { [0] = default };
    readonly List<(int Num, byte[] Data)> _waiting = [];
    int _next = 1;

    public NewPdf(Stream o, string version, bool pack, Crypt? crypt)
    {
        (_o, _pack, _crypt) = (o, pack, crypt);
        o.Write(Encoding.ASCII.GetBytes($"%PDF-{version}\n%"));
        o.Write([0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);
    }

    public int Reserve() => _next++;
    public Ref Add(object? v) { int n = Reserve(); Write(n, v); return new(n, 0); }

    public void Write(int num, object? v)
    {
        if (!_pack || v is Strm) { Plain(num, v, _crypt); return; }
        using var ms = new MemoryStream();
        Text.Put(ms, v);
        _waiting.Add((num, ms.ToArray()));
        if (_waiting.Count >= 200) Flush();
    }

    void Plain(int num, object? v, Crypt? crypt)
    {
        _at[num] = new(1, checked((int)_o.Position), 0);
        Text.Object(_o, new(num, 0), v, crypt);
    }

    void Flush()
    {
        if (_waiting.Count == 0) return;
        var head = new StringBuilder();
        using var body = new MemoryStream();
        int num = Reserve();
        for (int i = 0; i < _waiting.Count; i++)
        {
            head.Append(_waiting[i].Num).Append(' ').Append(body.Length).Append(' ');
            body.Write(_waiting[i].Data);
            body.WriteByte((byte)'\n');
            _at[_waiting[i].Num] = new(2, num, i);
        }
        var h = Encoding.ASCII.GetBytes(head.ToString());
        Plain(num, Strm.Pack(new Dict { ["Type"] = new Name("ObjStm"), ["N"] = (long)_waiting.Count, ["First"] = (long)h.Length }, [.. h, .. body.ToArray()]), _crypt);
        _waiting.Clear();
    }

    public void Finish(Dict trailer, Dict? encrypt, byte[]? firstId)
    {
        Flush();
        var fresh = RandomNumberGenerator.GetBytes(16);
        trailer["ID"] = new Arr([new Str(firstId ?? fresh, true), new Str(fresh, true)]);
        if (encrypt != null) { int n = Reserve(); Plain(n, encrypt, null); trailer["Encrypt"] = new Ref(n, 0); }
        int at;
        if (_pack)
        {
            int n = Reserve();
            at = checked((int)_o.Position);
            _at[n] = new(1, at, 0);
            trailer["Size"] = (long)_next;
            Text.Object(_o, new(n, 0), Text.Xref(trailer, _at), null);
        }
        else
        {
            trailer["Size"] = (long)_next;
            for (int i = 0; i < _next; i++) _at.TryAdd(i, default);
            at = checked((int)_o.Position);
            Text.Table(_o, _at, trailer);
        }
        _o.Write(Encoding.ASCII.GetBytes($"startxref\n{at}\n%%EOF\n"));
    }
}

/// <summary>A result that nobody sees before it is whole, and that takes the place of nothing.</summary>
static class NewFile
{
    /// <summary>Writes "dir/stem suffix.pdf", or the next free name, and returns it.</summary>
    /// <param name="write">Fills the file; when that fails nothing is left behind.</param>
    public static string Beside(string src, string suffix, Action<FileStream> write)
    {
        // a name nobody else has, and never opened if it is there: what lies in the folder may be somebody's file, or a link to one
        var half = Path.Combine(Path.GetDirectoryName(Paths.Beside(src, "pdf", suffix))!, $".convertino-{Guid.NewGuid():N}.part");
        var f = new FileStream(half, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
        try
        {
            using (f) write(f);
            for (int tries = 0, next = 1; ; tries++)
            {
                var dst = Paths.Beside(src, "pdf", next == 1 ? suffix : $"{suffix} ({next})");
                // a link that leads nowhere doesn't count as a file, but the name is taken
                if (tries < 20 && new FileInfo(dst).LinkTarget != null) { next++; continue; }
                try { File.Move(half, dst, false); return dst; }
                catch (IOException) when (tries < 20 && File.Exists(dst)) { } // somebody took the name just now: the next one
            }
        }
        catch { try { File.Delete(half); } catch (Exception ex) { Log.Error("half a PDF", ex); } throw; }
    }
}
