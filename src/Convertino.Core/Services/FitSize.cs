using System.Globalization;
using ImageMagick;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Convertino.Services;

/// <summary>
/// "Make it fit in N MB" for videos, photos and PDFs. The result is measured, never guessed: it is under the limit, or the
/// job says it can't be done. A file that already fits is left alone. MB here is 1,000,000 bytes, so it holds
/// for sites that count either way.
/// </summary>
public static class FitSize
{
    public const long MB = 1_000_000;

    /// <summary>Discord raised its free limit from 10 to 20 MB in August 2026; Gmail and Outlook.com take 25 MB.</summary>
    public static readonly (int Mb, string Hint)[] Presets = [(10, "small"), (20, "Discord"), (25, "e-mail"), (50, "Nitro Basic"), (100, "large")];

    public const double MinMb = 0.05, MaxMb = 4000;

    public static string Label(double mb) => mb < 1 ? (mb * 1000).ToString("0", L.Culture) + " KB" : mb.ToString("0.##", L.Culture) + " MB";

    public static PetalAction Petal(double mb, string hint = "") => new()
    {
        Id = "fit-" + mb.ToString("0.###", CultureInfo.InvariantCulture), Label = Label(mb), Hint = hint.Length > 0 ? L.T(hint) : "",
        Verb = L.T("Fit into {0}", Label(mb)), Short = "≤ " + Label(mb), Run = j => Run(j, (long)(mb * MB)),
    };

    /// <summary>"fit-7.5" on the command line: any size, not only the presets.</summary>
    public static PetalAction? ById(string id, IReadOnlyList<string> files) =>
        id.StartsWith("fit-") && double.TryParse(id[4..], NumberStyles.Float, CultureInfo.InvariantCulture, out var mb) && mb is >= MinMb and <= MaxMb && files.All(Handles) ? Petal(mb) : null;

    static bool Handles(string file) => Kinds.Of(file) switch { Kind.Video => Media.Available && Media.FFprobe != null, Kind.Image or Kind.Pdf => true, _ => false };

    public static async Task Run(Job job, long limit)
    {
        int n = job.Inputs.Count, fits = 0;
        long before = 0, after = 0;
        for (int i = 0; i < n; i++)
        {
            job.Token.ThrowIfCancellationRequested();
            var src = job.Inputs[i];
            long size = Paths.SizeOf(src);
            if (size <= limit) { fits++; continue; }
            int k = i;
            void Report(double f) => job.Report(k, n, f);
            Report(0);
            var dst = Kinds.Of(src) switch
            {
                Kind.Video => await Video(src, limit, Report, job.Token),
                Kind.Pdf => await Pdf(src, limit, Report, job.Token),
                _ => await Task.Run(() => Image(src, limit, Report, job.Token), job.Token),
            };
            job.Outputs.Add(dst);
            before += size;
            after += Paths.SizeOf(dst);
        }
        var label = Label(limit / (double)MB);
        if (job.Outputs.Count == 0)
        {
            job.Title = L.T("Already under {0}", label);
            job.Summary = L.T("Nothing to do, the file is left as it is");
            return;
        }
        job.Summary = $"{Paths.HumanSize(before)} → {Paths.HumanSize(after)}" + (fits > 0 ? " · " + L.N(fits, "{0} already fit", "{0} already fit") : "");
    }

    static string Suffix(long limit) => limit < MB ? $"({(limit + 500) / 1000} KB)" : $"({(limit / (double)MB).ToString("0.##", CultureInfo.InvariantCulture)} MB)";

    static IOException Impossible(string src, long limit, long best) => best > 0
        ? new(L.En("{0} can't be made to fit into {1}: the smallest possible is {2}", Path.GetFileName(src), Label(limit / (double)MB), Paths.HumanSize(best)))
        : new(L.En("{0} is too long to fit into {1}", Path.GetFileName(src), Label(limit / (double)MB)));

    #region video

    static readonly int[] Ladder = [2160, 1440, 1080, 720, 540, 480, 360, 240, 144];

    internal sealed record Plan(int VideoKbps, int AudioKbps, bool Mono, int Short, double Fps);

    /// <summary>Split the bits between picture and sound, then take the largest picture those bits still look decent at. Null: no picture is left at all.</summary>
    internal static Plan? PlanVideo(long limit, double seconds, int w, int h, double fps, bool sound)
    {
        // the MP4's own tables: about 16 bytes a frame, 12 per AAC packet
        double total = (limit * 0.985 - 6000) * 8 / seconds / 1000 - (Math.Min(fps, 60) * 16 + (sound ? 47 * 12 : 0)) * 8 / 1000;
        int audio = !sound ? 0 : total >= 1200 ? 128 : total >= 600 ? 96 : total >= 300 ? 64 : total >= 150 ? 48 : total >= 80 ? 32 : 20;
        double video = total - audio;
        if (video < 12) return null;
        int side = Math.Min(w, h);
        double aspect = Math.Max(w, h) / (double)Math.Max(1, side);
        bool Enough(int s, double rate) => video * 1000 / (s * s * aspect * rate) >= (s >= 1080 ? 0.040 : s >= 480 ? 0.050 : 0.060);
        foreach (int s in Ladder.Where(x => x < side).Prepend(side))
        {
            if (Enough(s, fps)) return new((int)video, audio, audio is > 0 and <= 32, s, fps);
            // 60 → 30 frames before the next smaller picture
            if (fps > 31 && Enough(s, 30)) return new((int)video, audio, audio is > 0 and <= 32, s, 30);
        }
        return new((int)video, audio, audio is > 0 and <= 32, Math.Min(side, 144), video < 40 ? Math.Min(fps, 12) : Math.Min(fps, 24));
    }

    static async Task<string> Video(string src, long limit, Action<double> report, CancellationToken ct)
    {
        var info = await MediaInfo.Read(src, ct);
        if (info.Video is not { } v || info.Duration <= 0) throw new InvalidDataException(L.En("Couldn't read {0}", Path.GetFileName(src)));
        var dst = Paths.Beside(src, "mp4", Suffix(limit));
        var log = Path.Combine(Paths.Temp, "pass-" + Guid.NewGuid().ToString("N")[..8]);
        long best = 0, aim = limit;
        try
        {
            const int Tries = 4;
            for (int t = 0; t < Tries; t++)
            {
                if (PlanVideo(aim, info.Duration, v.Width, v.Height, v.Fps, info.Audio != null) is not { } p) break;
                Log.Info($"fit: {p.VideoKbps}+{p.AudioKbps} kbit/s, {p.Short}p {p.Fps:0.#} fps, try {t + 1}");
                string scale = v.Width >= v.Height ? $"scale=-2:{p.Short / 2 * 2}" : $"scale={p.Short / 2 * 2}:-2";
                List<string> Args(int pass) =>
                [
                    "-i", src, "-map", "0:v:0", "-vf", $"{Reframe.Clean(v)},{scale}:flags=lanczos,setsar=1" + (p.Fps < v.Fps - 0.5 ? $",fps={N(p.Fps)}" : ""),
                    "-c:v", "libx264", "-preset", "medium", "-b:v", p.VideoKbps + "k", "-pix_fmt", "yuv420p", "-pass", pass.ToString(), "-passlogfile", log,
                ];
                int tt = t;
                double From(int pass) => tt == 0 ? pass * 0.45 : 0.9 + 0.1 * (tt - 1 + pass * 0.5) / (Tries - 1);
                double span = t == 0 ? 0.45 : 0.05 / (Tries - 1);
                await Media.Run([.. Args(1), "-an", "-f", "null", OperatingSystem.IsWindows() ? "NUL" : "/dev/null"], info.Duration, f => report(From(0) + f * span), ct);
                List<string> second = [.. Args(2)];
                if (p.AudioKbps > 0) second.AddRange(["-map", "0:a:0", "-c:a", "aac", "-b:a", p.AudioKbps + "k", "-ac", p.Mono ? "1" : "2", "-ar", p.AudioKbps <= 32 ? "22050" : "44100"]);
                await Media.Run([.. second, "-movflags", "+faststart", dst], info.Duration, f => report(From(1) + f * span), ct);
                long got = Paths.SizeOf(dst);
                if (got > 0 && got <= limit) return dst;
                best = best == 0 ? got : Math.Min(best, got);
                Media.TryDelete(dst);
                // aim lower by as much as it went over
                aim = (long)(aim * Math.Min(0.96, limit * 0.97 / got));
            }
            throw Impossible(src, limit, best);
        }
        catch { Media.TryDelete(dst); throw; }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(Paths.Temp, Path.GetFileName(log) + "*")) Media.TryDelete(f);
        }
    }

    static string N(double d) => d.ToString("0.###", CultureInfo.InvariantCulture);

    #endregion

    #region photo

    static string Image(string src, long limit, Action<double> report, CancellationToken ct)
    {
        var ext = Kinds.Ext(src);
        if (ext is "gif" or "webp")
        {
            using var col = new MagickImageCollection();
            col.Ping(src);
            if (col.Count > 1)
            {
                if (col.Sum(f => (double)f.Page.Width * f.Page.Height) > 6e8) throw new InvalidDataException(L.En("This animation is too big to shrink"));
                return Animation(src, ext, limit, report, ct);
            }
        }
        if (Images.Several(src)) throw new InvalidDataException(L.En("{0} has several pages: only one of them would be left", Path.GetFileName(src)));
        using var img = Images.Load(src);
        var icc = img.GetColorProfile();
        img.Strip();
        if (icc != null) img.SetProfile(icc);
        bool alpha = img.HasAlpha && !img.IsOpaque;
        byte[]? done = null;
        string to = ext switch
        {
            "webp" => "webp",
            "avif" when Images.CanWrite(MagickFormat.Avif) => "avif",
            "heic" or "heif" when Images.CanWrite(MagickFormat.Heic) => "heic",
            _ => alpha ? "webp" : "jpg",
        };
        if (ext == "png" && Images.CanWrite(MagickFormat.Png))
        {
            // still a PNG if packing it better is all it takes
            img.Quality = 95;
            var png = img.ToByteArray(MagickFormat.Png);
            if (png.Length <= limit) { done = png; to = "png"; }
        }

        long best = 0;
        for (int round = 0; done == null && round < 8; round++)
        {
            ct.ThrowIfCancellationRequested();
            report(0.1 + round * 0.1);
            byte[] At(int q)
            {
                ct.ThrowIfCancellationRequested();
                using var c = (MagickImage)img.Clone();
                Images.PrepareFor(c, to, q);
                return c.ToByteArray(Images.FormatOf(to));
            }
            const int Floor = 60;
            var low = At(Floor);
            best = best == 0 ? low.Length : Math.Min(best, low.Length);
            if (low.Length <= limit)
            {
                // the best quality that fits
                done = low;
                for (int a = Floor + 1, b = 95; a <= b;)
                {
                    int q = (a + b) / 2;
                    var x = At(q);
                    if (x.Length <= limit) { done = x; a = q + 1; } else b = q - 1;
                }
                break;
            }
            if (round == 0 && low.Length < limit * 1.35 && At(48) is var softer && softer.Length <= limit) { done = softer; break; }
            // quality alone won't do: a smaller picture
            double k = Math.Clamp(Math.Sqrt((double)limit / low.Length) * 0.97, 0.1, 0.92);
            uint w = (uint)(img.Width * k), h = (uint)(img.Height * k);
            if (Math.Max(w, h) < 32) break;
            img.Resize(new MagickGeometry(Math.Max(1, w), Math.Max(1, h)) { IgnoreAspectRatio = true });
        }
        if (done == null) throw Impossible(src, limit, best);
        var dst = Paths.Beside(src, to, Suffix(limit));
        File.WriteAllBytes(dst, done);
        return dst;
    }

    static string Animation(string src, string ext, long limit, Action<double> report, CancellationToken ct)
    {
        long size = Paths.SizeOf(src), best = 0;
        double k = 1;
        for (int round = 0; round < 7; round++)
        {
            ct.ThrowIfCancellationRequested();
            report(0.05 + round * 0.13);
            using var col = new MagickImageCollection(src);
            col.Coalesce();
            k *= Math.Clamp(Math.Sqrt(limit / (double)size) * 0.96, 0.15, 0.95);
            uint w = (uint)Math.Max(1, col[0].Width * k), h = (uint)Math.Max(1, col[0].Height * k);
            if (Math.Max(w, h) < 24) break;
            foreach (var f in col)
            {
                f.Resize(new MagickGeometry(w, h) { IgnoreAspectRatio = true });
                if (ext == "webp") f.Quality = 75;
            }
            if (ext == "gif") { col.Quantize(new QuantizeSettings { Colors = 256 }); col.Optimize(); }
            var bytes = col.ToByteArray(Images.FormatOf(ext));
            size = bytes.Length;
            best = best == 0 ? size : Math.Min(best, size);
            if (size > limit) continue;
            var dst = Paths.Beside(src, ext, Suffix(limit));
            File.WriteAllBytes(dst, bytes);
            return dst;
        }
        throw Impossible(src, limit, best);
    }

    #endregion

    #region pdf

    // lightest touch first; the first that fits wins
    static readonly (string Preset, int Dpi)[] GsLevels = [("/printer", 200), ("/ebook", 150), ("/ebook", 110), ("/screen", 80), ("/screen", 55), ("/screen", 36)];
    static readonly (int Side, int Quality)[] JpegLevels = [(2400, 80), (1800, 72), (1400, 65), (1000, 55), (700, 45), (450, 35)];

    static async Task<string> Pdf(string src, long limit, Action<double> report, CancellationToken ct)
    {
        var dst = Paths.Beside(src, "pdf", Suffix(limit));
        var gs = Environment.GetEnvironmentVariable("CONVERTINO_NO_GS") == "1" ? null : Pdfs.Ghostscript;
        var dir = Directory.CreateDirectory(Path.Combine(Paths.Temp, "fit-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            string? kept = null;
            long best = 0;
            int round = 0;
            for (int a = 0, b = GsLevels.Length - 1; a <= b; round++)
            {
                ct.ThrowIfCancellationRequested();
                report(0.05 + round * 0.3);
                // the first guess is the second-lightest: most scans need that much
                int level = round == 0 ? 1 : (a + b) / 2;
                var tmp = Path.Combine(dir, level + ".pdf");
                if (gs != null)
                {
                    var (preset, dpi) = GsLevels[level];
                    await Pdfs.RunTool(gs, ["-sDEVICE=pdfwrite", "-dCompatibilityLevel=1.6", "-dPDFSETTINGS=" + preset, "-dNOPAUSE", "-dBATCH", "-dSAFER", "-dQUIET",
                        "-dDetectDuplicateImages=true", "-dCompressFonts=true", "-dDownsampleColorImages=true", "-dDownsampleGrayImages=true", "-dDownsampleMonoImages=true",
                        "-dColorImageDownsampleThreshold=1.0", "-dGrayImageDownsampleThreshold=1.0", "-dMonoImageDownsampleThreshold=1.0",
                        $"-dColorImageResolution={dpi}", $"-dGrayImageResolution={dpi}", $"-dMonoImageResolution={dpi * 2}", "-sOutputFile=" + tmp.Replace("%", "%%"), src], null, ct);
                }
                else await Task.Run(() => Repack(src, tmp, JpegLevels[level].Side, JpegLevels[level].Quality, ct), ct);
                long size = Paths.SizeOf(tmp);
                best = best == 0 ? size : Math.Min(best, size);
                if (size > 0 && size <= limit) { kept = tmp; b = level - 1; } else a = level + 1;
            }
            if (kept == null) throw Impossible(src, limit, best);
            File.Move(kept, dst);
            return dst;
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    /// <summary>No Ghostscript: the pictures inside are saved again as smaller JPEGs, everything else stays as it is.</summary>
    static void Repack(string src, string dst, int side, int quality, CancellationToken ct)
    {
        using var doc = PdfSafe.Open(src, PdfDocumentOpenMode.Modify);
        doc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;
        doc.Options.CompressContentStreams = true;
        foreach (var o in doc.Internals.GetAllObjects())
        {
            ct.ThrowIfCancellationRequested();
            if (o is not PdfDictionary { Stream: { } stream } d || d.Elements.GetName("/Subtype") != "/Image" || d.Elements.GetBoolean("/ImageMask") || d.Elements.ContainsKey("/Decode")) continue;
            try
            {
                int w = d.Elements.GetInteger("/Width"), h = d.Elements.GetInteger("/Height");
                if (w < 16 || h < 16 || (long)w * h > 150_000_000) continue;
                var filter = Name(d.Elements["/Filter"]);
                int channels = Channels(d.Elements["/ColorSpace"]);
                if (channels == 0) continue;
                MagickImage img;
                if (filter == "/DCTDecode") img = new MagickImage(stream.Value);
                else if (filter == "/FlateDecode" && d.Elements.GetInteger("/BitsPerComponent") == 8 && stream.UnfilteredValue is { } raw && raw.Length >= w * h * channels && raw.Length <= w * h * channels + 2)
                    img = new MagickImage(raw.AsSpan(0, w * h * channels), new MagickReadSettings { Width = (uint)w, Height = (uint)h, Depth = 8, Format = channels == 1 ? MagickFormat.Gray : MagickFormat.Rgb });
                else continue;
                using (img)
                {
                    if (img.ColorSpace == ColorSpace.CMYK) continue;
                    img.Strip();
                    if (Math.Max(img.Width, img.Height) > side) img.Resize(new MagickGeometry((uint)side, (uint)side));
                    if (channels == 1) img.ColorType = ColorType.Grayscale;
                    img.Quality = (uint)quality;
                    var jpg = img.ToByteArray(MagickFormat.Jpeg);
                    if (jpg.Length >= stream.Value.Length) continue;
                    stream.Value = jpg;
                    d.Elements.SetName("/Filter", "/DCTDecode");
                    d.Elements.Remove("/DecodeParms");
                    d.Elements.SetInteger("/Width", (int)img.Width);
                    d.Elements.SetInteger("/Height", (int)img.Height);
                    d.Elements.SetInteger("/BitsPerComponent", 8);
                    d.Elements.SetInteger("/Length", jpg.Length);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Info($"fit: a picture stays as it is ({ex.Message})"); }
        }
        doc.Keep(dst);
    }

    /// <summary>The only filter of a stream, or "" for none or a chain.</summary>
    static string Name(PdfItem? item) => Deref(item) switch
    {
        PdfName n => n.Value,
        PdfArray { Elements.Count: 1 } a => Name(a.Elements[0]),
        _ => "",
    };

    static PdfItem? Deref(PdfItem? i) => i is PdfSharp.Pdf.Advanced.PdfReference r ? r.Value : i;

    /// <summary>1 for gray, 3 for RGB, 0 for anything a plain JPEG can't stand in for (palettes, CMYK, spot colours).</summary>
    static int Channels(PdfItem? space) => Deref(space) switch
    {
        PdfName { Value: "/DeviceRGB" } => 3,
        PdfName { Value: "/DeviceGray" } => 1,
        PdfArray { Elements.Count: >= 2 } a when Name(a.Elements[0]) == "/ICCBased" && Deref(a.Elements[1]) is PdfDictionary icc && icc.Elements.GetInteger("/N") is var n && n is (1 or 3) => n,
        PdfArray { Elements.Count: >= 1 } a when Name(a.Elements[0]) is "/CalRGB" => 3,
        PdfArray { Elements.Count: >= 1 } a when Name(a.Elements[0]) is "/CalGray" => 1,
        _ => 0,
    };

    #endregion
}
