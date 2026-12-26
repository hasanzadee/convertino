using System.Diagnostics;
using System.Globalization;
using System.Text;
using ImageMagick;

namespace Convertino.Services;

public sealed record OcrResult(string Text, List<RectD> Lines, List<RectD> Words)
{
    /// <summary>What each of <see cref="Words"/> says, and which of <see cref="Lines"/> it is on.</summary>
    public List<(string Text, int Line)> Said { get; init; } = [];

    /// <summary>How sure the engine is of each of <see cref="Words"/>, 0 to 100; empty when it doesn't say.</summary>
    public List<double> Sure { get; init; } = [];

    /// <summary>Clockwise tilt of the text in degrees, when the engine straightened the picture: the boxes are then where the words are after turning it back around its centre.</summary>
    public double Angle { get; init; }

    /// <summary>From Tesseract, which looks for blocks of text first and may miss some.</summary>
    public bool Blocks { get; init; }

    /// <summary>What other engines made of the same picture (Windows runs one per language): digits are often right in one and letters in another.</summary>
    public List<OcrResult> Others { get; init; } = [];
}

public static class Ocr
{
    /// <summary>OCR an image file of any format; small screenshots are upscaled first (reads far better).</summary>
    public static async Task<string> RecognizeFile(string path, int maxDim = 10000)
    {
        byte[] png;
        using (var img = Images.Load(path))
        {
            if (Math.Max(img.Width, img.Height) > maxDim) img.Resize(new MagickGeometry((uint)maxDim, (uint)maxDim));
            if (Math.Max(img.Width, img.Height) < 900) img.Resize(new Percentage(200));
            png = img.ToByteArray(MagickFormat.Png);
        }
        return (await Platform.Current.Ocr(png)).Text;
    }

    public static string Preview(string text)
    {
        var t = string.Join(" ", text.Split((char[])['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (t.Length == 0) return L.T("No text found");
        return t.Length > 70 ? t[..70] + "…" : t;
    }

    /// <summary>
    /// Prefer the result whose script matches the engine (Cyrillic for ru/uk/…, Latin otherwise).
    /// Used when several single-language engines run on the same image.
    /// </summary>
    public static double Score(string text, string tag)
    {
        int letters = 0, cyr = 0, lat = 0;
        foreach (var ch in text)
        {
            if (!char.IsLetter(ch)) continue;
            letters++;
            if (ch is >= 'Ѐ' and <= 'ӿ') cyr++;
            else if (ch <= 'ɏ') lat++;
        }
        if (letters == 0) return 0;
        bool cyrEngine = tag.StartsWith("ru") || tag.StartsWith("uk") || tag.StartsWith("be") || tag.StartsWith("bg") || tag.StartsWith("sr");
        return letters * 0.2 + (cyrEngine ? cyr : lat);
    }
}

/// <summary>Tesseract CLI — the OCR engine on Linux, and the Windows fallback when no OCR language pack exists.</summary>
public static class Tesseract
{
    static string? _exe;
    static string? _langs;
    static HashSet<string> _all = [];
    static bool _searched;

    public static bool Available { get { Find(); return _exe != null; } }

    /// <summary>Whether it can read this language ("aze"), one of those it's normally given or not.</summary>
    public static bool Speaks(string lang) { Find(); return _exe != null && _all.Contains(lang); }

    static void Find()
    {
        if (_searched) return;
        _searched = true;
        _exe = Paths.Which("tesseract");
        if (_exe == null && OperatingSystem.IsWindows())
        {
            var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tesseract-OCR", "tesseract.exe");
            if (File.Exists(p)) _exe = p;
        }
        if (_exe == null) return;
        try
        {
            var (code, outp, _) = Run(_exe, "--list-langs", null, 10000);
            var langs = outp.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(l => !l.Contains(' ') && l != "osd" && l != "equ").ToList();
            _all = [.. langs];
            // keep it to languages people actually type; all installed ones would slow recognition down a lot
            var wanted = new[] { "eng", "rus", "ukr", "deu", "fra", "spa", "ita", "por", "tur", "aze", "pol", "nld" };
            // the computer's own language first, or it never makes the three (aze after eng, rus, ukr)
            var own = CultureInfo.InstalledUICulture.ThreeLetterISOLanguageName;
            var pick = wanted.OrderByDescending(l => l == own).Where(langs.Contains).Take(3).ToList();
            // CONVERTINO_OCR_LANGS=aze+rus picks them by hand
            if (Environment.GetEnvironmentVariable("CONVERTINO_OCR_LANGS") is { Length: > 0 } hand && hand.Split('+').Where(langs.Contains).ToList() is { Count: > 0 } mine) pick = mine;
            if (pick.Count == 0 && langs.Count > 0) pick.Add(langs[0]);
            _langs = string.Join('+', pick);
        }
        catch { _langs = "eng"; }
    }

    /// <param name="langs">"aze+eng" for a text known to be in these; null: the usual pick.</param>
    /// <param name="oneBlock">Take all of it for one block of text: its own layout leaves out the prices at the far right of a receipt.</param>
    public static async Task<OcrResult> Recognize(byte[] image, string? langs = null, bool oneBlock = false)
    {
        Find();
        if (_exe == null)
            throw new InvalidOperationException(OperatingSystem.IsWindows()
                ? L.En("No OCR available — add a language in Settings → Time & language, or install Tesseract")
                : OperatingSystem.IsMacOS() ? L.En("Tesseract is not installed ({0})", "brew install tesseract")
                : L.En("Tesseract is not installed ({0})", "sudo apt install tesseract-ocr tesseract-ocr-eng"));
        var tmp = Path.Combine(Paths.Temp, $"ocr-{Guid.NewGuid():N}.png");
        await File.WriteAllBytesAsync(tmp, image);
        try
        {
            langs = langs?.Split('+').Where(_all.Contains).ToList() is { Count: > 0 } l ? string.Join('+', l) : _langs;
            var lang = (string.IsNullOrEmpty(langs) ? "" : $"-l {langs} ");
            var (code, tsv, err) = await Task.Run(() => Run(_exe, $"\"{tmp}\" stdout {lang}--psm {(oneBlock ? 6 : 3)} tsv", null, 120000));
            if (code != 0) throw new IOException(L.En("tesseract failed: {0}", err.Trim()));
            return ParseTsv(tsv);
        }
        finally { try { File.Delete(tmp); } catch { } }
    }

    static OcrResult ParseTsv(string tsv)
    {
        var words = new List<(int block, int par, int line, RectD r, string text, double sure)>();
        foreach (var raw in tsv.Split('\n'))
        {
            var c = raw.TrimEnd('\r').Split('\t');
            if (c.Length < 12 || c[0] != "5") continue;
            var text = c[11].Trim();
            if (text.Length == 0) continue;
            double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);
            words.Add((int.Parse(c[2]), int.Parse(c[3]), int.Parse(c[4]), new RectD(D(c[6]), D(c[7]), D(c[8]), D(c[9])), text, D(c[10])));
        }
        var sb = new StringBuilder();
        var lines = new List<RectD>();
        var said = new List<(string, int)>();
        foreach (var g in words.GroupBy(w => (w.block, w.par, w.line)))
        {
            sb.AppendLine(string.Join(' ', g.Select(w => w.text)));
            said.AddRange(g.Select(w => (w.text, lines.Count)));
            double x0 = g.Min(w => w.r.X), y0 = g.Min(w => w.r.Y);
            double x1 = g.Max(w => w.r.X + w.r.Width), y1 = g.Max(w => w.r.Y + w.r.Height);
            lines.Add(new RectD(x0, y0, x1 - x0, y1 - y0));
        }
        var inLine = words.GroupBy(w => (w.block, w.par, w.line)).SelectMany(g => g).ToList();
        return new OcrResult(sb.ToString().Trim(), lines, inLine.Select(w => w.r).ToList()) { Said = said, Sure = [.. inLine.Select(w => w.sure)], Blocks = true };
    }

    internal static (int code, string stdout, string stderr) Run(string exe, string args, string? cwd, int timeoutMs)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        if (cwd != null) psi.WorkingDirectory = cwd;
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } throw new TimeoutException(L.En("{0} timed out", Path.GetFileName(exe))); }
        return (p.ExitCode, o.Result, e.Result);
    }
}
