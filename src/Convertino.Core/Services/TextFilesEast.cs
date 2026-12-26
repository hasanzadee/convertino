using System.Text;

namespace Convertino.Services;

/// <summary>
/// The old encodings of Japanese, Chinese and Korean: two bytes for a character. Read as a Western or Russian code page they
/// give letters that look like a language and aren't. Each is taken only when every byte fits and the text has what that
/// language can't be written without, so a Russian or Turkish file never becomes a Chinese one.
/// </summary>
static class TextFilesEast
{
    public static Encoding? Detect(ReadOnlySpan<byte> all)
    {
        var b = all[..Math.Min(all.Length, 200_000)];
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        int high = 0;
        foreach (var c in b) if (c >= 0x80) high++;
        if (high < 4) return null;
        // Japanese: a third and more of it are the signs of its own syllabaries, full of width
        foreach (var page in new[] { 932, 51932 })
            if (Read(b, page) is { } s && s.Count(c => c is >= '\u3041' and <= '\u30FE') >= 4 && Share(s, c => c is >= '\u3041' and <= '\u30FE') >= .2 && Share(s, c => c is >= '\uFF61' and <= '\uFF9F') < .2) return Encoding.GetEncoding(page);
        if (!Low(b)) return null;
        // Korean: nearly all of it syllables, and those of KS X 1001 start with B0 to C8
        if (Read(b, 949) is { } ko && Share(ko, c => c is >= '\uAC00' and <= '\uD7A3') >= .8 && Pairs(b, 0xB0, 0xC8) >= .8 && ko.Count(c => c is >= '\uAC00' and <= '\uD7A3') >= 6) return Encoding.GetEncoding(949);
        // Chinese: characters of the first, common half, and its own full stop or comma, or no space in a long stretch
        if (Read(b, 54936) is { } zh && Pairs(b, 0xB0, 0xD7) >= .7 && (zh.AsSpan().ContainsAny("，。、：；！？") || Long(b))) return Encoding.GetEncoding(54936);
        if (Read(b, 950) is { } tw && Share(tw, c => c is >= '\u4E00' and <= '\u9FFF') >= .7 && Pairs(b, 0xA4, 0xC6) >= .7 && tw.AsSpan().ContainsAny("，。、：；！？")) return Encoding.GetEncoding(950);
        return null;
    }

    /// <summary>The text if every byte fits; the last character may be cut in two.</summary>
    static string? Read(ReadOnlySpan<byte> b, int page)
    {
        var e = Encoding.GetEncoding(page, EncoderFallback.ReplacementFallback, DecoderFallback.ExceptionFallback);
        for (int cut = 0; cut < 2; cut++)
            try { var s = e.GetString(b[..^cut]); return s.Any(c => c is >= '\uE000' and <= '\uF8FF' || c < ' ' && c is not ('\r' or '\n' or '\t' or '\f' or '\u001A')) ? null : s; }
            catch (DecoderFallbackException) { }
        return null;
    }

    static double Share(string s, Func<char, bool> what)
    {
        int all = 0, n = 0;
        foreach (var c in s) if (c >= 0x80) { all++; if (what(c)) n++; }
        return all == 0 ? 0 : (double)n / all;
    }

    /// <summary>How many of the two-byte characters begin with a byte in this range.</summary>
    static double Pairs(ReadOnlySpan<byte> b, byte from, byte to)
    {
        int all = 0, n = 0;
        for (int i = 0; i + 1 < b.Length; i++) if (b[i] >= 0x81) { all++; if (b[i] >= from && b[i] <= to) n++; i++; }
        return all == 0 ? 0 : (double)n / all;
    }

    /// <summary>
    /// Second bytes below C0 are a third of these languages'. In the Western and Russian code pages every letter lies above it,
    /// so a word of capitals (БАГДАД, ÄÖÜ), which would do as Korean otherwise, has none.
    /// </summary>
    static bool Low(ReadOnlySpan<byte> b)
    {
        int all = 0, n = 0;
        for (int i = 0; i + 1 < b.Length; i++) if (b[i] >= 0x81) { all++; if (b[i + 1] < 0xC0) n++; i++; }
        return n > 0 && n * 10 >= all;
    }

    /// <summary>Forty bytes and more without a space or a sign: no word of an alphabet is that long.</summary>
    static bool Long(ReadOnlySpan<byte> b)
    {
        int run = 0;
        foreach (var c in b) if (c < 0x80) run = 0; else if (++run >= 40) return true;
        return false;
    }
}
