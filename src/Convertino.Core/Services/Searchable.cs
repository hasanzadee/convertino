using System.Text;
using ImageMagick;
using PdfSharp.Pdf;

namespace Convertino.Services;

/// <summary>
/// Scan → a PDF you can search and copy from: the words OCR found, invisible, over where they are in the picture.
/// The page itself isn't redrawn or recompressed, and pages that have real text stay as they are.
/// </summary>
public static class Searchable
{
    public static bool Available => !OperatingSystem.IsLinux() || Tesseract.Available;

    public static async Task Run(Job job)
    {
        int read = 0, kept = 0, words = 0;
        if (job.Inputs.All(f => Kinds.Of(f) == Kind.Image))
        {
            var first = job.Inputs[0];
            var dst = Paths.Unique(Path.GetDirectoryName(first)!, Path.GetFileNameWithoutExtension(first) + (job.Inputs.Count > 1 ? $" +{job.Inputs.Count - 1}" : "") + " (searchable)", "pdf");
            var tmp = Path.Combine(Paths.Temp, $"scan-{Guid.NewGuid():N}.pdf");
            try
            {
                await Task.Run(() => Pdfs.WriteImagesPdf(job.Inputs, tmp, new Job { Inputs = job.Inputs, Action = job.Action, Token = job.Token }), job.Token);
                using var doc = PdfInk.Open(tmp);
                var layer = new Layer(doc);
                for (int i = 0; i < job.Inputs.Count; i++)
                {
                    job.Report(i, job.Inputs.Count, .3);
                    var src = job.Inputs[i];
                    words += await layer.Add(doc.Pages[i], await Task.Run(() => Picture(src), job.Token), job.Token);
                    read++;
                }
                await Save(doc, layer, dst, job.Token);
            }
            finally { try { File.Delete(tmp); } catch { } }
            job.Outputs.Add(dst);
        }
        else
            for (int f = 0; f < job.Inputs.Count; f++)
            {
                var src = job.Inputs[f];
                using var doc = await Task.Run(() => PdfInk.Open(src), job.Token);
                var layer = new Layer(doc);
                int pages = doc.PageCount, before = read;
                using (var text = await Task.Run(() => UglyToad.PdfPig.PdfDocument.Open(src), job.Token))
                    for (int p = 0; p < pages; p++)
                    {
                        job.Token.ThrowIfCancellationRequested();
                        job.Report(f, job.Inputs.Count, (double)p / pages);
                        int no = p + 1;
                        if (await Task.Run(() => HasText(text, no), job.Token)) { kept++; continue; }
                        var frame = PdfInk.FrameOf(doc.Pages[p]);
                        // 300 dpi reads best; a poster gets less so the picture stays under 5000 pixels
                        double dpi = Math.Clamp(5000 * 72 / Math.Max(frame.W, frame.H), 20, 300);
                        words += await layer.Add(doc.Pages[p], await Platform.Current.RenderPdfPage(src, no, dpi, job.Token), job.Token);
                        read++;
                    }
                if (read == before) continue; // nothing to add: the original is searchable already
                var dst = Paths.Beside(src, "pdf", "(searchable)");
                await Save(doc, layer, dst, job.Token);
                job.Outputs.Add(dst);
            }
        if (read == 0) { job.Title = L.T("Already searchable"); job.Summary = L.T("Every page has text of its own"); return; }
        if (words == 0) job.Title = L.T("No text found");
        job.Summary = L.N(read, "{0} page read", "{0} pages read") + " · " + L.N(words, "{0:N0} word", "{0:N0} words") + (kept > 0 ? " · " + L.N(kept, "{0} already had text", "{0} already had text") : "");
        job.Saved = 0;
    }

    static Task Save(PdfDocument doc, Layer layer, string dst, CancellationToken ct) => Task.Run(() => { layer.Finish(); doc.Keep(dst); }, ct);

    /// <summary>Real text on the page. A stamp or a page number over a scan of the whole page doesn't count.</summary>
    internal static bool HasText(UglyToad.PdfPig.PdfDocument doc, int no)
    {
        try
        {
            var page = doc.GetPage(no);
            int letters = page.Letters.Count(l => !string.IsNullOrWhiteSpace(l.Value));
            if (letters is 0 or >= 100) return letters > 0;
            double area = Math.Max(1, page.Width * page.Height);
            return !page.GetImages().Any(i => i.BoundingBox.Width * i.BoundingBox.Height > area * .5);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Error($"text of page {no}", ex); return false; }
    }

    static byte[] Picture(string src)
    {
        using var img = Images.Load(src);
        uint max = Math.Max(img.Width, img.Height);
        if (max > 5000) img.Resize(new MagickGeometry(5000, 5000));
        else if (max < 1200) img.Resize(new Percentage(200)); // small screenshots read far better enlarged
        img.BackgroundColor = MagickColors.White;
        img.Alpha(AlphaAction.Remove);
        return img.ToByteArray(MagickFormat.Png);
    }

    /// <summary>The invisible words of one document, in one font without shapes: any letter of any script, its code is its Unicode.</summary>
    internal sealed class Layer(PdfDocument doc)
    {
        readonly SortedSet<char> _used = [];
        readonly PdfDictionary _font = new(doc);

        public async Task<int> Add(PdfPage page, byte[] png, CancellationToken ct)
        {
            var info = new MagickImageInfo(png);
            var r = await Platform.Current.Ocr(png);
            ct.ThrowIfCancellationRequested();
            return Add(page, r, info.Width, info.Height);
        }

        /// <param name="w">Size of the picture the boxes of <paramref name="r"/> are in.</param>
        public int Add(PdfPage page, OcrResult r, double w, double h)
        {
            var frame = PdfInk.FrameOf(page);
            double k = frame.ViewW / w, ky = frame.ViewH / h;
            var sb = new StringBuilder();
            int n = 0;
            // the boxes belong to the straightened picture; turn them back around its centre
            double a = -r.Angle * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a);
            for (int i = 0; i < Math.Min(r.Words.Count, r.Said.Count); i++)
            {
                var (said, line) = r.Said[i];
                var box = r.Words[i];
                var text = new string([.. said.Normalize(NormalizationForm.FormC).Where(c => c >= ' ' && !char.IsSurrogate(c))]);
                if (text.Length == 0 || box.IsEmpty) continue;
                var row = line >= 0 && line < r.Lines.Count && !r.Lines[line].IsEmpty ? r.Lines[line] : box;
                // the same size and baseline along a line, so a selection is one even strip; a stray tall line doesn't count
                if (row.Height > box.Height * 3) row = box;
                bool more = i + 1 < r.Said.Count && r.Said[i + 1].Line == line;
                double size = row.Height * ky, width = box.Width * k;
                double x = box.X, y = row.Y + row.Height * .8;
                if (r.Angle != 0)
                {
                    double dx = x - w / 2, dy = y - h / 2;
                    (x, y) = (w / 2 + dx * cos + dy * sin, h / 2 - dx * sin + dy * cos);
                }
                if (more) text += " ";
                foreach (var c in text) _used.Add(c);
                double stretch = width / (Math.Max(1, text.Length - (more ? 1 : 0)) * .5 * size) * 100;
                sb.Append($"/F 1 Tf {PdfInk.F(stretch)} Tz {PdfInk.F(cos * size)} {PdfInk.F(sin * size)} {PdfInk.F(-sin * size)} {PdfInk.F(cos * size)} {PdfInk.F(x * k)} {PdfInk.F((h - y) * ky)} Tm <");
                foreach (var c in text) sb.Append(((int)c).ToString("X4"));
                sb.Append("> Tj\n");
                n++;
            }
            if (n == 0) return 0;
            var name = PdfInk.Use(page, "/Font", _font);
            PdfInk.Append(page, "BT 3 Tr\n" + sb.Replace("/F ", name + " ") + "ET");
            return n;
        }

        public void Finish()
        {
            if (_used.Count == 0) return;
            PdfDictionary Stream(byte[] data) { var d = new PdfDictionary(doc); PdfInk.Fill(d, data); doc.Internals.AddObject(d); return d; }
            PdfDictionary New(string type, string? sub = null)
            {
                var d = new PdfDictionary(doc);
                d.Elements.SetName("/Type", type);
                if (sub != null) d.Elements.SetName("/Subtype", sub);
                doc.Internals.AddObject(d);
                return d;
            }
            var file = Blank();
            var ff = Stream(file);
            ff.Elements.SetInteger("/Length1", file.Length);
            var desc = New("/FontDescriptor");
            desc.Elements.SetName("/FontName", "/Invisible");
            desc.Elements["/FontBBox"] = new PdfArray(doc, new PdfInteger(0), new PdfInteger(-200), new PdfInteger(500), new PdfInteger(800));
            foreach (var (key, v) in new[] { ("/Flags", 5), ("/ItalicAngle", 0), ("/Ascent", 800), ("/Descent", -200), ("/CapHeight", 800), ("/StemV", 80) }) desc.Elements.SetInteger(key, v);
            desc.Elements["/FontFile2"] = ff.Reference;
            var cid = New("/Font", "/CIDFontType2");
            cid.Elements.SetName("/BaseFont", "/Invisible");
            var sys = new PdfDictionary(doc);
            sys.Elements.SetString("/Registry", "Adobe");
            sys.Elements.SetString("/Ordering", "Identity");
            sys.Elements.SetInteger("/Supplement", 0);
            cid.Elements["/CIDSystemInfo"] = sys;
            cid.Elements["/FontDescriptor"] = desc.Reference;
            cid.Elements.SetInteger("/DW", 500);
            var gids = new byte[0x20000];
            for (int i = 1; i < gids.Length; i += 2) gids[i] = 1; // every code → the one empty glyph
            cid.Elements["/CIDToGIDMap"] = Stream(gids).Reference;
            _font.Elements.SetName("/Type", "/Font");
            _font.Elements.SetName("/Subtype", "/Type0");
            _font.Elements.SetName("/BaseFont", "/Invisible");
            _font.Elements.SetName("/Encoding", "/Identity-H");
            _font.Elements["/DescendantFonts"] = new PdfArray(doc, cid.Reference!);
            var map = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
            foreach (var part in _used.Chunk(100))
            {
                map.Append($"{part.Length} beginbfchar\n");
                foreach (var c in part) map.Append($"<{(int)c:X4}> <{(int)c:X4}>\n");
                map.Append("endbfchar\n");
            }
            map.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
            _font.Elements["/ToUnicode"] = Stream(Encoding.ASCII.GetBytes(map.ToString())).Reference;
        }

        /// <summary>A TrueType font of two empty glyphs, half an em wide.</summary>
        static byte[] Blank()
        {
            static byte[] W(params int[] v) => [.. v.SelectMany(x => new[] { (byte)(x >> 8), (byte)x })];
            var tables = new (string, byte[])[]
            {
                ("cmap", W(0, 1, 3, 1, 0, 12, 4, 24, 0, 2, 2, 0, 0, 0xFFFF, 0, 0xFFFF, 1, 0)),
                ("glyf", new byte[4]),
                ("head", W(1, 0, 1, 0, 0, 0, 0x5F0F, 0x3CF5, 0, 1000, 0, 0, 0, 0, 0, 0, 0, 0, 0, -200, 500, 800, 0, 8, 2, 0, 0)),
                ("hhea", W(1, 0, 800, -200, 0, 500, 0, 0, 500, 1, 0, 0, 0, 0, 0, 0, 0, 2)),
                ("hmtx", W(500, 0, 500, 0)),
                ("loca", W(0, 0, 0)),
                ("maxp", W(1, 0, 2, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0)),
                ("post", W(3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)),
            };
            return Fonts.Assemble(tables);
        }
    }
}
