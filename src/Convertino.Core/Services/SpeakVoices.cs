using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <param name="Id">What settings and the command line call it: "Irina", "neural:aze_gamat".</param>
/// <param name="Language">"ru", "en-US".</param>
/// <param name="Model">The download a neural voice needs (<see cref="Models"/>); null for a voice of the system.</param>
public sealed record SpeakVoice(string Id, string Name, string Language, string? Model = null)
{
    /// <summary>How far it is from the usual way to speak its language: 0 the usual one, higher a dialect.</summary>
    public int Rank { get; init; }

    /// <summary>"Irina · Russian (Russia)" would say it twice: the region only when it matters.</summary>
    public string Region => Language.Contains('-') ? Language[(Language.IndexOf('-') + 1)..].ToUpperInvariant() : "";
}

/// <summary>The voices the computer came with, or its owner added. Nothing of them ships with the app.</summary>
public interface ISystemVoices
{
    IReadOnlyList<SpeakVoice> List();
    /// <summary>The longest text to hand over at once.</summary>
    int Most => 1200;
    /// <summary>A WAV file with these words. <paramref name="speed"/> 1 = as the voice is.</summary>
    Task<byte[]> Say(SpeakVoice voice, string text, double speed, CancellationToken ct);
}

/// <summary>One voice, ready to read. Text goes in piece by piece, sound comes out at one rate throughout.</summary>
public interface ISpeaker : IDisposable
{
    int Most { get; }
    Task<(float[] Samples, int Rate)> Say(string text, CancellationToken ct);
}

public static class SpeakVoices
{
    static IReadOnlyList<SpeakVoice>? _system;

    /// <summary>The system's voices. Asked once: a voice added later shows after a restart, or with <paramref name="again"/>.</summary>
    public static IReadOnlyList<SpeakVoice> System(bool again = false)
    {
        if (_system != null && !again) return _system;
        try { return _system = Platform.Current.Voices is { } v ? [.. v.List().OrderBy(x => x.Language, StringComparer.Ordinal)] : []; }
        catch (Exception ex) { Log.Error("system voices", ex); return _system = []; }
    }

    /// <summary>Everything that speaks this language, the system's own first; neural ones that aren't downloaded only while AI petals are on.</summary>
    public static IReadOnlyList<SpeakVoice> For(string language) =>
        [.. System().Where(v => Speaks(v, language)).OrderByDescending(v => v.Language.Equals(language, StringComparison.OrdinalIgnoreCase)).ThenByDescending(v => Code(v) == language).ThenBy(v => v.Rank), .. NeuralVoices.For(language)];

    /// <summary>The app's spelling of what a system calls the language of its voice: "zh-CN" and espeak's "cmn" are zh-Hans.</summary>
    static string Code(SpeakVoice v) => v.Language == "cmn" || v.Language.StartsWith("cmn-", StringComparison.OrdinalIgnoreCase) ? "zh-Hans" : Languages.Norm(v.Language) ?? v.Language;

    /// <summary>A Chinese voice reads both ways of writing.</summary>
    public static bool Speaks(SpeakVoice v, string language) => Languages.Same(Code(v), language) || Code(v).StartsWith("zh", StringComparison.OrdinalIgnoreCase) && language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    /// <summary>What can read this language this minute, the best first: nothing that would have to be downloaded.</summary>
    public static IEnumerable<SpeakVoice> Here(string language) => For(language).Where(v => v.Model == null || Models.Get(v.Model).Installed).OrderByDescending(v => Settings.Current.Speak.Voices.GetValueOrDefault(Languages.Base(language)) == v.Id).ThenByDescending(v => v.Model != null);

    /// <summary>"Qamət · Azərbaycanca, 141 MB from models.silero.ai": what a yes is asked for.</summary>
    public static string Offer(SpeakVoice v) => Models.Get(v.Model!) is var m ? L.T("{0} from {1}", Paths.HumanSize(m.Size), string.Join(", ", m.Parts.Select(p => new Uri(p.Url).Host).Distinct())) : "";

    /// <summary>The languages something here can read, for the window's list.</summary>
    public static IReadOnlyList<string> Spoken() => [.. System().Select(v => Languages.Base(Code(v))).Concat(NeuralVoices.Languages).Distinct().OrderBy(c => Languages.Name(c), StringComparer.CurrentCulture)];

    /// <summary>The voice asked for by id or name; without one the last used, else a downloaded neural one, else the system's.</summary>
    public static SpeakVoice Pick(string? wanted, string language)
    {
        var all = For(language);
        if (wanted is { Length: > 0 })
        {
            var any = System().Concat(NeuralVoices.All).ToList();
            return any.FirstOrDefault(v => v.Id.Equals(wanted, StringComparison.OrdinalIgnoreCase)) ?? all.Concat(any).FirstOrDefault(v => v.Name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase))
                ?? throw new ArgumentException(L.En("There is no voice called {0}. See them all with: convertino speak --voices", wanted));
        }
        if (Settings.Current.Speak.Voices.GetValueOrDefault(Languages.Base(language)) is { } last && all.FirstOrDefault(v => v.Id == last) is { } kept && (kept.Model == null || Models.Get(kept.Model).Installed)) return kept;
        return all.FirstOrDefault(v => v.Model != null && Models.Get(v.Model).Installed) ?? all.FirstOrDefault() ?? throw new NotSupportedException(Missing(language));
    }

    // what Windows has to offer under Settings › Time & language › Speech
    static readonly HashSet<string> Windows = ["ar", "bg", "ca", "cs", "da", "de", "el", "en", "es", "fi", "fr", "he", "hi", "hr", "hu", "id", "it", "ja", "ko", "ms", "nb", "nl", "pl", "pt", "ro", "ru", "sk", "sl", "sv", "ta", "th", "tr", "vi", "zh-Hans", "zh-Hant"];

    /// <summary>English, for an exception: that there is no voice for the language, and how to get one.</summary>
    public static string Missing(string language)
    {
        var name = Languages.Name(language);
        // built from whole sentences, so each can be translated
        var how = OperatingSystem.IsWindows() ? Windows.Contains(Languages.Base(language)) ? L.En("This computer has no voice for {0}. Add one in Settings › Time & language › Speech › Manage voices, then start Convertino again", name)
                : L.En("This computer has no voice for {0}, and Windows has none to add", name)
            : OperatingSystem.IsMacOS() ? L.En("This Mac has no voice for {0}. Look for one in System Settings › Accessibility, next to System Voice", name)
            : System().Count == 0 ? L.En("This computer has no voices. Install the package espeak-ng, then start Convertino again")
            : L.En("This computer has no voice for {0}", name);
        return how;
    }

    public static ISpeaker Open(SpeakVoice voice, double speed) => voice.Model != null ? NeuralVoices.Open(voice, speed) : new SystemSpeaker(Platform.Current.Voices ?? throw new NotSupportedException(Missing(voice.Language)), voice, speed);

    sealed class SystemSpeaker(ISystemVoices voices, SpeakVoice voice, double speed) : ISpeaker
    {
        public int Most => voices.Most;
        public async Task<(float[], int)> Say(string text, CancellationToken ct) => Wav.Read(await voices.Say(voice, text, speed, ct));
        public void Dispose() { }
    }
}

/// <summary>
/// macOS' own <c>say</c>, and eSpeak NG where a Linux user has installed it: both separate programs that belong to the system.
/// The words go through a file or standard input, never through the arguments, where every program could read them.
/// </summary>
public sealed partial class CommandVoices : ISystemVoices
{
    readonly string _exe;
    readonly bool _say;

    CommandVoices(string exe, bool say) => (_exe, _say) = (exe, say);

    public static ISystemVoices? Find() =>
        OperatingSystem.IsMacOS() ? File.Exists("/usr/bin/say") ? new CommandVoices("/usr/bin/say", true) : null
        : OperatingSystem.IsLinux() && (Paths.Which("espeak-ng") ?? Paths.Which("espeak")) is { } e ? new CommandVoices(e, false) : null;

    static ProcessStartInfo Start(string exe, IEnumerable<string> args) => new(exe, args)
    {
        RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false),
    };

    public IReadOnlyList<SpeakVoice> List()
    {
        using var p = Process.Start(Start(_exe, _say ? ["-v", "?"] : ["--voices"]))!;
        p.StandardInput.Close();
        p.ErrorDataReceived += (_, _) => { };
        p.BeginErrorReadLine();
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit(5000);
        return _say ? Mac(text) : Espeak(text);
    }

    /// <summary>"Milena (Enhanced)   ru_RU    # Здравствуйте!"; the joke voices come last there and speak US English.</summary>
    internal static IReadOnlyList<SpeakVoice> Mac(string text)
    {
        var r = new List<SpeakVoice>();
        foreach (Match m in MacRx().Matches(text.Replace("\r", "")))
        {
            var name = m.Groups[1].Value.Trim();
            if (Novelty.Contains(name.Split(" (")[0])) continue;
            r.Add(new(name, name, m.Groups[2].Value.Replace('_', '-')));
        }
        return r;
    }

    static readonly HashSet<string> Novelty = ["Albert", "Bad News", "Bahh", "Bells", "Boing", "Bubbles", "Cellos", "Good News", "Jester", "Organ", "Superstar", "Trinoids", "Whisper", "Wobble", "Zarvox", "Deranged", "Hysterical", "Pipe Organ"];

    [GeneratedRegex(@"^(\S.*?)\s+([a-z]{2,3}[_-][A-Za-z0-9]{2,4})\s+#", RegexOptions.Multiline)] private static partial Regex MacRx();

    /// <summary>Columns: priority, language, age/gender, name, file, other languages.</summary>
    internal static IReadOnlyList<SpeakVoice> Espeak(string text)
    {
        var r = new List<SpeakVoice>();
        foreach (var l in text.Split('\n').Skip(1))
        {
            var c = l.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (c.Length < 5 || c[1].Length < 2 || c[4].StartsWith("mb/", StringComparison.Ordinal) || r.Any(v => v.Id == c[1])) continue;
            // "(en 2)": how good it is as plain English
            var plain = $"({c[1].Split('-')[0]} ";
            int at = l.IndexOf(plain, StringComparison.Ordinal);
            int rank = !c[1].Contains('-') ? 0 : at > 0 && int.TryParse(l.AsSpan(at + plain.Length, Math.Max(0, l.IndexOf(')', at) - at - plain.Length)), out var n) ? n : 50;
            r.Add(new(c[1], "eSpeak " + c[3].Replace('_', ' '), c[1]) { Rank = rank });
        }
        return r;
    }

    /// <summary>
    /// "say" takes [[rate 90]] in a text as an order to itself, and on newer Macs the tags of SSML too, even with a space inside:
    /// <c>&lt; break time="60s"/></c> is a minute of silence. Other brackets are read the same and order nothing. "a &lt; b" stays.
    /// </summary>
    internal static string Plain(string text) => TagRx().Replace(text.Replace("[[", "[ ["), "‹");

    [GeneratedRegex(@"<(?=[\p{L}_/!?]|\s+[/!?\s]*(?:[a-z]+:|speak|break|prosody|emphasis|say-as|phoneme|sub|audio|voice|mark|lexicon|lookup|desc|par|seq|media|lang|token|meta|paragraph|sentence)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex TagRx();

    public async Task<byte[]> Say(SpeakVoice voice, string text, double speed, CancellationToken ct)
    {
        var wav = Path.Combine(Paths.Temp, "speak-" + Guid.NewGuid().ToString("N") + ".wav");
        int words = (int)Math.Round(Math.Clamp(175 * speed, 80, 450));
        try
        {
            using var p = Process.Start(Start(_exe, _say ? ["-v", voice.Id, "-r", words.ToString(CultureInfo.InvariantCulture), "-f", "-", "-o", wav, "--file-format=WAVE", "--data-format=LEI16@22050"]
                : ["-v", voice.Id, "-s", words.ToString(CultureInfo.InvariantCulture), "-b", "1", "--stdin", "-w", wav]))!;
            using var stop = ct.Register(() => { try { p.Kill(true); } catch { } });
            var err = p.StandardError.ReadToEndAsync(CancellationToken.None);
            _ = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
            try { await p.StandardInput.WriteAsync((_say ? Plain(text) : text).AsMemory(), ct); p.StandardInput.Close(); }
            catch (IOException) { }
            await p.WaitForExitAsync(CancellationToken.None);
            ct.ThrowIfCancellationRequested();
            if (p.ExitCode != 0 || !File.Exists(wav)) throw new IOException(L.En("The voice {0} couldn't read this: {1}", voice.Name, (await err).Trim() is { Length: > 300 } e ? e[..300] : (await err).Trim()));
            return await File.ReadAllBytesAsync(wav, ct);
        }
        finally { Media.TryDelete(wav); }
    }
}

/// <summary>Sound files without ffmpeg: what a voice hands over, and the result where nothing else can be made.</summary>
public static class Wav
{
    /// <summary>One channel, whatever was in it. Some programs leave the sizes open when they write to a pipe.</summary>
    public static (float[] Samples, int Rate) Read(byte[] d)
    {
        static IOException Bad() => new(L.En("The voice answered with something that isn't sound"));
        if (d.Length < 44 || Encoding.ASCII.GetString(d, 0, 4) != "RIFF" || Encoding.ASCII.GetString(d, 8, 4) != "WAVE") throw Bad();
        int rate = 0, channels = 0, bits = 0, kind = 0;
        for (long at = 12; at + 8 <= d.Length;)
        {
            var id = Encoding.ASCII.GetString(d, (int)at, 4);
            long size = BitConverter.ToUInt32(d, (int)at + 4);
            int from = (int)at + 8;
            if (id == "fmt " && from + 16 <= d.Length) (kind, channels, rate, bits) = (BitConverter.ToUInt16(d, from), BitConverter.ToUInt16(d, from + 2), BitConverter.ToInt32(d, from + 4), BitConverter.ToUInt16(d, from + 14));
            if (id == "data")
            {
                if (rate is < 4000 or > 400_000 || channels is < 1 or > 8 || bits is not (8 or 16 or 32)) throw Bad();
                int frame = channels * bits / 8, n = (int)(Math.Min(size, d.Length - from) / frame);
                var r = new float[n];
                for (int i = 0; i < n; i++)
                {
                    float v = 0;
                    for (int c = 0; c < channels; c++)
                    {
                        int o = from + i * frame + c * bits / 8;
                        v += bits == 16 ? BitConverter.ToInt16(d, o) / 32768f : bits == 8 ? (d[o] - 128) / 128f : kind == 3 ? BitConverter.ToSingle(d, o) : BitConverter.ToInt32(d, o) / 2147483648f;
                    }
                    r[i] = v / channels;
                }
                return (r, rate);
            }
            at = from + size + (size & 1);
        }
        throw Bad();
    }

    /// <summary>16 bit, one channel, written as it comes. Past 4 GB (a day and more) the header becomes RF64, which has room for it.</summary>
    public sealed class Writer : IDisposable
    {
        readonly FileStream _f;
        readonly int _rate;
        long _bytes;
        byte[] _buf = [];

        public Writer(string path, int rate)
        {
            _f = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 16);
            _rate = rate;
            _f.Write(new byte[80]);
        }

        public void Write(ReadOnlySpan<float> s)
        {
            if (_buf.Length < s.Length * 2) _buf = new byte[s.Length * 2];
            for (int i = 0; i < s.Length; i++) BitConverter.TryWriteBytes(_buf.AsSpan(i * 2), (short)Math.Clamp(MathF.Round(s[i] * 32767), -32768, 32767));
            _f.Write(_buf, 0, s.Length * 2);
            _bytes += s.Length * 2;
        }

        public void Finish()
        {
            _f.Position = 0;
            using var w = new BinaryWriter(_f, Encoding.ASCII, leaveOpen: true);
            bool big = _bytes + 72 > uint.MaxValue;
            w.Write(Encoding.ASCII.GetBytes(big ? "RF64" : "RIFF")); w.Write(big ? uint.MaxValue : (uint)(_bytes + 72)); w.Write(Encoding.ASCII.GetBytes("WAVE"));
            w.Write(Encoding.ASCII.GetBytes(big ? "ds64" : "JUNK")); w.Write(28);
            if (big) { w.Write(_bytes + 72); w.Write(_bytes); w.Write(_bytes / 2); w.Write(0); } else w.Write(new byte[28]);
            w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(_rate); w.Write(_rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(big ? uint.MaxValue : (uint)_bytes);
            _f.Flush();
        }

        public void Dispose() => _f.Dispose();
    }
}
