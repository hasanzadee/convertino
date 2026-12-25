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
/// <param name="Agreed">The model whose size and source the window showed beside the chosen voice: a yes to this one download and no other.</param>
public sealed record SpeakChoice(string? Voice = null, double Speed = 1, string Format = "mp3", string? Language = null, bool Split = false, string? Agreed = null);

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
        var all = new SpeakLeft();
        Exception? first = null;
        for (int i = 0; i < n; i++)
        {
            int k = i;
            var src = job.Inputs[i];
            try
            {
                var (chapters, left) = await SpeakText.Read(src, f => job.Report(k, n, f * .3), job.Token);
                var language = c.Language ?? Guess(chapters);
                var voice = SpeakVoices.Pick(c.Voice, language);
                // the window looked at the first file only: another one in another language gets a voice of its own
                if (i > 0 && c.Agreed != null && Guess(chapters) is var own && !Languages.Same(own, voice.Language) && SpeakVoices.For(own).Count > 0) voice = SpeakVoices.Pick(null, own);
                if (voice.Model is { } m && !Models.Get(m).Installed)
                {
                    bool yes = c.Agreed == m;
                    if (!yes && job.Ask != null)
                    {
                        yes = await job.Ask(L.T("Download the voice {0}?", $"{voice.Name} · {Languages.Name(Languages.Base(voice.Language))}"),
                            L.T("{0} is to be read by it. {1}, once; after that it works offline, on your computer.", Path.GetFileName(src), SpeakVoices.Offer(voice)), L.T("Download"), L.T("No"), Models.Get(m).Name);
                        if (!yes) throw new Refused(L.En("The voice {0} wasn't downloaded", voice.Name));
                    }
                    await Models.Require(job, m, yes); // where nobody can be asked it says how to get it
                }
                using var reader = new SpeakReader(voice, speed, chapters, left);
                seconds += await Task.Run(() => One(job, src, chapters, reader, left, format, c.Split && chapters.Count > 1, f => job.Report(k, n, f)), job.Token);
                spoken.UnionWith(reader.Names);
                if (n > 1 && left.Any) all.Say($"{Path.GetFileName(src)}: {left}"); else all.Add(left);
            }
            // one file of several that can't be read doesn't take the others with it
            catch (Exception e) when (n > 1 && e is not (OperationCanceledException or OutOfMemoryException) && !job.Token.IsCancellationRequested)
            {
                first ??= e;
                Log.Error("read aloud", e);
                all.Say(e is Refused ? L.T("{0} wasn't read: {1}", Path.GetFileName(src), L.Saved(e.Message)) : L.T("{0} wasn't read: {1}", Path.GetFileName(src), Jobs.Friendly(e)));
            }
            catch (Refused) { throw new OperationCanceledException(); }
        }
        if (job.Outputs.Count == 0) throw first is null or Refused ? new OperationCanceledException() : first;
        job.Summary = $"{string.Join(", ", spoken)} · {TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture)}" + (all.Any ? $". {all}" : "");
        job.Saved = 0;
        // a script has to learn of it, too
        if (first != null && job.Ask == null) throw new InvalidDataException(all.ToString());
    }

    /// <summary>"No" to a download: this file is left out, nothing went wrong.</summary>
    sealed class Refused(string message) : Exception(message);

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
        var left = new SpeakLeft();
        using var reader = new SpeakReader(voice, speed, chapters, left);
        var text = chapters.SelectMany(c => c.Paragraphs).FirstOrDefault(p => p.Length > 60) ?? chapters[0].Paragraphs[0];
        return await Task.Run(async () =>
        {
            await foreach (var (s, rate, _) in reader.Say(SpeakCuts.Of(text, 220).First(), ct))
            {
                if (s.Length == 0) continue;
                using var w = new Wav.Writer(wav, rate);
                w.Write(s);
                w.Finish();
                return (double)s.Length / rate;
            }
            throw new InvalidDataException(L.En("The voice {0} can't read this text", voice.Name));
        }, ct);
    }

    static async Task<double> One(Job job, string src, IReadOnlyList<SpeakChapter> chapters, SpeakReader reader, SpeakLeft left, string format, bool split, Action<double> report)
    {
        var ct = job.Token;
        long all = chapters.Sum(c => c.Paragraphs.Sum(p => (long)p.Length)), done = 0;
        string home = Path.GetDirectoryName(src)!, name = Path.GetFileNameWithoutExtension(src);
        // nothing stands under its final name before it's whole
        using var folder = split ? HalfMade.Folder(home, name) : null;
        HalfMade? file = null;
        Out? sink = null;
        double total = 0;
        int files = 0;
        try
        {
            var marks = new List<(double At, string Title)>();
            for (int c = 0; c < chapters.Count; c++)
            {
                var title = chapters[c].Title ?? L.T("Part {0}", c + 1);
                if (sink != null) marks.Add((sink.Seconds, title));
                foreach (var p in chapters[c].Paragraphs)
                {
                    await foreach (var (s, rate, letters) in reader.Say(p, ct))
                    {
                        if (s.Length > 0)
                        {
                            if (sink == null)
                            {
                                file = split ? HalfMade.Of(folder!.Path, $"{(c + 1).ToString(new string('0', Math.Max(2, chapters.Count.ToString().Length)))} {Safe(title)}", format) : HalfMade.Of(home, name, format);
                                sink = new(file, format, rate, split ? title : name, split ? $"{c + 1}/{chapters.Count}" : null, ct);
                                marks.Add((0, title));
                            }
                            sink.Write(s, rate);
                            sink.Pause(AfterPiece);
                        }
                        done += letters;
                        report(done / (double)Math.Max(1, all));
                    }
                    sink?.Pause(AfterParagraph);
                }
                if (!split) { sink?.Pause(AfterChapter); continue; }
                if (sink != null) End([]);
                marks.Clear();
            }
            if (sink != null) End(marks);
            if (files == 0) throw SpeakText.Nothing(src, left);
            if (split) job.Outputs.Add(folder!.Finish());
            return total;

            void End(List<(double, string)> at)
            {
                total += sink!.Seconds;
                sink.Finish(at, left);
                sink.Dispose();
                sink = null;
                var to = file!.Finish();
                file = null;
                files++;
                if (!split) job.Outputs.Add(to);
            }
        }
        finally { sink?.Dispose(); file?.Dispose(); }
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
    internal static ReadOnlySpan<float> Trimmed(float[] s, int rate)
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
        readonly HalfMade _file;
        readonly string _format, _title;
        readonly string? _track;
        readonly int _rate;
        readonly CancellationToken _ct;
        readonly Wav.Writer? _wav;
        readonly Pcm.Writer? _ff;
        long _samples;

        public double Seconds => _samples / (double)_rate;

        public Out(HalfMade file, string format, int rate, string title, string? track, CancellationToken ct)
        {
            (_file, _format, _rate, _title, _track, _ct) = (file, format, rate, title, track, ct);
            if (format == "wav") { _wav = new(file.Path, rate); return; }
            // mono speech: what audiobooks are sold at
            string[] codec = format switch
            {
                "mp3" => ["-c:a", "libmp3lame", "-b:a", "64k", "-id3v2_version", "3"],
                "opus" => ["-c:a", "libopus", "-b:a", "32k", "-application", "voip"],
                _ => ["-c:a", "aac", "-b:a", "64k", "-movflags", "+faststart"],
            };
            // rates below 16 kHz aren't for every encoder and player
            string[] resample = rate < 22050 && format != "opus" ? ["-ar", "22050"] : [];
            _ff = new(rate, 1, [.. resample, .. codec, "-metadata", "title=" + title, .. track == null ? Array.Empty<string>() : ["-metadata", "track=" + track], "-f", Container, file.Path], ct);
        }

        string Container => _format switch { "mp3" => "mp3", "opus" => "opus", _ => "ipod" };

        // a second voice may have a rate of its own
        public void Write(float[] s, int rate) => Put(SpeakReader.Resample(s, rate, _rate));

        public void Pause(double seconds) => Put(new float[(int)(seconds * _rate)]);

        void Put(ReadOnlySpan<float> s)
        {
            _wav?.Write(s);
            _ff?.Write(s);
            _samples += s.Length;
        }

        public void Finish(List<(double At, string Title)> marks, SpeakLeft left)
        {
            _wav?.Finish();
            _ff?.Finish();
            _wav?.Dispose();
            _ff?.Dispose();
            if (_ff == null || marks.Count < 2) return;
            // where a chapter begins is only known now: the marks go into a copy, without encoding again. The sound itself is
            // finished and stays, whatever becomes of the copy
            try { Mark(marks); }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            {
                Log.Error("read aloud: chapter marks", e);
                left.Say(L.T("The chapter marks couldn't be written; the sound is complete without them"));
            }
        }

        void Mark(List<(double At, string Title)> marks)
        {
            var meta = Path.Combine(Paths.Temp, "chapters-" + Guid.NewGuid().ToString("N") + ".txt");
            using var copy = HalfMade.Of(Path.GetDirectoryName(_file.Path)!, "marks", _format);
            try
            {
                static string Esc(string s) => string.Concat(s.Select(c => c is '=' or ';' or '#' or '\\' ? "\\" + c : c is '\n' or '\r' ? " " : c.ToString()));
                bool opus = _format == "opus";
                var sb = new StringBuilder(";FFMETADATA1\ntitle=").Append(Esc(_title)).Append('\n');
                for (int i = 0; i < marks.Count; i++)
                {
                    long ms = (long)Math.Round(marks[i].At * 1000), end = (long)Math.Round((i + 1 < marks.Count ? marks[i + 1].At : Seconds) * 1000);
                    // ffmpeg rounds the seconds of these up from .500 and keeps the .500 as well: a second late. So they are written here
                    if (opus) sb.Append(CultureInfo.InvariantCulture, $"CHAPTER{i:000}={ms / 3600000:00}:{ms / 60000 % 60:00}:{ms / 1000 % 60:00}.{ms % 1000:000}\nCHAPTER{i:000}NAME={Esc(marks[i].Title)}\n");
                    else sb.Append(CultureInfo.InvariantCulture, $"[CHAPTER]\nTIMEBASE=1/1000\nSTART={ms}\nEND={end}\ntitle={Esc(marks[i].Title)}\n");
                }
                File.WriteAllText(meta, sb.ToString(), new UTF8Encoding(false));
                Fault.At("marks");
                string[] form = _format switch { "mp3" => ["-id3v2_version", "3"], "opus" => [], _ => ["-movflags", "+faststart"] };
                Media.Run(["-i", _file.Path, "-f", "ffmetadata", "-i", meta, "-map", "0:a", "-map_metadata", "1", "-map_chapters", opus ? "-1" : "1", "-c", "copy", .. form, "-f", Container, copy.Path], 0, null, _ct).GetAwaiter().GetResult();
                // all of the sound has to be in the copy before it takes the place of the first
                if (new FileInfo(copy.Path) is not { Exists: true, Length: > 0 } || Media.FFprobe != null && Math.Abs(Media.Duration(copy.Path) - Seconds) > 1 + Seconds * .01) throw new IOException("the copy with the marks is shorter than the sound");
                _file.Take(copy);
            }
            finally { Media.TryDelete(meta); }
        }

        public void Dispose() { _wav?.Dispose(); _ff?.Dispose(); }
    }
}
