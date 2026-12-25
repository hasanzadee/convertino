using System.Globalization;
using System.Text;

namespace Convertino.Services;

/// <summary>What the Read aloud window remembers.</summary>
public sealed class SpeakPrefs
{
    /// <summary>The voice last used for each language.</summary>
    public Dictionary<string, string> Voices { get; set; } = [];
    public double Speed { get; set; } = 1;
    public string Format { get; set; } = "mp3";
}

/// <param name="Voice">Id or name; null: the one last used for the language, or the best there is.</param>
/// <param name="Split">A file for every chapter, in a folder.</param>
/// <param name="Agreed">The window showed the size of the download, no need to ask again.</param>
public sealed record SpeakChoice(string? Voice = null, double Speed = 1, string Format = "mp3", string? Language = null, bool Split = false, bool Agreed = false);

/// <summary>
/// The Read aloud petal: a document, a book, a page or subtitles as a sound file beside the original, with chapter marks where
/// there are chapters. The text comes from <see cref="SpeakText"/>, the voices from <see cref="SpeakVoices"/>. Sound goes to
/// ffmpeg as it is spoken, so a book takes no more memory than a page.
/// </summary>
public static class Speak
{
    public static readonly string[] Formats = ["mp3", "m4a", "opus", "wav", "m4b"];

    /// <summary>What can be made here: without ffmpeg only WAV.</summary>
    public static IReadOnlyList<string> Available => Media.Available ? Formats : ["wav"];

    public static bool Fits(IReadOnlyList<string> files) => files.Count > 0 && files.All(SpeakText.Fits);

    /// <summary>There is a voice, or one to be had.</summary>
    public static bool Offered => Platform.Current.Voices != null || NeuralVoices.All.Any(v => Models.Offered(v.Model!));

    public static PetalAction Petal(SpeakChoice c) => new()
    {
        Id = "speak-to", Label = c.Format.ToUpperInvariant(), Icon = "speak", Verb = L.T("Read aloud"), Short = L.T("Read aloud"), Run = j => Run(j, c),
    };

    // silence, in seconds
    const double AfterPiece = .12, AfterParagraph = .45, AfterChapter = 1.4;

    public static async Task Run(Job job, SpeakChoice c)
    {
        var format = c.Format.ToLowerInvariant();
        if (!Formats.Contains(format)) throw new ArgumentException(L.En("{0} isn't a format for this: mp3, m4a, opus, wav or m4b", c.Format));
        if (format != "wav" && !Media.Available) _ = Media.Exe; // says how to get ffmpeg
        double speed = double.IsFinite(c.Speed) ? Math.Clamp(c.Speed, .5, 3) : 1;
        int n = job.Inputs.Count;
        double seconds = 0;
        var spoken = new SortedSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < n; i++)
        {
            int k = i;
            var src = job.Inputs[i];
            var (chapters, left) = await SpeakText.Read(src, f => job.Report(k, n, f * .3), job.Token);
            var language = c.Language ?? Guess(chapters);
            var voice = SpeakVoices.Pick(c.Voice, language);
            // the window looked at the first file only: another one in another language gets a voice of its own
            if (i > 0 && c.Agreed && Guess(chapters) is var own && !Languages.Same(own, voice.Language) && SpeakVoices.For(own).Count > 0) voice = SpeakVoices.Pick(null, own);
            if (voice.Model != null) await Models.Require(job, voice.Model, c.Agreed);
            using var speaker = SpeakVoices.Open(voice, speed);
            seconds += await Task.Run(() => One(job, src, chapters, speaker, format, c.Split && chapters.Count > 1, f => job.Report(k, n, f)), job.Token);
            spoken.Add(voice.Name);
        }
        job.Summary = $"{string.Join(", ", spoken)} · {TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture)}";
        job.Saved = 0;
    }

    /// <summary>The language of the text, or of the computer when there's too little to tell.</summary>
    public static string Guess(IReadOnlyList<SpeakChapter> chapters)
    {
        var sb = new StringBuilder();
        // from the middle too: a book often opens with a page in another language
        foreach (var c in chapters.Skip(chapters.Count / 2).Concat(chapters.Take(chapters.Count / 2)))
            foreach (var p in c.Paragraphs) { sb.Append(p).Append('\n'); if (sb.Length > 12_000) goto enough; }
        enough:
        return Languages.Guess(sb.ToString()) ?? Languages.Norm(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) ?? "en";
    }

    /// <summary>The beginning, about fifteen seconds of it, for "Listen" in the window.</summary>
    public static async Task<double> Preview(IReadOnlyList<SpeakChapter> chapters, SpeakVoice voice, double speed, string wav, CancellationToken ct)
    {
        using var speaker = SpeakVoices.Open(voice, speed);
        var text = chapters.SelectMany(c => c.Paragraphs).FirstOrDefault(p => p.Length > 60) ?? chapters[0].Paragraphs[0];
        var (s, rate) = await Task.Run(() => speaker.Say(SpeakCuts.Of(text, Math.Min(speaker.Most, 220)).First(), ct), ct);
        using var w = new Wav.Writer(wav, rate);
        w.Write(Trimmed(s, rate));
        w.Finish();
        return (double)s.Length / rate;
    }

    static async Task<double> One(Job job, string src, IReadOnlyList<SpeakChapter> chapters, ISpeaker speaker, string format, bool split, Action<double> report)
    {
        var ct = job.Token;
        long all = chapters.Sum(c => c.Paragraphs.Sum(p => (long)p.Length)), done = 0;
        var made = new List<string>();
        string? dir = null;
        if (split) { dir = Paths.UniqueDir(Path.GetDirectoryName(src)!, Path.GetFileNameWithoutExtension(src)); Directory.CreateDirectory(dir); }
        Out? sink = null;
        double total = 0;
        try
        {
            var marks = new List<(double At, string Title)>();
            for (int c = 0; c < chapters.Count; c++)
            {
                var title = chapters[c].Title ?? L.T("Part {0}", c + 1);
                if (sink != null) marks.Add((sink.Seconds, title));
                foreach (var p in chapters[c].Paragraphs)
                {
                    foreach (var piece in SpeakCuts.Of(p, speaker.Most))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (piece.Any(char.IsLetterOrDigit))
                        {
                            var (s, rate) = await speaker.Say(piece, ct);
                            if (sink == null)
                            {
                                var path = split ? Paths.Unique(dir!, $"{(c + 1).ToString(new string('0', Math.Max(2, chapters.Count.ToString().Length)))} {Safe(title)}", format) : Paths.Beside(src, format);
                                sink = new(path, format, rate, split ? title : Path.GetFileNameWithoutExtension(src), split ? $"{c + 1}/{chapters.Count}" : null, ct);
                                made.Add(path);
                                marks.Add((0, title));
                            }
                            sink.Write(s, rate);
                            sink.Pause(AfterPiece);
                        }
                        done += piece.Length;
                        report(done / (double)Math.Max(1, all));
                    }
                    sink?.Pause(AfterParagraph);
                }
                if (!split) { sink?.Pause(AfterChapter); continue; }
                if (sink != null) { total += sink.Seconds; sink.Finish([]); sink.Dispose(); sink = null; }
                marks.Clear();
            }
            if (sink != null) { total += sink.Seconds; sink.Finish(marks); sink.Dispose(); sink = null; }
            if (made.Count == 0) throw new InvalidDataException(L.En("There is no text to read in {0}", Path.GetFileName(src)));
            job.Outputs.Add(dir ?? made[0]);
            return total;
        }
        catch
        {
            sink?.Dispose();
            foreach (var f in made) Media.TryDelete(f);
            try { if (dir != null) Directory.Delete(dir); } catch (IOException) { }
            throw;
        }
    }

    /// <summary>A chapter's title as a file name, on any system.</summary>
    static string Safe(string title)
    {
        var s = string.Concat(title.Select(c => char.IsControl(c) || c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' ? ' ' : c));
        s = string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (s.Length > 60) s = s[..(char.IsHighSurrogate(s[59]) ? 59 : 60)];
        return s.Trim(' ', '.') is { Length: > 0 } t ? t : "—";
    }

    /// <summary>Voices leave silence of their own at both ends, some a whole second: what's kept is the same for all.</summary>
    static ReadOnlySpan<float> Trimmed(float[] s, int rate)
    {
        const float Quiet = .0025f;
        int a = 0, b = s.Length, keep = rate / 25;
        while (a < b && Math.Abs(s[a]) < Quiet) a++;
        while (b > a && Math.Abs(s[b - 1]) < Quiet) b--;
        if (a == b) return [];
        a = Math.Max(0, a - keep);
        return s.AsSpan(a, Math.Min(s.Length, b + keep) - a);
    }

    /// <summary>The file being spoken into.</summary>
    sealed class Out : IDisposable
    {
        readonly string _path, _format, _title;
        readonly string? _track;
        readonly int _rate;
        readonly CancellationToken _ct;
        readonly Wav.Writer? _wav;
        readonly Pcm.Writer? _ff;
        long _samples;

        public double Seconds => _samples / (double)_rate;

        public Out(string path, string format, int rate, string title, string? track, CancellationToken ct)
        {
            (_path, _format, _rate, _title, _track, _ct) = (path, format, rate, title, track, ct);
            if (format == "wav") { _wav = new(path, rate); return; }
            // mono speech: what audiobooks are sold at
            string[] codec = format switch
            {
                "mp3" => ["-c:a", "libmp3lame", "-b:a", "64k", "-id3v2_version", "3"],
                "opus" => ["-c:a", "libopus", "-b:a", "32k", "-application", "voip"],
                _ => ["-c:a", "aac", "-b:a", "64k", "-f", "ipod", "-movflags", "+faststart"],
            };
            // rates below 16 kHz aren't for every encoder and player
            string[] resample = rate < 22050 && format != "opus" ? ["-ar", "22050"] : [];
            _ff = new(rate, 1, [.. resample, .. codec, "-metadata", "title=" + title, .. track == null ? Array.Empty<string>() : ["-metadata", "track=" + track], path], ct);
        }

        public void Write(float[] s, int rate)
        {
            if (rate != _rate) throw new InvalidDataException(L.En("The voice changed its sound half-way"));
            Put(Trimmed(s, rate));
        }

        public void Pause(double seconds) => Put(new float[(int)(seconds * _rate)]);

        void Put(ReadOnlySpan<float> s)
        {
            _wav?.Write(s);
            _ff?.Write(s);
            _samples += s.Length;
        }

        public void Finish(List<(double At, string Title)> marks)
        {
            _wav?.Finish();
            _ff?.Finish();
            if (_ff == null || marks.Count < 2) return;
            // where a chapter begins is only known now: the marks go in without encoding again
            var meta = Path.Combine(Paths.Temp, "chapters-" + Guid.NewGuid().ToString("N") + ".txt");
            var plain = _path + ".part";
            try
            {
                static string Esc(string s) => string.Concat(s.Select(c => c is '=' or ';' or '#' or '\\' ? "\\" + c : c is '\n' or '\r' ? " " : c.ToString()));
                var sb = new StringBuilder(";FFMETADATA1\ntitle=").Append(Esc(_title)).Append('\n');
                for (int i = 0; i < marks.Count; i++)
                    sb.Append("[CHAPTER]\nTIMEBASE=1/1000\nSTART=").Append((long)(marks[i].At * 1000)).Append("\nEND=").Append((long)((i + 1 < marks.Count ? marks[i + 1].At : Seconds) * 1000)).Append("\ntitle=").Append(Esc(marks[i].Title)).Append('\n');
                File.WriteAllText(meta, sb.ToString(), new UTF8Encoding(false));
                File.Move(_path, plain);
                string[] form = _format switch { "mp3" => ["-id3v2_version", "3", "-f", "mp3"], "opus" => ["-f", "opus"], _ => ["-movflags", "+faststart", "-f", "ipod"] };
                Media.Run(["-i", plain, "-f", "ffmetadata", "-i", meta, "-map", "0:a", "-map_metadata", "1", "-map_chapters", "1", "-c", "copy", .. form, _path], 0, null, _ct).GetAwaiter().GetResult();
            }
            finally { Media.TryDelete(meta); Media.TryDelete(plain); }
        }

        public void Dispose() { _wav?.Dispose(); _ff?.Dispose(); }
    }
}
