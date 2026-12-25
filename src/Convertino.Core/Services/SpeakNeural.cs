using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Convertino.Services;

/// <summary>
/// The better voices: optional downloads that run on ONNX Runtime. Only what may be used for anything and needs no eSpeak
/// (GPL): Silero reads letters, the other two get their sounds from <see cref="EnglishSounds"/> and <see cref="TurkishSounds"/>.
/// </summary>
public static class NeuralVoices
{
    const string Paradee = "https://huggingface.co/sahilmahendrakar/Paradee-8M-v1.2/resolve/ed2934d4df8a4fd891e29584c5e1104649409765/onnx/paradee_int8.onnx";
    const string Misaki = "https://raw.githubusercontent.com/hexgrad/misaki/fba1236595f2d2bf21d414ba6e57d25256afada3/misaki/data/";

    public static readonly IReadOnlyList<Models.Model> Packs =
    [
        // the authors' server names files by version but has no revisions: the hash decides
        new("read-ru-az", "silero-cis.jit", "https://models.silero.ai/models/tts/ru/v5_cis_base_nostress.jit", "D7D361CAF78B8480BCD65A0C367AF665A2BF6F06C8507306E3781DC7C6CE781B", 91_695_221, "Silero v5 CIS (MIT)", "Read aloud")
        {
            More = [new("silero-stress.pt", "https://raw.githubusercontent.com/snakers4/silero-stress/d38096cae9bf3ac846bbb88705428f3ed3801b96/src/silero_stress/data/accentor.pt", "AECB207DF9DB34A079DE2BA91EDBA2A9333839AD24DE0CF17E7BC82424876786", 56_049_647)],
        },
        new("read-en", "paradee-8m.onnx", Paradee, "A6989796692AC173597E15D405C971989202D5C73CFAD65F22E90BD7B6C97DA1", 8_462_119, "Paradee-8M, misaki (Apache-2.0)", "Read aloud")
        {
            More =
            [
                new("misaki-us-gold.json", Misaki + "us_gold.json", "DC414872A49A28AE6C141463D502FD945F3B2FDE040484FDC47D00CC4612686F", 3_000_469), new("misaki-us-silver.json", Misaki + "us_silver.json", "DE8F67BE911BB6C659187B4A65FD966B6A30E56350E0F790D763210B053AC475", 3_099_517),
                new("misaki-gb-gold.json", Misaki + "gb_gold.json", "29E62F4B60261C88F7F3C2C7811CA3825978948090B72D2B27D565B729282F71", 2_838_552), new("misaki-gb-silver.json", Misaki + "gb_silver.json", "48131E2D92CCC41655F4543E87E0F938E71463EB5A54BE7F0693BB712EBB6BCE", 3_663_898),
            ],
        },
        new("read-tr", "tiny-voca-tr.onnx", "https://huggingface.co/oddadmix/tiny-voca-turkish/resolve/857b4d0948d654a0f9d486d87d8c1c0a98ca8775/onnx/model.onnx", "CD6B6E023E63E777131A095FA47DD9DC86289DBC9435BA4024AEDB6679C5D346", 21_371_959, "tiny-voca-turkish (Apache-2.0)", "Read aloud"),
    ];

    /// <summary>The number after the colon is the speaker in the model.</summary>
    public static readonly IReadOnlyList<SpeakVoice> All =
    [
        new("silero:16", "Ekaterina", "ru", "read-ru-az"), new("silero:51", "Zara", "ru", "read-ru-az"), new("silero:20", "Gamat", "ru", "read-ru-az"), new("silero:19", "Qamət", "az", "read-ru-az"),
        new("paradee:0", "Heart", "en-US", "read-en"), new("paradee:2", "Puck", "en-US", "read-en"), new("paradee:1", "Isabella", "en-GB", "read-en"), new("paradee:3", "Fable", "en-GB", "read-en"),
        new("voca:1", "Defne", "tr", "read-tr"), new("voca:0", "Kerem", "tr", "read-tr"),
    ];

    public static IEnumerable<string> Languages => All.Where(v => Models.Offered(v.Model!)).Select(v => Services.Languages.Base(v.Language)).Distinct();
    public static IEnumerable<SpeakVoice> For(string language) => All.Where(v => Services.Languages.Same(v.Language, language) && Models.Offered(v.Model!));

    public static ISpeaker Open(SpeakVoice voice, double speed)
    {
        int who = int.Parse(voice.Id[(voice.Id.IndexOf(':') + 1)..]);
        return voice.Id[..voice.Id.IndexOf(':')] switch { "silero" => new Silero(who, voice.Language, speed), "paradee" => new ParadeeVoice(who, speed), _ => new TurkishVoice(who, speed) };
    }

    internal static InferenceSession Session(string path, byte[]? graph = null)
    {
        using var o = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR, IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 6) };
        if (graph == null) return new(path, o);
        o.AddSessionConfigEntry("session.model_external_initializers_file_folder_path", Path.GetDirectoryName(path)!);
        return new(graph, o);
    }

    /// <summary>What a voice hands to its engine: written out in words, then in pieces it can take. Nothing speakable: no pieces.</summary>
    internal static IEnumerable<string> Pieces(string text, string language, int most) => SpeakCuts.Of(SpeakWords.Of(text, language), most).Select(p => p.Trim()).Where(p => p.Any(char.IsLetter));

    /// <summary>For tests: the words, and for Turkish and Azerbaijani the sounds or letters too, which need no download.</summary>
    internal static string Heard(string text, string language) => SpeakWords.Of(text, language) is var w && language switch { "az" => Silero.Spelled(w, "az", null), "tr" => TurkishSounds.Show(w), _ => null } is { } more ? w + "\n  " + more : w;

    internal static async Task<(float[], int)> Each(IEnumerable<string> pieces, Func<string, float[]> say, CancellationToken ct)
    {
        var all = new List<float[]>();
        await Task.Run(() => { foreach (var p in pieces) { ct.ThrowIfCancellationRequested(); all.Add(say(p)); } }, ct);
        return (all.Count == 1 ? all[0] : [.. all.SelectMany(a => a)], 24000);
    }

    internal static float[] Run(InferenceSession s, params (string Name, Array Data, int[] Shape)[] input)
    {
        var values = input.Select(i => i.Data is long[] l ? NamedOnnxValue.CreateFromTensor(i.Name, new DenseTensor<long>(l, i.Shape)) : NamedOnnxValue.CreateFromTensor(i.Name, new DenseTensor<float>((float[])i.Data, i.Shape))).ToList();
        using var r = s.Run(values, [s.OutputMetadata.Keys.First()]);
        return r.First().AsTensor<float>().ToArray();
    }
}

/// <summary>
/// Silero's voices for the languages around the Caspian. Their model is a TorchScript file; the graph beside this source
/// (tools/silero-graph.py writes it) is the same network for ONNX Runtime, without a single weight: those it reads from the
/// authors' own file. The last step, spectrum to sound, is done here.
/// </summary>
sealed class Silero : ISpeaker
{
    const string Symbols = "_|~!'+,-.:;?hабвгдежзийклмнопрстуфхцчшщъыьэюяёєіїјўґғҕҗҙқҝҡңҥҫүұҳҷҹһӑӗәӝӟӣӥӧөӯӱӳӵӏ—… ";
    const string AzLatin = "abcçdeəfgğhxıijkqlmnoöprsştuüvyzw", AzCyrillic = "абҹчдеәфҝғһхыижкглмноөпрсштуүвјзв";
    const int Fft = 1200, Hop = 300, Cut = 450;
    static readonly float[] Window = [.. Enumerable.Range(0, Fft).Select(i => (float)(.5 - .5 * Math.Cos(2 * Math.PI * i / Fft)))];
    readonly InferenceSession _s;
    readonly int _who;
    readonly string _language;
    readonly float _speed;
    readonly RussianStress? _stress;

    public int Most => 260;

    public Silero(int who, string language, double speed)
    {
        (_who, _language, _speed) = (who, language, (float)speed);
        var m = Models.Get("read-ru-az");
        using var r = Assembly.GetExecutingAssembly().GetManifestResourceStream("Convertino.silero-cis.graph")!;
        var graph = new byte[r.Length];
        r.ReadExactly(graph);
        _s = NeuralVoices.Session(m.Path, graph);
        if (language == "ru") _stress = RussianStress.Get(m.PathOf("silero-stress.pt"));
    }

    public Task<(float[] Samples, int Rate)> Say(string text, CancellationToken ct) => NeuralVoices.Each(NeuralVoices.Pieces(text, _language, 300), One, ct);

    internal static string Spelled(string text, string language, Func<string, string>? stress)
    {
        text = language == "az" ? text.Replace('I', 'ı').Replace('İ', 'i').ToLowerInvariant() : text.ToLowerInvariant();
        text = text.Replace("...", "…").Replace('–', '—').Replace("+", "");
        if (stress != null) text = stress(text);
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (language == "az" && AzLatin.IndexOf(c) is var i and >= 0) sb.Append(AzCyrillic[i]);
            else if (Symbols.IndexOf(c) > 2) sb.Append(c);
            else if (c is '(' or ')' or '"' && sb.Length > 0) sb.Append(c == '"' ? "" : ",");
            else if (char.IsLetter(c) && c.ToString().Normalize(NormalizationForm.FormD)[0] is var b && b != c && Spelled(b.ToString(), language, null) is { } plain) sb.Append(plain);
        }
        return sb.ToString();
    }

    float[] One(string text)
    {
        var said = Spelled(text, _language, _stress == null ? null : _stress.Mark);
        if (!said.Any(char.IsLetter)) return [];
        long[] ids = [1, .. said.Select(c => (long)Symbols.IndexOf(c)), 2];
        using var r = _s.Run([NamedOnnxValue.CreateFromTensor("ids", new DenseTensor<long>(ids, [1, ids.Length])), NamedOnnxValue.CreateFromTensor("speaker", new DenseTensor<long>(new long[] { _who }, [1])), NamedOnnxValue.CreateFromTensor("speed", new DenseTensor<float>(new[] { _speed }, [1]))], ["re", "im"]);
        var re = r[0].AsTensor<float>();
        return Sound(re.ToArray(), r[1].AsTensor<float>().ToArray(), re.Dimensions[0]);
    }

    /// <summary>Frames of half a spectrum, turned back, windowed and laid over each other.</summary>
    static float[] Sound(float[] re, float[] im, int frames)
    {
        const int Half = Fft / 2 + 1;
        var sum = new float[Hop * (frames - 1) + Fft];
        var weight = new float[sum.Length];
        Complex[] x = new Complex[Fft], y = new Complex[Fft];
        for (int f = 0; f < frames; f++)
        {
            for (int k = 0; k < Half; k++) x[k] = new(re[f * Half + k], im[f * Half + k]);
            for (int k = Half; k < Fft; k++) x[k] = Complex.Conjugate(x[Fft - k]);
            Inverse(x, 0, 1, y, 0, Fft);
            for (int i = 0; i < Fft; i++) { sum[f * Hop + i] += (float)y[i].Real / Fft * Window[i] / 2; weight[f * Hop + i] += Window[i] * Window[i]; }
        }
        var r = new float[Math.Max(0, sum.Length - 2 * Cut)];
        for (int i = 0; i < r.Length; i++) r[i] = Math.Clamp(sum[i + Cut] / Math.Max(1e-6f, weight[i + Cut]), -1, 1);
        return r;
    }

    static readonly Complex[] Turn = [.. Enumerable.Range(0, Fft).Select(i => Complex.FromPolarCoordinates(1, 2 * Math.PI * i / Fft))];

    /// <summary>1200 = 2·2·2·2·3·5·5, split one factor at a time.</summary>
    static void Inverse(Complex[] x, int from, int step, Complex[] y, int to, int n)
    {
        if (n == 1) { y[to] = x[from]; return; }
        int p = n % 2 == 0 ? 2 : n % 3 == 0 ? 3 : 5, m = n / p;
        for (int j = 0; j < p; j++) Inverse(x, from + j * step, step * p, y, to + j * m, m);
        Span<Complex> t = stackalloc Complex[5];
        for (int k = 0; k < m; k++)
        {
            for (int j = 0; j < p; j++) t[j] = y[to + j * m + k];
            for (int q = 0; q < p; q++)
            {
                var s = t[0];
                for (int j = 1; j < p; j++) s += t[j] * Turn[(long)j * (k + q * m) * step % Fft];
                y[to + q * m + k] = s;
            }
        }
    }

    public void Dispose() => _s.Dispose();
}

/// <summary>
/// Which vowel of a Russian word is stressed, and where е is ё: Silero's word model (MIT), read out of their package, a
/// dictionary of exceptions and a small network over pieces of the word. Their second model, for words like за́мок and замо́к
/// that only the sentence tells apart, isn't used: those get the commoner reading.
/// </summary>
public sealed class RussianStress
{
    static readonly ConcurrentDictionary<string, Lazy<RussianStress>> Open = new();
    public static RussianStress Get(string path) => Open.GetOrAdd(path, p => new(() => new(p))).Value;

    readonly Dictionary<string, (int Stress, int Yo)> _known = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> _grams = new(StringComparer.Ordinal);
    readonly float[] _embed;
    readonly float _scale, _zero;
    readonly (float[] W, float[] B)[] _stress, _yo;
    const int Dim = 16;

    RussianStress(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        byte[] Bytes(string end)
        {
            var e = zip.Entries.First(x => x.FullName.EndsWith(end, StringComparison.Ordinal));
            using var s = e.Open();
            var b = new byte[e.Length];
            s.ReadExactly(b);
            return b;
        }
        float[] Floats(int n) => MemoryMarshal.Cast<byte, float>(Bytes($"/.data/{n}.storage")).ToArray();
        (_scale, _zero, _embed) = (Floats(0)[0], Floats(1)[0], Floats(2));
        (float[], float[])[] Layers(int from) => [.. Enumerable.Range(0, 4).Select(i => (Floats(from + i * 2), Floats(from + i * 2 + 1)))];
        (_stress, _yo) = (Layers(3), Layers(11));

        // Python pickles, but only their strings and numbers are looked at; nothing in them is run
        string? word = null, last = null;
        var numbers = new List<int>();
        foreach (var (s, n) in Pickle(Bytes("/accentor_models/accentor")))
        {
            if (s != null)
            {
                if (last == "exceptions" || word != null) { if (word != null && numbers.Count == 2) _known.TryAdd(word, (numbers[0], numbers[1])); word = s; }
                if (s == "stress_token") break;
                last = s;
                numbers.Clear();
            }
            else if (word != null) numbers.Add(n);
        }
        bool grams = false;
        last = null;
        foreach (var (s, n) in Pickle(Bytes("/ts_code/0/data.pkl")))
            if (s == "ngram_dict") grams = true;
            else if (!grams) continue;
            else if (s == "Dict[str, int]") break;
            else if (s != null) last = s;
            else if (last != null) _grams.TryAdd(last, n);
        if (_known.Count < 1000 || _grams.Count < 1000) throw new InvalidDataException(L.En("The voice couldn't be opened"));
    }

    /// <summary>The strings and whole numbers of a pickle in their order.</summary>
    static IEnumerable<(string?, int)> Pickle(byte[] d)
    {
        for (int i = 0; i < d.Length;)
        {
            byte op = d[i++];
            switch ((char)op)
            {
                case 'X': int n = BitConverter.ToInt32(d, i); yield return (Encoding.UTF8.GetString(d, i + 4, n), 0); i += 4 + n; break;
                case 'K': yield return (null, d[i]); i++; break;
                case 'M': yield return (null, BitConverter.ToUInt16(d, i)); i += 2; break;
                case 'J': yield return (null, BitConverter.ToInt32(d, i)); i += 4; break;
                case 'h' or 'q' or '\x80': i++; break;
                case 'j' or 'r': i += 4; break;
                case 'G': i += 8; break;
                case '\x8a': i += 1 + d[i]; break;
                case 'c': for (int lines = 0; lines < 2; i++) if (d[i] == '\n') lines++; break;
            }
        }
    }

    int Best((float[] W, float[] B)[] net, float[] x, out double sure)
    {
        for (int l = 0; l < net.Length; l++)
        {
            var (w, b) = net[l];
            var y = new float[b.Length];
            for (int o = 0; o < y.Length; o++)
            {
                float s = b[o];
                for (int i = 0; i < x.Length; i++) s += w[o * x.Length + i] * x[i];
                y[o] = l < net.Length - 1 ? Math.Max(0, s) : s;
            }
            x = y;
        }
        int best = Array.IndexOf(x, x.Max());
        sure = 1 / x.Sum(v => Math.Exp(v - x[best]));
        return best;
    }

    const string Vowels = "аоуыэиеяёю";

    /// <summary>"стар+ый д+ом": a plus before each stressed vowel, as the voice wants it. Lower case only.</summary>
    public string Mark(string text) => Regex.Replace(text, "[а-яё]+", m => m.Index > 0 && text[m.Index - 1] == '-' && m.Value == "то" ? m.Value : Word(m.Value));

    string Word(string w)
    {
        if (w.Contains('ё')) return w.Replace("ё", "+ё");
        if (_known.TryGetValue(w, out var k) && k.Stress < w.Length) return (k.Yo >= 0 && k.Yo < w.Length ? w[..k.Yo] + "ё" + w[(k.Yo + 1)..] : w).Insert(Math.Max(0, k.Stress), "+");
        var vowels = Enumerable.Range(0, w.Length).Where(i => Vowels.Contains(w[i])).ToList();
        if (vowels.Count == 0 || w.Length > 60) return w;
        var x = new float[Dim];
        int found = 0;
        var framed = "<" + w + ">";
        for (int n = 1; n <= framed.Length; n++)
            for (int i = 0; i + n <= framed.Length; i++)
                if (_grams.TryGetValue(framed.Substring(i, n), out int g)) { found++; for (int j = 0; j < Dim; j++) x[j] += _embed[g * Dim + j]; }
        if (found == 0) { found = 1; for (int j = 0; j < Dim; j++) x[j] = _embed[_grams["UNK"] * Dim + j]; }
        for (int j = 0; j < Dim; j++) x[j] = _scale * (x[j] / found - _zero);
        int stress = Best(_stress, x, out double sure), yo = Best(_yo, x, out double yoSure);
        int at = stress < vowels.Count ? vowels[stress] : -1;
        var es = vowels.Where(i => w[i] == 'е').ToList();
        if (yo > 0 && yo <= es.Count && es[yo - 1] == at && yoSure > .5) w = w[..at] + "ё" + w[(at + 1)..];
        if (vowels.Count == 1) return w.Insert(vowels[0], "+");
        return at >= 0 && sure > .5 ? w.Insert(at, "+") : w;
    }
}

/// <summary>Paradee, eight million weights that learned from Kokoro: English in two American and two British voices.</summary>
sealed class ParadeeVoice : ISpeaker
{
    static readonly Dictionary<char, long> Ids = new()
    {
        [';'] = 1, [':'] = 2, [','] = 3, ['.'] = 4, ['!'] = 5, ['?'] = 6, ['—'] = 9, ['…'] = 10, ['"'] = 11, ['('] = 12, [')'] = 13, [' '] = 16, ['A'] = 24, ['I'] = 25, ['O'] = 31, ['Q'] = 33, ['S'] = 35, ['T'] = 36, ['W'] = 39, ['Y'] = 41, ['ᵊ'] = 42,
        ['a'] = 43, ['b'] = 44, ['c'] = 45, ['d'] = 46, ['e'] = 47, ['f'] = 48, ['h'] = 50, ['i'] = 51, ['j'] = 52, ['k'] = 53, ['l'] = 54, ['m'] = 55, ['n'] = 56, ['o'] = 57, ['p'] = 58, ['q'] = 59, ['r'] = 60, ['s'] = 61, ['t'] = 62, ['u'] = 63, ['v'] = 64, ['w'] = 65, ['x'] = 66, ['y'] = 67, ['z'] = 68,
        ['ɑ'] = 69, ['ɐ'] = 70, ['ɒ'] = 71, ['æ'] = 72, ['ɔ'] = 76, ['ð'] = 81, ['ʤ'] = 82, ['ə'] = 83, ['ɛ'] = 86, ['ɜ'] = 87, ['ɡ'] = 92, ['ɪ'] = 102, ['ŋ'] = 112, ['θ'] = 119, ['ɹ'] = 123, ['ɾ'] = 125, ['ʃ'] = 131, ['ʧ'] = 133, ['ʊ'] = 135, ['ʌ'] = 138, ['ʒ'] = 147, ['ʔ'] = 148, ['ˈ'] = 156, ['ˌ'] = 157, ['ː'] = 158, ['ᵻ'] = 177,
    };
    static readonly ConcurrentDictionary<bool, Lazy<EnglishSounds>> Sounds = new();
    readonly InferenceSession _s;
    readonly EnglishSounds _sounds;
    readonly int _who;
    readonly float _speed;

    public int Most => 300;

    public ParadeeVoice(int who, double speed)
    {
        (_who, _speed) = (who, (float)speed);
        var m = Models.Get("read-en");
        _s = NeuralVoices.Session(m.Path);
        _sounds = Sounds.GetOrAdd(who is 1 or 3, gb => new(() => new(m.PathOf($"misaki-{(gb ? "gb" : "us")}-gold.json"), m.PathOf($"misaki-{(gb ? "gb" : "us")}-silver.json"), gb))).Value;
    }

    public Task<(float[] Samples, int Rate)> Say(string text, CancellationToken ct) => NeuralVoices.Each(NeuralVoices.Pieces(text, "en", 300), One, ct);

    float[] One(string text)
    {
        var ids = _sounds.Of(text).Where(Ids.ContainsKey).Select(c => Ids[c]).ToList();
        // the model takes 512 with a rest at both ends: a longer piece, all capitals say, in two goes at a space
        if (ids.Count > 500)
        {
            var two = SpeakCuts.Of(text, Math.Max(20, text.Length / 2)).ToList();
            if (two.Count > 1) return [.. two.SelectMany(One)];
            ids = ids[..500];
        }
        return ids.Any(i => i > 16) ? NeuralVoices.Run(_s, ("input_ids", (long[])[0, .. ids, 0], [1, ids.Count + 2]), ("speed", new[] { _speed }, [1]), ("voice", new long[] { _who }, [1])) : [];
    }

    public void Dispose() => _s.Dispose();
}

/// <summary>tiny-voca-turkish: a woman's and a man's voice in 21 MB.</summary>
sealed class TurkishVoice(int who, double speed) : ISpeaker
{
    readonly InferenceSession _s = NeuralVoices.Session(Models.Get("read-tr").Path);

    public int Most => 260;

    public Task<(float[] Samples, int Rate)> Say(string text, CancellationToken ct) => NeuralVoices.Each(NeuralVoices.Pieces(text, "tr", 260), One, ct);

    float[] One(string text)
    {
        var (ids, stress) = TurkishSounds.Of(text);
        if (ids.Length > 510)
        {
            var two = SpeakCuts.Of(text, Math.Max(20, text.Length / 2)).ToList();
            if (two.Count > 1) return [.. two.SelectMany(One)];
        }
        if (!ids.Any(i => i > 11)) return [];
        return NeuralVoices.Run(_s, ("tokens", ids, [1, ids.Length]), ("stress", stress, [1, ids.Length]), ("voice", new long[] { who }, [1]), ("speed", new[] { (float)speed }, [1]), ("pitch_shift", new[] { 0f }, [1]), ("pitch_range", new[] { 1f }, [1]));
    }

    public void Dispose() => _s.Dispose();
}
