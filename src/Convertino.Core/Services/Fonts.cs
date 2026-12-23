using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Convertino.Services;

/// <summary>
/// TTF / OTF ⇄ WOFF ⇄ WOFF2, a TTC collection → its fonts, and a specimen page. WOFF is zlib around the same tables;
/// WOFF2 is Brotli, and most files also store the outlines rearranged, which reading has to undo.
/// </summary>
public static class Fonts
{
    static readonly string[] Tags = ["cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post", "cvt ", "fpgm", "glyf", "loca", "prep", "CFF ", "VORG", "EBDT", "EBLC", "gasp", "hdmx", "kern", "LTSH", "PCLT", "VDMX", "vhea", "vmtx", "BASE", "GDEF", "GPOS", "GSUB", "EBSC", "JSTF", "MATH", "CBDT", "CBLC", "COLR", "CPAL", "SVG ", "sbix", "acnt", "avar", "bdat", "bloc", "bsln", "cvar", "fdsc", "feat", "fmtx", "fvar", "gvar", "hsty", "just", "lcar", "mort", "morx", "opbd", "prop", "trak", "Zapf", "Silf", "Glat", "Gloc", "Feat", "Sill"];
    const int Max = 200 << 20;

    sealed record Font(uint Flavor, List<(string Tag, byte[] Data)> Tables)
    {
        public byte[]? this[string t] => Tables.FirstOrDefault(x => x.Tag == t).Data;
        public string Ext => Flavor == 0x4F54544F ? "otf" : "ttf";
    }

    static IOException Bad => new(L.En("This font is damaged"));
    static ushort U16(ReadOnlySpan<byte> d, int o) => o >= 0 && o + 2 <= d.Length ? BinaryPrimitives.ReadUInt16BigEndian(d[o..]) : throw Bad;
    static uint U32(ReadOnlySpan<byte> d, int o) => o >= 0 && o + 4 <= d.Length ? BinaryPrimitives.ReadUInt32BigEndian(d[o..]) : throw Bad;
    static byte[] Cut(byte[] d, long at, long len) => at >= 0 && len >= 0 && at + len <= d.Length ? d.AsSpan((int)at, (int)len).ToArray() : throw Bad;

    public static async Task Convert(Job job, string to)
    {
        for (int i = 0; i < job.Inputs.Count; i++)
        {
            job.Token.ThrowIfCancellationRequested();
            job.Report(i, job.Inputs.Count, .2);
            var src = job.Inputs[i];
            await Task.Run(() =>
            {
                var fonts = Read(File.ReadAllBytes(src));
                foreach (var f in fonts)
                {
                    var ext = to is "ttf" or "otf" ? f.Ext : to;
                    var name = fonts.Count > 1 && Name(f) is { Length: > 0 } n ? n : null;
                    var dst = name == null ? Paths.Beside(src, ext) : Paths.Unique(Path.GetDirectoryName(src)!, name, ext);
                    File.WriteAllBytes(dst, to switch { "woff" => Woff(f), "woff2" => Woff2(f), _ => Sfnt(f) });
                    job.Outputs.Add(dst);
                }
            }, job.Token);
        }
        job.Summary = Images.SizeSummary(job);
    }

    static List<Font> Read(byte[] d)
    {
        uint sig = U32(d, 0);
        if (sig == 0x774F4646) return [ReadWoff(d)];
        if (sig == 0x774F4632) return [ReadWoff2(d)];
        if (sig == 0x74746366)
        {
            uint n = U32(d, 8);
            if (n is 0 or > 256) throw Bad;
            return [.. Enumerable.Range(0, (int)n).Select(i => ReadSfnt(d, (int)Math.Min(U32(d, 12 + i * 4), int.MaxValue)))];
        }
        return [ReadSfnt(d, 0)];
    }

    static Font ReadSfnt(byte[] d, int at)
    {
        uint fl = U32(d, at);
        if (fl is not (0x00010000 or 0x4F54544F or 0x74727565)) throw new IOException(L.En("This isn't a TrueType or OpenType font"));
        int n = U16(d, at + 4);
        return new(fl, [.. Enumerable.Range(0, n).Select(i => (Encoding.ASCII.GetString(d, at + 12 + i * 16, 4), Cut(d, U32(d, at + 20 + i * 16), U32(d, at + 24 + i * 16))))]);
    }

    internal static byte[] Assemble((string, byte[])[] tables) => Sfnt(new(0x00010000, [.. tables]));

    /// <summary>One plain TrueType font out of a file (the first of a collection), or null when it's something else (CFF outlines, damaged).</summary>
    internal static byte[]? TrueType(byte[] d)
    {
        try { return Read(d)[0] is { Flavor: not 0x4F54544F } f ? Sfnt(f) : null; }
        catch (IOException) { return null; }
    }

    /// <summary>Does the font have a glyph for every character of the text?</summary>
    internal static bool Covers(byte[] sfnt, string text)
    {
        var d = ReadSfnt(sfnt, 0).Tables.FirstOrDefault(t => t.Tag == "cmap").Data;
        if (d == null) return false;
        var maps = Enumerable.Range(0, U16(d, 2)).Select(i => (int)Math.Min(U32(d, 8 + i * 8), int.MaxValue)).Where(o => U16(d, o) is 4 or 12).ToList();
        bool Has(int c) => maps.Any(o =>
        {
            if (U16(d, o) == 12)
            {
                for (long i = 0, n = U32(d, o + 12); i < n; i++)
                    if (U32(d, (int)(o + 16 + i * 12)) is var a && a <= c && c <= U32(d, (int)(o + 20 + i * 12))) return U32(d, (int)(o + 24 + i * 12)) + (c - a) != 0;
                return false;
            }
            int seg = U16(d, o + 6), ends = o + 14, starts = ends + seg + 2;
            for (int i = 0; i < seg; i += 2)
            {
                if (c > U16(d, ends + i)) continue;
                if (c < U16(d, starts + i)) return false;
                int range = U16(d, starts + seg * 2 + i);
                if (range == 0) return (c + U16(d, starts + seg + i) & 0xFFFF) != 0;
                return U16(d, starts + seg * 2 + i + range + (c - U16(d, starts + i)) * 2) != 0;
            }
            return false;
        });
        return text.EnumerateRunes().Where(r => r.Value > 32 && r.Value != 0xA0).Distinct().All(r => Has(r.Value));
    }

    static byte[] Unpack(Stream s, long size)
    {
        if (size is < 0 or > Max) throw Bad;
        var b = new byte[size];
        using (s) try { s.ReadExactly(b); } catch (Exception e) when (e is EndOfStreamException or InvalidDataException or InvalidOperationException) { throw Bad; }
        return b;
    }

    static Font ReadWoff(byte[] d)
    {
        int n = U16(d, 12);
        return new(U32(d, 4), [.. Enumerable.Range(0, n).Select(i =>
        {
            int o = 44 + i * 20;
            uint len = U32(d, o + 8), orig = U32(d, o + 12);
            var raw = Cut(d, U32(d, o + 4), len);
            return (Encoding.ASCII.GetString(d, o, 4), len < orig ? Unpack(new ZLibStream(new MemoryStream(raw), CompressionMode.Decompress), orig) : raw);
        })]);
    }

    static uint Sum(ReadOnlySpan<byte> d)
    {
        uint s = 0;
        int i = 0;
        for (; i + 4 <= d.Length; i += 4) s += BinaryPrimitives.ReadUInt32BigEndian(d[i..]);
        if (i < d.Length) { Span<byte> t = stackalloc byte[4]; t.Clear(); d[i..].CopyTo(t); s += BinaryPrimitives.ReadUInt32BigEndian(t); }
        return s;
    }

    sealed class Out : MemoryStream
    {
        public void U8(int v) => WriteByte((byte)v);
        public void U16(int v) { U8(v >> 8); U8(v); }
        public void U32(uint v) { U16((int)(v >> 16)); U16((int)(v & 0xFFFF)); }
        public void Pad() { while (Length % 4 != 0) WriteByte(0); }
    }

    static byte[] Sfnt(Font f)
    {
        var t = f.Tables.OrderBy(x => x.Tag, StringComparer.Ordinal).Select(x => (x.Tag, Data: x.Tag == "head" && x.Data.Length >= 12 ? Zeroed(x.Data) : x.Data)).ToList();
        var o = new Out();
        int pow = 1, log = 0;
        while (pow * 2 <= t.Count) { pow *= 2; log++; }
        o.U32(f.Flavor); o.U16(t.Count); o.U16(pow * 16); o.U16(log); o.U16(t.Count * 16 - pow * 16);
        uint at = (uint)(12 + t.Count * 16), headAt = 0;
        foreach (var (tag, data) in t)
        {
            if (tag == "head") headAt = at;
            o.Write(Encoding.ASCII.GetBytes(tag)); o.U32(Sum(data)); o.U32(at); o.U32((uint)data.Length);
            at += (uint)(data.Length + 3 & ~3);
        }
        foreach (var (_, data) in t) { o.Write(data); o.Pad(); }
        var res = o.ToArray();
        if (headAt > 0) BinaryPrimitives.WriteUInt32BigEndian(res.AsSpan((int)headAt + 8), 0xB1B0AFBA - Sum(res));
        return res;
        static byte[] Zeroed(byte[] h) { var c = (byte[])h.Clone(); c.AsSpan(8, 4).Clear(); return c; }
    }

    static byte[] Woff(Font f)
    {
        var t = f.Tables.OrderBy(x => x.Tag, StringComparer.Ordinal).ToList();
        var body = new Out();
        var dir = new Out();
        uint at = (uint)(44 + t.Count * 20), total = (uint)(12 + t.Count * 16);
        foreach (var (tag, data) in t)
        {
            var ms = new MemoryStream();
            using (var zs = new ZLibStream(ms, CompressionLevel.SmallestSize, true)) zs.Write(data);
            var p = ms.Length < data.Length ? ms.ToArray() : data;
            dir.Write(Encoding.ASCII.GetBytes(tag)); dir.U32(at + (uint)body.Length); dir.U32((uint)p.Length); dir.U32((uint)data.Length); dir.U32(Sum(data));
            body.Write(p); body.Pad();
            total += (uint)(data.Length + 3 & ~3);
        }
        var o = new Out();
        o.U32(0x774F4646); o.U32(f.Flavor); o.U32((uint)(44 + dir.Length + body.Length)); o.U16(t.Count); o.U16(0); o.U32(total); o.U16(1); o.U16(0);
        for (int i = 0; i < 5; i++) o.U32(0);
        o.Write(dir.ToArray()); o.Write(body.ToArray());
        return o.ToArray();
    }

    static byte[] Woff2(Font f)
    {
        // loca right after glyf; the signature wouldn't survive anyway
        var t = f.Tables.Where(x => x.Tag is not ("DSIG" or "loca")).OrderBy(x => x.Tag, StringComparer.Ordinal).ToList();
        if (f["loca"] is { } loca) t.Insert(t.FindIndex(x => x.Tag == "glyf") + 1, ("loca", loca));
        var dir = new Out();
        var raw = new MemoryStream();
        uint total = (uint)(12 + t.Count * 16);
        foreach (var (tag, data) in t)
        {
            int k = Array.IndexOf(Tags, tag);
            // version 3 of glyf / loca = stored as they are
            dir.U8((k < 0 ? 63 : k) | (tag is "glyf" or "loca" ? 0xC0 : 0));
            if (k < 0) dir.Write(Encoding.ASCII.GetBytes(tag));
            uint v = (uint)data.Length;
            for (int s = 28; s >= 0; s -= 7) if (v >> s != 0 || s == 0) dir.U8((int)(v >> s & 0x7F) | (s > 0 ? 0x80 : 0));
            raw.Write(data);
            total += (uint)(data.Length + 3 & ~3);
        }
        var packed = new MemoryStream();
        using (var b = new BrotliStream(packed, CompressionLevel.SmallestSize, true)) b.Write(raw.ToArray());
        var o = new Out();
        o.U32(0x774F4632); o.U32(f.Flavor);
        o.U32((uint)(48 + dir.Length + packed.Length + 3 & ~3)); o.U16(t.Count); o.U16(0); o.U32(total); o.U32((uint)packed.Length); o.U16(1); o.U16(0);
        for (int i = 0; i < 5; i++) o.U32(0);
        o.Write(dir.ToArray()); o.Write(packed.ToArray()); o.Pad();
        return o.ToArray();
    }

    static Font ReadWoff2(byte[] d)
    {
        uint flavor = U32(d, 4);
        if (flavor == 0x74746366) throw new IOException(L.En("WOFF2 collections aren't supported"));
        int n = U16(d, 12), p = 48;
        uint Base128() { uint v = 0; for (int i = 0; i < 5; i++) { if (p >= d.Length) throw Bad; byte b = d[p++]; v = v << 7 | (uint)(b & 0x7F); if ((b & 0x80) == 0) return v; } throw Bad; }
        var dir = new List<(string Tag, int Ver, uint Orig, uint Len)>();
        long all = 0;
        for (int i = 0; i < n; i++)
        {
            if (p >= d.Length) throw Bad;
            int fl = d[p++], k = fl & 63, ver = fl >> 6;
            string tag;
            if (k == 63) { tag = Encoding.ASCII.GetString(Cut(d, p, 4)); p += 4; } else if (k < Tags.Length) tag = Tags[k]; else throw Bad;
            uint orig = Base128(), len = tag is "glyf" or "loca" ? ver == 3 ? orig : Base128() : ver == 0 ? orig : Base128();
            dir.Add((tag, ver, orig, len));
            all += len;
        }
        var raw = Unpack(new BrotliStream(new MemoryStream(Cut(d, p, U32(d, 20))), CompressionMode.Decompress), all);
        var tables = new List<(string, byte[])>();
        byte[]? glyf = null, loca = null;
        bool wide = false;
        short[]? xMin = null;
        byte[]? hhea = null, hmtx = null;
        int glyphs = 0;
        long at = 0;
        foreach (var (tag, ver, _, len) in dir)
        {
            var data = Cut(raw, at, len);
            at += len;
            if (tag == "glyf" && ver == 0) (glyf, loca, xMin, glyphs, wide) = Outlines(data);
            else if (tag == "loca" && ver == 0) { }
            else if (tag == "hmtx" && ver == 1) hmtx = data;
            else { if (tag == "hhea") hhea = data; tables.Add((tag, data)); }
        }
        if (glyf != null)
        {
            tables.Add(("glyf", glyf)); tables.Add(("loca", loca!));
            int hi = tables.FindIndex(t => t.Item1 == "head");
            if (hi >= 0 && tables[hi].Item2.Length >= 52) { var hd = (byte[])tables[hi].Item2.Clone(); hd[50] = 0; hd[51] = (byte)(wide ? 1 : 0); tables[hi] = ("head", hd); }
        }
        if (hmtx != null)
        {
            // left side bearings left out because they equal xMin
            if (xMin == null || hhea == null || hmtx.Length < 1) throw Bad;
            int fl = hmtx[0], long_ = U16(hhea, 34), q = 1;
            var adv = new ushort[long_];
            for (int i = 0; i < long_; i++, q += 2) adv[i] = U16(hmtx, q);
            var o = new Out();
            var lsb = new short[glyphs];
            for (int i = 0; i < glyphs; i++) if ((i < long_ ? fl & 1 : fl & 2) != 0) lsb[i] = xMin[i]; else { lsb[i] = (short)U16(hmtx, q); q += 2; }
            for (int i = 0; i < glyphs; i++) { if (i < long_) o.U16(adv[i]); o.U16(lsb[i]); }
            tables.Add(("hmtx", o.ToArray()));
        }
        return new(flavor, tables);
    }

    /// <summary>Undo WOFF2's rearranged glyf table (W3C WOFF2 §5.1).</summary>
    static (byte[] Glyf, byte[] Loca, short[] XMin, int Count, bool Wide) Outlines(byte[] d)
    {
        int opts = U16(d, 2), n = U16(d, 4), fmt = U16(d, 6);
        var at = new long[8];
        at[0] = 36;
        for (int i = 0; i < 7; i++) at[i + 1] = at[i] + U32(d, 8 + i * 4);
        if (at[7] > d.Length) throw Bad;
        int cont = (int)at[0], pts = (int)at[1], flg = (int)at[2], gly = (int)at[3], comp = (int)at[4], bbox = (int)at[5], ins = (int)at[6];
        int overlap = (opts & 1) != 0 ? (int)at[7] : -1;
        int map = bbox;
        bbox += (n + 31 >> 5) * 4;
        int B(ref int p) => p >= 0 && p < d.Length ? d[p++] : throw Bad;
        int U255(ref int p) { int c = B(ref p); return c == 253 ? B(ref p) << 8 | B(ref p) : c == 255 ? B(ref p) + 253 : c == 254 ? B(ref p) + 506 : c; }
        var o = new Out();
        var offsets = new List<long>(n + 1);
        var xs = new short[n];
        for (int g = 0; g < n; g++)
        {
            offsets.Add(o.Length);
            int nc = (short)U16(d, cont);
            cont += 2;
            bool has = (d[map + (g >> 3)] & 0x80 >> (g & 7)) != 0;
            if (nc == 0) { if (has) throw Bad; continue; }
            if (nc < 0)
            {
                int start = comp;
                bool more, instr = false;
                do { int fl = U16(d, comp); comp += 4 + ((fl & 1) != 0 ? 4 : 2) + ((fl & 8) != 0 ? 2 : (fl & 0x40) != 0 ? 4 : (fl & 0x80) != 0 ? 8 : 0); more = (fl & 0x20) != 0; instr |= (fl & 0x100) != 0; } while (more);
                if (!has) throw Bad;
                o.U16(0xFFFF);
                xs[g] = (short)U16(d, bbox);
                o.Write(Cut(d, bbox, 8)); bbox += 8;
                o.Write(Cut(d, start, comp - start));
                if (instr) { int len = U255(ref gly); o.U16(len); o.Write(Cut(d, ins, len)); ins += len; }
                o.Pad();
                continue;
            }
            var ends = new int[nc];
            int total = 0;
            for (int i = 0; i < nc; i++) { total += U255(ref pts); ends[i] = total - 1; }
            if (total > 65535) throw Bad;
            var px = new int[total];
            var py = new int[total];
            var on = new bool[total];
            int x = 0, y = 0;
            for (int i = 0; i < total; i++)
            {
                int fl = B(ref flg), dx, dy;
                on[i] = (fl & 0x80) == 0;
                fl &= 0x7F;
                static int S(int f, int v) => (f & 1) != 0 ? v : -v;
                if (fl < 10) { dx = 0; dy = S(fl, ((fl & 14) << 7) + B(ref gly)); }
                else if (fl < 20) { dx = S(fl, ((fl - 10 & 14) << 7) + B(ref gly)); dy = 0; }
                else if (fl < 84) { int b0 = fl - 20, b1 = B(ref gly); dx = S(fl, 1 + (b0 & 0x30) + (b1 >> 4)); dy = S(fl >> 1, 1 + ((b0 & 0x0C) << 2) + (b1 & 15)); }
                else if (fl < 120) { int b0 = fl - 84; dx = S(fl, 1 + (b0 / 12 << 8) + B(ref gly)); dy = S(fl >> 1, 1 + (b0 % 12 >> 2 << 8) + B(ref gly)); }
                else if (fl < 124) { int b1 = B(ref gly), b2 = B(ref gly), b3 = B(ref gly); dx = S(fl, (b1 << 4) + (b2 >> 4)); dy = S(fl >> 1, ((b2 & 15) << 8) + b3); }
                else { dx = S(fl, (B(ref gly) << 8) + B(ref gly)); dy = S(fl >> 1, (B(ref gly) << 8) + B(ref gly)); }
                px[i] = x += dx;
                py[i] = y += dy;
            }
            int il = U255(ref gly);
            o.U16(nc);
            if (has) { xs[g] = (short)U16(d, bbox); o.Write(Cut(d, bbox, 8)); bbox += 8; }
            else
            {
                int x0 = total > 0 ? px.Min() : 0, y0 = total > 0 ? py.Min() : 0;
                xs[g] = (short)x0;
                o.U16(x0); o.U16(y0); o.U16(total > 0 ? px.Max() : 0); o.U16(total > 0 ? py.Max() : 0);
            }
            foreach (var e in ends) o.U16(e);
            o.U16(il); o.Write(Cut(d, ins, il)); ins += il;
            bool ov = overlap >= 0 && (Cut(d, overlap + (g >> 3), 1)[0] & 0x80 >> (g & 7)) != 0;
            var xo = new Out();
            var yo = new Out();
            int lx = 0, ly = 0;
            for (int i = 0; i < total; i++)
            {
                int fl = (on[i] ? 1 : 0) | (i == 0 && ov ? 0x40 : 0), dx = px[i] - lx, dy = py[i] - ly;
                (lx, ly) = (px[i], py[i]);
                if (dx == 0) fl |= 0x10; else if (Math.Abs(dx) < 256) { fl |= 2 | (dx > 0 ? 0x10 : 0); xo.U8(Math.Abs(dx)); } else xo.U16(dx);
                if (dy == 0) fl |= 0x20; else if (Math.Abs(dy) < 256) { fl |= 4 | (dy > 0 ? 0x20 : 0); yo.U8(Math.Abs(dy)); } else yo.U16(dy);
                o.U8(fl);
            }
            o.Write(xo.ToArray()); o.Write(yo.ToArray()); o.Pad();
            if (o.Length > Max) throw Bad;
        }
        offsets.Add(o.Length);
        // rebuilt outlines can come out a little bigger than the originals and outgrow the short offsets
        bool wide = fmt != 0 || o.Length > 131070;
        var loca = new Out();
        foreach (var at0 in offsets) if (wide) loca.U32((uint)at0); else loca.U16((int)(at0 / 2));
        return (o.ToArray(), loca.ToArray(), xs, n, wide);
    }

    static string Name(Font f)
    {
        if (f["name"] is not { } d) return "";
        int n = U16(d, 2), str = U16(d, 4);
        string best = "";
        for (int i = 0; i < n; i++)
        {
            int o = 6 + i * 12, pid = U16(d, o), id = U16(d, o + 6);
            if (id != 4) continue;
            var raw = Cut(d, str + U16(d, o + 10), U16(d, o + 8));
            if (pid is 3 or 0) return Encoding.BigEndianUnicode.GetString(raw);
            best = Encoding.Latin1.GetString(raw);
        }
        return best;
    }

    public static string Specimen(string src)
    {
        var fonts = Read(File.ReadAllBytes(src));
        var css = new StringBuilder(".f{break-before:page}.f:first-child{break-before:auto}h1{font-size:30pt;font-weight:normal;margin:0 0 4mm;line-height:1.1}small{font-family:'Segoe UI',Arial,sans-serif;color:#888;font-size:8pt;display:block;margin-top:4mm}p{margin:0;overflow-wrap:break-word}");
        var sb = new StringBuilder();
        for (int i = 0; i < Math.Min(fonts.Count, 20); i++)
        {
            css.Append($"@font-face{{font-family:f{i};src:url(data:font/{fonts[i].Ext};base64,{System.Convert.ToBase64String(Sfnt(fonts[i]))})}}.f{i}{{font-family:f{i},'Segoe UI',sans-serif}}");
            var name = Name(fonts[i]) is { Length: > 0 } n ? n : Path.GetFileNameWithoutExtension(src);
            sb.Append($"<div class=\"f f{i}\"><h1>{Html.Esc(name)}</h1><p style=\"font-size:20pt\">ABCDEFGHIJKLMNOPQRSTUVWXYZ<br>abcdefghijklmnopqrstuvwxyz<br>0123456789 !?&amp;@#%()[]{{}}</p><p style=\"font-size:18pt;margin-top:4mm\">АБВГДЕЁЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯ<br>Əə Ğğ İı Öö Üü Çç Şş · ÄÖÜß · ÉÈÊ · Ññ</p>"
                + string.Concat(new[] { 10, 14, 18, 24, 36, 48 }.Select(s => $"<small>{s} pt</small><p style=\"font-size:{s}pt;line-height:1.15\">The quick brown fox jumps over the lazy dog</p>")) + "</div>");
        }
        return Docs.Shell(Path.GetFileNameWithoutExtension(src), sb.ToString(), css.ToString());
    }
}
