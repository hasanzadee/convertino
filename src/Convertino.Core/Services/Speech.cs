using System.Globalization;
using System.Text;
using Whisper.net;

namespace Convertino.Services;

/// <summary>
/// Speech to text on this computer: OpenAI's Whisper (MIT) through whisper.cpp. Three sizes to choose from, none of
/// them needed for anything else: the window lists them with their download sizes, the petals use the best one that's here.
/// </summary>
public static class Speech
{
    /// <summary>Smallest first. Shown as "Base", "Small", "Large".</summary>
    public static readonly (string Id, string Label, string Hint)[] Sizes =
    [
        ("whisper-base", "Base", "quick, for clear speech in big languages"),
        ("whisper-small", "Small", "a good middle"),
        ("whisper-large", "Large", "most accurate, slower"),
    ];

    public const string Default = "whisper-small";

    /// <summary>The languages the window offers; Whisper itself knows about a hundred (any code works on the command line).</summary>
    public static readonly string[] Languages = ["az", "tr", "ru", "en", "uk", "de", "fr", "es", "it", "pt", "pl", "ka", "fa", "ar", "zh", "ja"];

    public static readonly string[] Formats = ["txt", "srt", "vtt"];

    /// <summary>The largest one already downloaded, or null.</summary>
    public static string? Installed => Sizes.Reverse().Select(s => s.Id).FirstOrDefault(id => Models.Get(id).Installed);

    /// <summary>What whisper.cpp was built for; older processors can't run it at all.</summary>
    static bool Able => System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64
        || System.Runtime.Intrinsics.X86.Avx2.IsSupported && System.Runtime.Intrinsics.X86.Fma.IsSupported;

    public static bool Offered => Able && Sizes.Any(s => Models.Offered(s.Id));

    /// <summary>In the language itself. Georgian has no capitals in running text, and fonts lack them.</summary>
    public static string LanguageName(string code)
    {
        try { var n = CultureInfo.GetCultureInfo(code).NativeName; return n.Length > 0 && code != "ka" ? char.ToUpper(n[0], CultureInfo.GetCultureInfo(code)) + n[1..] : n.Length > 0 ? n : code; }
        catch (CultureNotFoundException) { return code; }
    }

    /// <summary>The petal for one choice. <paramref name="agreed"/>: the window showed the download size, no need to ask again.</summary>
    public static PetalAction Petal(IReadOnlyList<string> formats, string? model = null, string? language = null, bool agreed = false)
    {
        var name = string.Join(" + ", formats.Select(f => f.ToUpperInvariant()));
        return new()
        {
            Id = formats.Count == 1 ? "to-" + formats[0] : "speech", Label = name, Hint = L.T("speech"), Verb = L.T("Write speech down as {0}", name), Short = $"→ {name}",
            Run = async j =>
            {
                var id = model ?? Installed ?? Default;
                await Models.Require(j, id, agreed);
                await Run(j, id, formats, language);
            },
        };
    }

    const int Rate = 16000;
    /// <summary>Whisper is fed ten minutes at a time, cut where it's quiet, so a three-hour recording takes no more memory than a short one.</summary>
    const int Chunk = 600 * Rate, Search = 30 * Rate;

    /// <summary>Three quarters of the processor: the rest keeps the computer usable.</summary>
    static readonly int Threads = Math.Clamp(Environment.ProcessorCount * 3 / 4, 1, 16);

    // one at a time: each run takes most of the processor and up to a gigabyte
    static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task Run(Job job, string model, IReadOnlyList<string> formats, string? language)
    {
        await Gate.WaitAsync(job.Token);
        try { await Task.Run(() => All(job, Models.Get(model).Path, formats, language), job.Token); }
        catch (Exception ex) when (ex is DllNotFoundException or FileNotFoundException or BadImageFormatException || ex.Message.Contains("Native Library", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("AVX", StringComparison.Ordinal) || ex.Message.Contains("native whisper", StringComparison.OrdinalIgnoreCase))
        {
            if (Package.OldGlibc) throw new NotSupportedException(L.En("Speech recognition needs a newer Linux than this one: glibc 2.34, as in Ubuntu 22.04 and Debian 12"), ex);
            throw new NotSupportedException(L.En("Speech recognition couldn't start on this computer. It needs a processor with AVX2 and, on Linux, the library libgomp"), ex);
        }
        finally { Gate.Release(); }
    }

    static async Task All(Job job, string model, IReadOnlyList<string> formats, string? language)
    {
        using var factory = WhisperFactory.FromPath(model);
        int n = job.Inputs.Count, words = 0;
        var heard = new SortedSet<string>();
        for (int i = 0; i < n; i++)
        {
            int k = i;
            var src = job.Inputs[i];
            Voice.NeedsSound(src);
            var (cues, lang) = await Listen(factory, src, language, f => job.Report(k, n, f), job.Token);
            if (cues.Count == 0) { if (n == 1) throw new InvalidDataException(L.En("No speech was heard in {0}", Path.GetFileName(src))); continue; }
            if (lang != null) heard.Add(LanguageName(lang));
            words += cues.Sum(c => c.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
            foreach (var f in formats)
            {
                var dst = Paths.Beside(src, f);
                await File.WriteAllTextAsync(dst, f == "txt" ? Paragraphs(cues) : Subtitles.Write(Lines(cues), f), new UTF8Encoding(f == "srt"), job.Token);
                job.Outputs.Add(dst);
            }
        }
        if (job.Outputs.Count == 0) throw new InvalidDataException(L.En("No speech was heard in these files"));
        job.Summary = string.Join(" · ", heard.Append(L.N(words, "{0} word", "{0} words")));
    }

    static async Task<(List<Subtitles.Cue> Cues, string? Language)> Listen(WhisperFactory factory, string src, string? language, Action<double> report, CancellationToken ct)
    {
        double seconds = Math.Max(1, Media.Duration(src));
        using var reader = new Pcm.Reader(src, Rate, 1, ct);
        var cues = new List<Subtitles.Cue>();
        var buf = new float[Chunk];
        int have = 0;
        long at = 0; // samples before buf
        bool ended = false;
        var lang = language;
        while (!ended || have > 0)
        {
            if (!ended)
            {
                int got = reader.Read(buf.AsSpan(have));
                have += got;
                ended = have < Chunk;
            }
            int cut = ended ? have : Quietest(buf, have - Search, have);
            // Whisper hears words in pure silence; and it won't take less than a tenth of a second
            if (cut > Rate / 10 && Loud(buf.AsSpan(0, cut)))
            {
                var part = buf[..cut];
                lang ??= Detect(factory, part);
                double from = (double)at / Rate, len = (double)cut / Rate;
                await using var p = factory.CreateBuilder().WithThreads(Threads).WithLanguage(lang ?? "auto")
                    .WithProgressHandler(v => report((from + len * v / 100) / seconds)).Build();
                await foreach (var s in p.ProcessAsync(part, ct))
                {
                    var text = s.Text.Trim();
                    if (text.Length == 0 || Noise(text)) continue;
                    long a = (long)(from * 1000 + s.Start.TotalMilliseconds), b = (long)(from * 1000 + Math.Min(s.End.TotalMilliseconds, len * 1000));
                    // stuck on one phrase: Whisper's way of filling music and noise
                    if (cues.Count >= 2 && cues[^1].Text == text && cues[^2].Text == text) { cues[^1] = cues[^1] with { End = Math.Max(cues[^1].End, b) }; continue; }
                    cues.Add(new(a, Math.Max(a + 200, b), text));
                }
                ct.ThrowIfCancellationRequested();
            }
            at += cut;
            have -= cut;
            Array.Copy(buf, cut, buf, 0, have);
            report(at / (double)Rate / seconds);
        }
        return (cues, lang);
    }

    /// <summary>
    /// The smaller models often take Azerbaijani for Turkish, and then write it down in Turkish. Of real Turkish they are sure (0.92 and
    /// up on FLEURS clips), so an unsure "Turkish" is Azerbaijani; and on a computer that itself speaks Azerbaijani any "Turkish" is.
    /// </summary>
    static string? Detect(WhisperFactory factory, float[] samples)
    {
        // the first half minute that isn't silence
        int from = 0;
        while (from + 2 * Rate < samples.Length && !Loud(samples.AsSpan(from, Rate))) from += Rate;
        var probe = samples[from..Math.Min(samples.Length, from + 30 * Rate)];
        using var p = factory.CreateBuilder().WithThreads(Threads).WithLanguageDetection().Build();
        var (lang, sure) = p.DetectLanguageWithProbability(probe);
        Log.Info($"speech: language {lang} ({sure:0.00})");
        return lang == "tr" && (sure < 0.85 || L.Code == "az" || CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "az") ? "az" : lang;
    }

    static bool Loud(ReadOnlySpan<float> x)
    {
        foreach (var v in x) if (Math.Abs(v) > 0.003f) return true;
        return false;
    }

    /// <summary>The middle of the quietest 0.3 s between two points.</summary>
    static int Quietest(float[] x, int from, int to)
    {
        const int Len = Rate * 3 / 10, Jump = Rate / 20;
        double best = double.MaxValue;
        int at = to;
        for (int i = from; i + Len <= to; i += Jump)
        {
            double e = 0;
            for (int k = i; k < i + Len; k += 2) e += x[k] * x[k];
            if (e < best) { best = e; at = i + Len / 2; }
        }
        return at;
    }

    /// <summary>"[Music]", "(applause)", "♪": sounds, not words.</summary>
    static bool Noise(string t) => t is ['[', .., ']'] or ['(', .., ')'] or ['*', .., '*'] || t.All(c => !char.IsLetterOrDigit(c));

    /// <summary>Running text: a new paragraph after a pause, or after a sentence once one gets long.</summary>
    static string Paragraphs(List<Subtitles.Cue> cues)
    {
        var sb = new StringBuilder();
        int start = 0;
        for (int i = 0; i < cues.Count; i++)
        {
            if (i > 0)
            {
                bool sentence = cues[i - 1].Text[^1] is '.' or '?' or '!' or '…' or '。';
                if (cues[i].Start - cues[i - 1].End > 2000 || sentence && sb.Length - start > 500) { sb.Append("\n\n"); start = sb.Length; }
                else sb.Append(' ');
            }
            sb.Append(cues[i].Text);
        }
        return sb.Append('\n').ToString();
    }

    const int LineChars = 42;

    /// <summary>Subtitles people can read: at most two lines of 42 characters; a longer cue becomes several, its time shared by length.</summary>
    static List<Subtitles.Cue> Lines(List<Subtitles.Cue> cues)
    {
        var made = new List<Subtitles.Cue>();
        foreach (var c in cues)
        {
            var lines = new List<string>();
            var line = new StringBuilder();
            foreach (var w in c.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Length > 0 && line.Length + 1 + w.Length > LineChars) { lines.Add(line.ToString()); line.Clear(); }
                if (line.Length > 0) line.Append(' ');
                line.Append(w);
            }
            if (line.Length > 0) lines.Add(line.ToString());
            int total = Math.Max(1, lines.Sum(l => l.Length)), done = 0;
            for (int i = 0; i < lines.Count; i += 2)
            {
                var text = string.Join('\n', lines.Skip(i).Take(2));
                int len = lines.Skip(i).Take(2).Sum(l => l.Length);
                made.Add(new(c.Start + (c.End - c.Start) * done / total, c.Start + (c.End - c.Start) * (done + len) / total, text));
                done += len;
            }
        }
        return made;
    }
}
