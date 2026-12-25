using System.IO.Compression;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Convertino.Services;

/// <summary>
/// Opening a PDF with PDFsharp. Its parser calls itself for every [ and &lt;&lt; inside another, and running out of stack ends the
/// whole process, so a file nested absurdly deep (never a real one, made to crash programs) is refused before it is parsed.
/// </summary>
static class PdfSafe
{
    const int Deepest = 500;

    public static PdfDocument Open(string path, PdfDocumentOpenMode mode, string? password = null)
    {
        Check(path);
        try { return password == null ? PdfReader.Open(path, mode) : PdfReader.Open(path, password, mode); }
        // what PDFsharp does with a list of pages that names one which isn't there
        catch (Exception ex) when (ex is NullReferenceException or InvalidCastException) { throw new IOException(L.En("The list of pages in this PDF is damaged. Save it once from the Pages window, then use that copy"), ex); }
    }

    public static void Check(string path)
    {
        if (new FileInfo(path).Length > 1L << 30) return;
        var b = File.ReadAllBytes(path);
        int depth = 0;
        for (int i = 0; i < b.Length; i++)
        {
            Step(b, ref i, ref depth);
            if (b[i] != 's' || !b.AsSpan(i).StartsWith("stream"u8) || i > 2 && b.AsSpan(i - 3, 3).SequenceEqual("end"u8)) continue;
            // the data of a stream isn't parsed as objects, unless it's a packed bundle of them
            int from = i + 6;
            while (from < b.Length && b[from] is (byte)'\r' or (byte)'\n' && from < i + 8) from++;
            int len = b.AsSpan(from).IndexOf("endstream"u8);
            if (len < 0) len = b.Length - from;
            if (b.AsSpan(Math.Max(0, i - 400), Math.Min(400, i)).IndexOf("/ObjStm"u8) >= 0) Packed(b, from, len);
            else Loose(b.AsSpan(from, len));
            i = from + len;
        }
    }

    static void Step(ReadOnlySpan<byte> b, ref int i, ref int depth)
    {
        switch (b[i])
        {
            case (byte)'[': depth++; break;
            case (byte)']': if (depth > 0) depth--; break;
            case (byte)'<' when i + 1 < b.Length && b[i + 1] == '<': depth++; i++; break;
            case (byte)'>' when i + 1 < b.Length && b[i + 1] == '>': if (depth > 0) depth--; i++; break;
        }
        if (depth > Deepest) throw new IOException(L.En("This PDF is damaged, or made to crash programs: it wasn't opened"));
    }

    /// <summary>Other data, where brackets come up by chance: only an unbroken run of text counts.</summary>
    static void Loose(ReadOnlySpan<byte> b)
    {
        int depth = 0;
        for (int i = 0; i < b.Length; i++)
            if (b[i] >= 0x7f || b[i] < 9) depth = 0; else Step(b, ref i, ref depth);
    }

    static void Packed(byte[] b, int from, int len)
    {
        try
        {
            using var z = new ZLibStream(new MemoryStream(b, from, len), CompressionMode.Decompress);
            var buf = new byte[1 << 16];
            int depth = 0, keep = 0;
            for (long total = 0; total < 256L << 20;)
            {
                int n = z.Read(buf, keep, buf.Length - keep);
                if (n == 0) break;
                total += n;
                n += keep;
                // the last byte waits for the next piece: it may be half of a <<
                for (int i = 0; i < n - 1; i++) Step(buf.AsSpan(0, n), ref i, ref depth);
                keep = 0;
                if (buf[n - 1] is (byte)'<' or (byte)'>' && !(n > 1 && buf[n - 2] == buf[n - 1])) { buf[0] = buf[n - 1]; keep = 1; }
                else if (buf[n - 1] is (byte)'[' or (byte)']') { int i = n - 1; Step(buf.AsSpan(0, n), ref i, ref depth); }
            }
        }
        catch (InvalidDataException) { } // encrypted or damaged: the parser says so itself
    }

    /// <summary>Save, and leave no half a file behind when that fails.</summary>
    public static void Keep(this PdfDocument doc, string dst)
    {
        try { doc.Save(dst); }
        catch { try { File.Delete(dst); } catch (Exception ex) { Log.Error("half a PDF", ex); } throw; }
    }
}
