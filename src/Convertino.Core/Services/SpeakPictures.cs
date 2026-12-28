using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ImageMagick;
using Pig = UglyToad.PdfPig;

namespace Convertino.Services;

/// <summary>
/// Pictures in a document: text on them is read out where the picture stands, and a picture nothing could be read on is counted.
/// Not counted, by one rule for all kinds of files: what is thinner than 2 mm (a rule), what is smaller than about 1.5 cm² and
/// not as long as a line of text (an icon; words on it are read), the very same picture again (a letterhead), and a background the
/// page's own text stands on, once it was looked at and holds no other text.
/// </summary>
public static partial class SpeakText
{
    const double Thin = 6, Least = 1200; // in points of 1/72 inch, and their squares

    static bool Rule(double w, double h) => w < Thin || h < Thin || w * h < 100;
    /// <summary>So small that nobody misses it if nothing can be read on it; "450 EUR" is small, too, but long.</summary>
    static bool Icon(double w, double h) => w * h < Least && w < 3 * h;

    // ---------- PDF ----------

    /// <summary>A picture on a page, in points from its top left corner; the strips and tiles a scanner makes of one are one.</summary>
    sealed class Spot
    {
        public double X, Y, W, H;
        /// <summary>Half of the page or more.</summary>
        public bool Big;
        /// <summary>Not worth a word if there is nothing to read on it.</summary>
        public bool Icon;
        /// <summary>Letters of the page's own that stand on it.</summary>
        public int Over;
        public List<string> Text = [];
        public bool Holds(double x, double y) => x >= X - 2 && x <= X + W + 2 && y >= Y - 2 && y <= Y + H + 2;
    }

    const int Cells = 200;

    static List<Spot> Spots(Pig.Content.Page page, HashSet<string> known, bool drawn)
    {
        double w = Math.Max(1, page.Width), h = Math.Max(1, page.Height);
        if (drawn) return [new() { W = w, H = h, Big = true }];
        // every cell a picture touches is marked once, whatever lies on top of what; cells that touch, or nearly, are one picture:
        // some programs write each line of a text as a picture of its own
        const int Near = 3;
        var boxes = new List<(int X, int Y, double L, double T, double R, double B, Pig.Content.IPdfImage Image)>();
        var on = new bool[Cells, Cells];
        bool any = false;
        foreach (var i in page.GetImages())
        {
            var b = i.BoundingBox;
            double x0 = Math.Min(b.Left, b.Right), x1 = Math.Max(b.Left, b.Right), y0 = h - Math.Max(b.Top, b.Bottom), y1 = h - Math.Min(b.Top, b.Bottom);
            if (!double.IsFinite(x0 + x1 + y0 + y1) || x1 <= 0 || y1 <= 0 || x0 >= w || y0 >= h) continue;
            static int Cell(double at, double all) => (int)Math.Clamp(at / all * Cells, 0, Cells - 1);
            (x0, y0, x1, y1) = (Math.Max(0, x0), Math.Max(0, y0), Math.Min(w, x1), Math.Min(h, y1));
            boxes.Add((Cell(x0, w), Cell(y0, h), x0, y0, x1, y1, i));
            for (int x = Cell(x0, w); x <= Cell(x1 - .01, w); x++) for (int y = Cell(y0, h); y <= Cell(y1 - .01, h); y++) on[x, y] = any = true;
        }
        var r = new List<Spot>();
        if (!any) return r;
        var next = new Stack<(int X, int Y)>();
        var part = new int[Cells, Cells];
        int parts = 0;
        for (int sx = 0; sx < Cells; sx++)
            for (int sy = 0; sy < Cells; sy++)
            {
                if (!on[sx, sy]) continue;
                int n = 0;
                parts++;
                next.Push((sx, sy));
                on[sx, sy] = false;
                while (next.TryPop(out var c))
                {
                    n++;
                    part[c.X, c.Y] = parts;
                    for (int x = Math.Max(0, c.X - Near); x <= Math.Min(Cells - 1, c.X + Near); x++)
                        for (int y = Math.Max(0, c.Y - Near); y <= Math.Min(Cells - 1, c.Y + Near); y++)
                            if (on[x, y]) { on[x, y] = false; next.Push((x, y)); }
                }
                var own = boxes.Where(b => part[b.X, b.Y] == parts).ToList();
                var s = new Spot { X = own.Min(b => b.L), Y = own.Min(b => b.T) };
                (s.W, s.H) = (own.Max(b => b.R) - s.X, own.Max(b => b.B) - s.Y);
                if (Rule(s.W, s.H)) continue;
                s.Big = n >= Cells * Cells / 2;
                s.Icon = Icon(s.W, s.H);
                // the very same picture at the same place of an earlier page; another one there may be another table
                if (n < Cells * Cells / 10 && !known.Add($"{(int)(s.X / 6)} {(int)(s.Y / 6)} {(int)(s.W / 6)} {(int)(s.H / 6)} {string.Join(' ', own.Select(b => Convert.ToHexString(SHA256.HashData(b.Image.RawBytes))))}")) continue;
                r.Add(s);
            }
        // how much of the page's own text stands on each; a scan that was made searchable has its words there, unseen
        for (int i = r.Count - 1; i >= 0; i--)
        {
            int unseen = 0;
            var bands = new HashSet<int>();
            foreach (var l in page.Letters)
            {
                if (string.IsNullOrWhiteSpace(l.Value)) continue;
                var b = l.BoundingBox;
                if (!r[i].Holds((b.Left + b.Right) / 2, h - (b.Top + b.Bottom) / 2)) continue;
                r[i].Over++;
                if (l.RenderingMode is Pig.Core.TextRenderingMode.Neither or Pig.Core.TextRenderingMode.NeitherClip) { unseen++; bands.Add((int)((h - (b.Top + b.Bottom) / 2 - r[i].Y) / Math.Max(1, r[i].H) * 10)); }
            }
            // all over it, that is; a hidden stamp on one edge says nothing about the rest
            if (unseen >= 25 && bands.Count >= 6) r.RemoveAt(i);
        }
        return r;
    }

    /// <summary>What stands on the pictures of a page besides its own text.</summary>
    static async Task Look(string path, int no, int pages, Sheet sheet, SpeakLeft left, CancellationToken ct)
    {
        int has = sheet.Lines.Sum(l => l.Text.ToString().Count(char.IsLetterOrDigit));
        bool failed = false;
        try
        {
            var png = await Platform.Current.RenderPdfPage(path, no + 1, 220, ct);
            var size = new MagickImageInfo(png);
            var seen = await Platform.Current.Ocr(png);
            ct.ThrowIfCancellationRequested();
            double kx = sheet.Width / Math.Max(1, size.Width), ky = sheet.Height / Math.Max(1, size.Height), a = seen.Angle * Math.PI / 180;
            var words = new List<(string Text, int Line, Spot Spot)>();
            for (int i = 0; i < Math.Min(seen.Words.Count, seen.Said.Count); i++)
            {
                var b = seen.Words[i];
                // the engine may have straightened the page: turned back around its centre
                double cx = size.Width / 2.0, cy = size.Height / 2.0, dx = b.X + b.Width / 2 - cx, dy = b.Y + b.Height / 2 - cy;
                double x = (cx + dx * Math.Cos(a) - dy * Math.Sin(a)) * kx, y = (cy + dx * Math.Sin(a) + dy * Math.Cos(a)) * ky, w = b.Width * kx / 2 + 1, h = b.Height * ky / 2 + 1;
                if (sheet.Spots.FirstOrDefault(s => s.Holds(x, y)) is not { } spot) continue;
                // the page's own letters are read already
                int own = sheet.Own.Count(l => Math.Abs(l.X - x) <= w && Math.Abs(l.Y - y) <= h);
                if (own * 2 < seen.Said[i].Text.Count(char.IsLetterOrDigit) || own == 0) words.Add((seen.Said[i].Text, seen.Said[i].Line, spot));
            }
            foreach (var g in words.GroupBy(w => w.Spot))
            {
                var text = new StringBuilder();
                foreach (var line in g.GroupBy(w => w.Line)) text.AppendJoin(' ', line.Select(w => w.Text)).Append('\n');
                if (Worded(text.ToString())) g.Key.Text = Seen(text.ToString(), no, g.Key.Big && has == 0 ? pages : 1, left);
            }
        }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { failed = true; Log.Info($"read aloud: page {no + 1}: {e.Message}"); }
        foreach (var s in sheet.Spots.Where(s => s.Text.Count == 0))
            if (s.Big && has == 0) left.Add(LeftOut.Pages, 1);
            else if (s.Big && failed) left.Add(LeftOut.PartPages, 1);
            else if (!s.Icon && (failed || s.Over < 25)) left.Add(LeftOut.Images, 1);
        // a word or two of a whole page: the rest of the scan couldn't be read
        foreach (var s in sheet.Spots.Where(s => s.Big && s.Text.Count > 0 && s.Over < 600 && s.Text.Sum(t => t.Count(char.IsLetterOrDigit)) < 25)) left.Add(LeftOut.PartPages, 1);
        sheet.Spots.RemoveAll(s => s.Text.Count == 0);
    }

    /// <summary>Words, not the scattered letters that recognition sees in a photo or in a page that lies on its side.</summary>
    static bool Worded(string text)
    {
        int all = 0, good = 0;
        foreach (var w in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            int n = w.Count(char.IsLetterOrDigit);
            all += n;
            // Chinese and Japanese signs may come one by one
            if (n > 1 || w.Any(c => c >= '\u2E80')) good += n;
        }
        return all >= 3 && good * 2 > all;
    }

    // ---------- documents, books, pages ----------

    /// <summary>The pictures of a document that count, by their address, and the text on each; nothing where none was found.</summary>
    static async Task<Dictionary<string, List<string>>> Pictures(List<Html> all, string home, Action<double>? progress, CancellationToken ct)
    {
        var r = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var done = new Dictionary<string, string>();
        for (int i = 0; i < all.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke(i / (double)all.Count);
            var src = all[i]["src"];
            if (r.ContainsKey(src)) continue;
            byte[]? data = null;
            if (Docs.Local(home, src) is { } u && u.IndexOf(',') is > 0 and var at)
                try { data = u.AsSpan(0, at).Contains("base64", StringComparison.OrdinalIgnoreCase) ? Convert.FromBase64String(u[(at + 1)..]) : null; } catch (FormatException) { }
            var (w, h) = Shown(all[i]);
            if (data != null && (w == 0 || h == 0))
                try { var info = new MagickImageInfo(data); double k = w > 0 ? w / info.Width : h > 0 ? h / info.Height : .75; (w, h) = (info.Width * k, info.Height * k); }
                catch (MagickException) { }
            if (w > 0 && h > 0 && Rule(w, h)) continue;
            bool icon = w > 0 && h > 0 && Icon(w, h);
            // the same picture under another name
            if (data != null && !done.TryAdd(Convert.ToHexString(SHA256.HashData(data)), src)) continue;
            if (!icon) r[src] = [];
            if (data == null) continue;
            try
            {
                var text = (await Platform.Current.Ocr(await Task.Run(() => Large(data), ct))).Text;
                if (Worded(text)) r[src] = Seen(text, 0, 1, new());
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { Log.Info($"read aloud: picture: {e.Message}"); }
        }
        return r;
    }

    static byte[] Large(byte[] data)
    {
        using var img = new MagickImage(data);
        uint max = Math.Max(img.Width, img.Height);
        if (max > 5000) img.Resize(new MagickGeometry(5000, 5000));
        else if (max < 1200) img.Resize(new Percentage(200)); // small ones read far better enlarged
        img.BackgroundColor = MagickColors.White;
        img.Alpha(AlphaAction.Remove);
        return img.ToByteArray(MagickFormat.Png);
    }

    [GeneratedRegex(@"(?:^|;)\s*(width|height|aspect-ratio)\s*:\s*([\d.]+)\s*(pt|px|/\s*[\d.]+)", RegexOptions.IgnoreCase)] private static partial Regex SizeRx();

    /// <summary>How big the document shows it, in points; 0 for what it doesn't say.</summary>
    static (double W, double H) Shown(Html n)
    {
        static double Num(string s) => double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
        double w = Num(n["width"].Replace("px", "")) * .75, h = Num(n["height"].Replace("px", "")) * .75, ratio = 0;
        foreach (Match m in SizeRx().Matches(n["style"]))
        {
            double v = Num(m.Groups[2].Value) * (m.Groups[3].Value == "px" ? .75 : 1);
            if (m.Groups[1].Value.Equals("width", StringComparison.OrdinalIgnoreCase)) w = v; else if (m.Groups[1].Value.Equals("height", StringComparison.OrdinalIgnoreCase)) h = v;
            else if (Num(m.Groups[3].Value.TrimStart('/').Trim()) is > 0 and var d) ratio = v / d;
        }
        if (h == 0 && w > 0 && ratio > 0) h = w / ratio;
        return (w, h);
    }

    /// <summary>A drawing in the page itself; most small ones are buttons.</summary>
    static bool Counts(Html svg)
    {
        var (w, h) = Shown(svg);
        if ((w == 0 || h == 0) && (svg["viewBox"] is { Length: > 0 } v ? v : svg["viewbox"]).Split([' ', ','], StringSplitOptions.RemoveEmptyEntries) is [_, _, var x, var y] && double.TryParse(x, System.Globalization.CultureInfo.InvariantCulture, out var vw) && double.TryParse(y, System.Globalization.CultureInfo.InvariantCulture, out var vh)) (w, h) = (vw * .75, vh * .75);
        return w == 0 || h == 0 || w >= Thin && h >= Thin && w * h >= Least;
    }
}
