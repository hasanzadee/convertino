using System.Runtime.CompilerServices;
using System.Text;

namespace Convertino.Services;

/// <summary>
/// The chosen voice, and for text in a script it doesn't know another one that is installed here. A voice given letters it
/// can't read says nothing at all, without an error: so the script is looked at first, and what came out afterwards.
/// </summary>
sealed class SpeakReader : IDisposable
{
    readonly double _speed;
    readonly SpeakLeft _left;
    readonly SpeakVoice _main;
    readonly HashSet<string> _own;
    readonly Dictionary<string, ISpeaker> _open = [];
    /// <summary>For each foreign script its language, and the voice for it if there is one.</summary>
    readonly Dictionary<string, (string Language, SpeakVoice? Voice)> _others = [];
    readonly SortedSet<string> _names = new(StringComparer.Ordinal);

    public SpeakReader(SpeakVoice voice, double speed, IReadOnlyList<SpeakChapter> chapters, SpeakLeft left)
    {
        (_main, _speed, _left) = (voice, speed, left);
        _own = Scripts(voice);
        var foreign = new Dictionary<string, StringBuilder>();
        foreach (var p in chapters.SelectMany(c => c.Paragraphs))
            foreach (var (script, text) in Runs(p))
                if (script != null) { var sb = foreign.TryGetValue(script, out var b) ? b : foreign[script] = new(); if (sb.Length < 12_000) sb.Append(text).Append('\n'); }
        foreach (var (script, text) in foreign)
        {
            var t = text.ToString();
            var usual = script == "Hani" && t.Any(c => Script(c) == "Kana") ? "ja" : Usual.GetValueOrDefault(script, "en");
            var guess = Languages.Guess(t) is { } g && ScriptsOf(g).Contains(script) ? g : usual;
            SpeakVoice? other = null;
            foreach (var l in new[] { guess, usual }.Distinct()) if ((other = SpeakVoices.Here(l).FirstOrDefault(v => Scripts(v).Contains(script))) != null) break;
            _others[script] = (guess, other);
        }
    }

    /// <summary>The voices that spoke.</summary>
    public IEnumerable<string> Names => _names;
    /// <summary>Words that came out as sound.</summary>
    public int Said { get; private set; }

    /// <summary>A paragraph piece by piece: how much of the text each piece is, and its sound, empty when there is none.</summary>
    public async IAsyncEnumerable<(float[] Samples, int Rate, int Letters)> Say(string paragraph, [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var (script, run) in Runs(paragraph))
        {
            var voice = script == null ? _main : _others.TryGetValue(script, out var o) ? o.Voice : null;
            if (voice == null)
            {
                _left.Unread(_others.TryGetValue(script!, out var no) ? no.Language : Usual.GetValueOrDefault(script!, "en"), SpeakLeft.Words(run));
                yield return ([], 0, run.Length);
                continue;
            }
            if (!_open.TryGetValue(voice.Id, out var speaker)) _open[voice.Id] = speaker = SpeakVoices.Open(voice, _speed);
            foreach (var piece in SpeakCuts.Of(run, speaker.Most))
            {
                ct.ThrowIfCancellationRequested();
                int words = SpeakLeft.Words(piece);
                if (words == 0) { yield return ([], 0, piece.Length); continue; }
                var (s, rate) = await speaker.Say(piece, ct);
                var heard = Speak.Trimmed(s, rate).ToArray();
                // it was given words and stayed silent
                if (heard.Length == 0) _left.Unread(Languages.Base(script == null ? Languages.Guess(piece) ?? voice.Language : _others[script].Language), words);
                else { Said += words; _names.Add(voice.Name); }
                yield return (heard, rate, piece.Length);
            }
        }
    }

    // ---------- scripts ----------

    static readonly Dictionary<string, string> Usual = new()
    {
        ["Latn"] = "en", ["Cyrl"] = "ru", ["Grek"] = "el", ["Hebr"] = "he", ["Arab"] = "ar", ["Hani"] = "zh-Hans", ["Kana"] = "ja", ["Hang"] = "ko", ["Deva"] = "hi", ["Beng"] = "bn", ["Guru"] = "pa", ["Gujr"] = "gu", ["Orya"] = "or", ["Taml"] = "ta", ["Telu"] = "te", ["Knda"] = "kn", ["Mlym"] = "ml",
        ["Sinh"] = "si", ["Thai"] = "th", ["Laoo"] = "lo", ["Tibt"] = "bo", ["Mymr"] = "my", ["Geor"] = "ka", ["Ethi"] = "am", ["Khmr"] = "km", ["Armn"] = "hy",
    };

    static string? Script(char c) => !char.IsLetter(c) ? null : c switch
    {
        < '\u0250' or >= '\u1E00' and <= '\u1EFF' or >= '\uFF21' and <= '\uFF5A' or >= '\uFB00' and <= '\uFB06' => "Latn",
        >= '\u0370' and <= '\u03FF' or >= '\u1F00' and <= '\u1FFF' => "Grek", >= '\u0400' and <= '\u052F' => "Cyrl", >= '\u0530' and <= '\u058F' => "Armn", >= '\u0590' and <= '\u05FF' or >= '\uFB1D' and <= '\uFB4F' => "Hebr",
        >= '\u0600' and <= '\u06FF' or >= '\u0750' and <= '\u077F' or >= '\u08A0' and <= '\u08FF' or >= '\uFB50' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFC' => "Arab",
        >= '\u0900' and <= '\u097F' => "Deva", >= '\u0980' and <= '\u09FF' => "Beng", >= '\u0A00' and <= '\u0A7F' => "Guru", >= '\u0A80' and <= '\u0AFF' => "Gujr", >= '\u0B00' and <= '\u0B7F' => "Orya", >= '\u0B80' and <= '\u0BFF' => "Taml", >= '\u0C00' and <= '\u0C7F' => "Telu", >= '\u0C80' and <= '\u0CFF' => "Knda", >= '\u0D00' and <= '\u0D7F' => "Mlym", >= '\u0D80' and <= '\u0DFF' => "Sinh",
        >= '\u0E00' and <= '\u0E7F' => "Thai", >= '\u0E80' and <= '\u0EFF' => "Laoo", >= '\u0F00' and <= '\u0FFF' => "Tibt", >= '\u1000' and <= '\u109F' => "Mymr", >= '\u10A0' and <= '\u10FF' => "Geor", >= '\u1200' and <= '\u139F' => "Ethi", >= '\u1780' and <= '\u17FF' => "Khmr",
        >= '\u3040' and <= '\u30FF' => "Kana", >= '\u1100' and <= '\u11FF' or >= '\u3130' and <= '\u318F' or >= '\uAC00' and <= '\uD7AF' => "Hang", >= '\u3400' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF' or '\u3005' => "Hani",
        _ => null,
    };

    static string[] ScriptsOf(string language) => Languages.Base(language) switch
    {
        "ru" or "uk" or "be" or "bg" or "mk" or "kk" or "ky" or "tt" or "tg" or "mn" or "ba" or "cv" => ["Cyrl"], "sr" => ["Cyrl", "Latn"],
        "ar" or "fa" or "ur" or "ug" or "ps" or "sd" or "ckb" => ["Arab"], "he" or "yi" => ["Hebr"], "ja" => ["Kana", "Hani"], "ko" => ["Hang", "Hani"], "yue" or "cmn" or "hak" or "nan" => ["Hani"], "mr" or "ne" or "hi" or "sa" => ["Deva"], "as" => ["Beng"], "ti" => ["Ethi"],
        var l when l.StartsWith("zh", StringComparison.OrdinalIgnoreCase) => ["Hani"],
        var l when Usual.FirstOrDefault(u => u.Value == l).Key is { } s => [s],
        _ => ["Latn"],
    };

    /// <summary>Voices of the system read Latin letters besides their own, and so does the Russian download; the others only their own.</summary>
    static HashSet<string> Scripts(SpeakVoice v) => [.. ScriptsOf(v.Language), .. v.Model == null || Languages.Same(v.Language, "ru") ? ["Latn"] : Array.Empty<string>()];

    /// <summary>The text cut where the script changes to one the voice can't read and back; null is the voice's own part, with all signs and figures.</summary>
    IEnumerable<(string? Script, string Text)> Runs(string s)
    {
        int from = 0;
        string? now = null;
        for (int i = 0; i < s.Length; i++)
        {
            if (Script(s[i]) is not { } sc) continue;
            string? want = _own.Contains(sc) ? null : sc is "Kana" or "Hani" && !_own.Contains("Hani") ? "Hani" : sc;
            // one Greek letter is a sign: every voice has a name for it
            if (want == "Grek" && (i == 0 || Script(s[i - 1]) == null) && (i + 1 == s.Length || Script(s[i + 1]) == null)) want = null;
            if (want == now) continue;
            // the bracket or quote before a foreign word goes with it
            int cut = i;
            while (cut > from && s[cut - 1] is '(' or '«' or '"' or '“' or '„' or '[') cut--;
            if (cut > from) yield return (now, s[from..cut]);
            (from, now) = (cut, want);
        }
        if (from < s.Length) yield return (now, s[from..]);
    }

    /// <summary>Another rate, by a windowed sinc: for a voice that joins one with a rate of its own.</summary>
    internal static float[] Resample(float[] s, int from, int to)
    {
        if (from == to || s.Length == 0) return s;
        double step = from / (double)to, cut = Math.Min(1, 1 / step);
        int half = (int)Math.Ceiling(16 / cut);
        var r = new float[(int)(s.Length / step)];
        for (int i = 0; i < r.Length; i++)
        {
            double at = i * step, sum = 0, weight = 0;
            for (int k = Math.Max(0, (int)at - half + 1); k <= Math.Min(s.Length - 1, (int)at + half); k++)
            {
                double x = (at - k) * cut, w = Math.Abs(x) < 1e-9 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);
                w *= .5 + .5 * Math.Cos(Math.PI * Math.Clamp((at - k) / half, -1, 1));
                sum += w * s[k];
                weight += w;
            }
            r[i] = (float)(Math.Abs(weight) < 1e-9 ? 0 : sum / weight);
        }
        return r;
    }

    public void Dispose() { foreach (var s in _open.Values) s.Dispose(); }
}
