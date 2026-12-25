using System.Globalization;
using Convertino.Services;

namespace Convertino;

/// <summary><c>convertino speak …</c>: what the Read aloud window does.</summary>
static class SpeakCli
{
    internal const string Usage = """
        usage: convertino speak <files…> [--to mp3|m4a|opus|wav|m4b] [--voice <name>] [--speed <0.5–3>] [--lang <language>] [--split] [--out <place>]
               convertino speak --voices [--lang <language>]    the voices of this computer, and those to download
               convertino speak --text <files…>                 only show what would be read

          --to       the format (mp3; without ffmpeg only wav); a book gets chapter marks, m4b is the format of audiobooks
          --voice    a voice from --voices; without it the best one there is for the language of the text
          --lang     a code or a name: ru, az, "Turkish"; without it it is found out
          --split    a file for every chapter, in a folder
        """;

    public static async Task<int> Run(string[] a, TextWriter o, string? outPlace)
    {
        Settings.Load(); // the voice last used
        L.Reset();
        string? to = null, voice = null, lang = null;
        double speed = 1;
        int cuts = 0;
        bool list = false, split = false, show = false, words = false;
        var paths = new List<string>();
        for (int i = 0; i < a.Length; i++)
        {
            string? Next() => i + 1 < a.Length ? a[++i] : null;
            switch (a[i])
            {
                case "--to": to = Next()?.TrimStart('.').ToLowerInvariant() ?? ""; break;
                case "--voice": voice = Next() ?? ""; break;
                case "--lang": lang = Next() ?? ""; break;
                case "--speed":
                    if (!double.TryParse(Next()?.Replace(',', '.').TrimEnd('x'), NumberStyles.Float, CultureInfo.InvariantCulture, out speed) || speed is not (>= .5 and <= 3)) { o.WriteLine("--speed takes a number from 0.5 to 3"); return 2; }
                    break;
                case "--voices": list = true; break;
                case "--split": split = true; break;
                case "--text": show = true; break;
                case "--words": show = words = true; break;   // for tests: written out as a downloaded voice gets it
                case "--cuts": show = true; int.TryParse(Next(), out cuts); break;   // for tests: in the pieces a voice gets, a line each
                default:
                    if (a[i].StartsWith("--")) { o.WriteLine($"unknown option {a[i]}"); o.WriteLine(Usage); return 2; }
                    paths.Add(a[i]);
                    break;
            }
        }
        string? language = null;
        if (lang != null && lang != "auto" && (language = Languages.Find(lang)) == null) { o.WriteLine($"not a language: {lang}"); return 2; }
        if (list)
        {
            var all = SpeakVoices.System().Concat(NeuralVoices.All.Where(v => Models.Get(v.Model!).Supported)).Where(v => language == null || Languages.Same(v.Language, language)).ToList();
            foreach (var v in all)
                o.WriteLine($"{v.Id,-28} {v.Language,-7} {v.Name}{(v.Model is { } m && !Models.Get(m).Installed ? $"   {Paths.HumanSize(Models.Get(m).Size)} to download: convertino model install {m}" : "")}");
            if (all.Count == 0) o.WriteLine(language == null ? "no voices here" : SpeakVoices.Missing(language));
            return all.Count > 0 ? 0 : 1;
        }
        if (paths.Count == 0) { o.WriteLine(Usage); return 2; }
        if (Cli.Files(paths, o) is not { } files) return 2;
        if (files.FirstOrDefault(f => !SpeakText.Fits(f)) is { } odd) { o.WriteLine($"{Path.GetFileName(odd)} can't be read aloud: documents, pages, books, PDFs, text and subtitles can"); return 2; }
        if (show)
        {
            foreach (var f in files)
            {
                SpeakRead read;
                try { read = await SpeakText.Read(f, null, default); }
                catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException) { Console.Error.WriteLine(L.Saved(e.Message)); return 1; }
                foreach (var c in read.Chapters)
                {
                    o.WriteLine($"== {c.Title ?? "(no title)"}");
                    foreach (var p in cuts > 0 ? c.Paragraphs.SelectMany(p => SpeakCuts.Of(p, cuts)) : c.Paragraphs) o.WriteLine(words ? NeuralVoices.Heard(p, language ?? "en") : p);
                }
                // apart from the text, so that the text can be piped
                if (read.Left.Any) Console.Error.WriteLine($"{Path.GetFileName(f)}: {read.Left}");
            }
            return 0;
        }
        HalfMade.Sweep(); // what a killed run left
        to ??= Media.Available ? "mp3" : "wav";
        if (!Speak.Formats.Contains(to)) { o.WriteLine($"no such format here: {to}. There are {string.Join(", ", Speak.Formats)}"); return 2; }
        return await Cli.RunJob(Speak.Petal(new(voice, speed, to, language, split)), files, o, outPlace);
    }
}
