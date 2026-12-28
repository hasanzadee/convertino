using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Convertino.Services;

/// <summary>What the Read aloud window shows and remembers, the same for WPF and Avalonia: they only draw it.</summary>
public sealed class SpeakForm(IReadOnlyList<string> files) : IDisposable
{
    IReadOnlyList<SpeakChapter> _chapters = [];
    SpeakLeft _left = new();
    long _letters;
    bool _read;
    IDisposable? _playing;
    string? _wav;

    public string Language { get; private set; } = "en";
    public SpeakVoice? Voice { get; private set; }
    public double Speed { get; set; } = Math.Clamp(Settings.Current.Speak.Speed, .5, 2.5);
    public string Format { get; set; } = Speak.Available.Contains(Settings.Current.Speak.Format) ? Settings.Current.Speak.Format : Speak.Available[0];
    public bool Split { get; set; }
    /// <summary>There are chapters to make files of.</summary>
    public bool CanSplit => _chapters.Count > 1;
    public bool Ready => _read;

    public IReadOnlyList<(string Code, string Name)> Languages =>
        [.. SpeakVoices.Spoken().Append(Services.Languages.Base(Language)).Distinct().Select(c => (c, Services.Languages.Name(c)))
            // espeak-ng knows a hundred and more: those without a name are left to the command line, the likely ones come first
            .Where(x => x.Item2 != x.c || x.c == Services.Languages.Base(Language))
            .OrderByDescending(x => x.c == Services.Languages.Base(L.Code) || x.c == Services.Languages.Base(Language) || NeuralVoices.Languages.Contains(x.c)).ThenBy(x => x.Item2, StringComparer.CurrentCulture)];

    public IReadOnlyList<SpeakVoice> Voices => SpeakVoices.For(Language);

    /// <summary>"Isabella · GB", and what it costs to get.</summary>
    public string Label(SpeakVoice v)
    {
        var s = v.Name + (v.Region.Length > 0 && Voices.Select(x => x.Region).Distinct().Count() > 1 ? " · " + v.Region : "");
        return v.Model is { } m && !Models.Get(m).Installed ? $"{s} · ↓ {Paths.HumanSize(Models.Get(m).Size)}" : s;
    }

    /// <summary>Looks through the first file: its language, its chapters. A scan is read by OCR, which takes a while.</summary>
    public async Task Load(CancellationToken ct)
    {
        (_chapters, _left) = await Task.Run(() => SpeakText.Read(files[0], null, ct), ct);
        _letters = _chapters.Sum(c => c.Paragraphs.Sum(p => (long)p.Length));
        _read = true;
        Speech(Services.Languages.Base(Speak.Guess(_chapters)));
    }

    public void Speech(string language)
    {
        Language = language;
        try { Voice = SpeakVoices.Pick(null, language); } catch (NotSupportedException) { Voice = null; }
    }

    public void Use(SpeakVoice v) => Voice = v;

    public string Note
    {
        get
        {
            if (!_read) return L.T("Reading the text…");
            if (Voice == null) return L.Saved(SpeakVoices.Missing(Language)) + ".";
            var t = TimeSpan.FromSeconds(_letters / 14.5 / Speed);
            var long_ = t.TotalMinutes < 1 ? L.T("under a minute") : t.TotalHours < 1 ? L.N((int)Math.Round(t.TotalMinutes), "about {0} minute", "about {0} minutes") : L.T("about {0} h {1} min", (int)t.TotalHours, t.Minutes);
            var s = files.Count > 1 ? L.T("The first file: {0} to listen to.", long_) : _chapters.Count > 1 ? L.N(_chapters.Count, "{0} chapter, {1} to listen to.", "{0} chapters, {1} to listen to.", long_) : L.T("To listen to: {0}.", long_);
            if (Voice.Model is { } m && !Models.Get(m).Installed) s += " " + L.T("This voice is downloaded once ({0}), then works offline.", SpeakVoices.Offer(Voice));
            return _left.Any ? $"{s} {_left}." : s;
        }
    }

    /// <summary>Plays the beginning, or stops playing it. The seconds it lasts, 0 when it was stopped.</summary>
    public async Task<double> Listen(CancellationToken ct)
    {
        if (_playing != null) { Hush(); return 0; }
        if (!_read || Voice is not { } v) return 0;
        if (v.Model is { } m && !Models.Get(m).Installed) throw new InvalidOperationException(L.En("Not downloaded yet. Start once with this voice, then it can be tried here"));
        Hush();
        _wav = Path.Combine(Paths.Temp, "listen-" + Guid.NewGuid().ToString("N") + ".wav");
        var seconds = await Speak.Preview(_chapters, v, Speed, _wav, ct);
        if (ct.IsCancellationRequested) { Hush(); return 0; }
        _playing = SoundPlay.Start(_wav);
        return seconds;
    }

    public void Hush()
    {
        _playing?.Dispose();
        _playing = null;
        if (_wav != null) Media.TryDelete(_wav);
        _wav = null;
    }

    public PetalAction Choose()
    {
        if (!_read) throw new InvalidOperationException(L.En("Still reading the text, a moment"));
        if (Voice is not { } v) throw new NotSupportedException(SpeakVoices.Missing(Language));
        var p = Settings.Current.Speak;
        (p.Speed, p.Format, p.Voices[Services.Languages.Base(Language)]) = (Speed, Format, v.Id);
        Settings.Current.Save();
        return Speak.Petal(new(v.Id, Speed, Format, Language, Split && CanSplit, Agreed: v.Model ?? ""));
    }

    public void Dispose() => Hush();
}

/// <summary>Plays a sound file: through winmm on Windows, afplay on a Mac, on Linux with whatever of the usual players is there.</summary>
public static class SoundPlay
{
    [DllImport("winmm.dll", EntryPoint = "PlaySoundW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool PlaySound(string? name, nint module, uint flags);

    /// <summary>Set by tests: nothing is to be heard on a computer someone works at.</summary>
    static bool Mute => Environment.GetEnvironmentVariable("CONVERTINO_MUTE") == "1";

    static (string Exe, string[] Args)? Player => OperatingSystem.IsMacOS() ? ("/usr/bin/afplay", [])
        : Paths.Which("pw-play") is { } p ? (p, []) : Paths.Which("paplay") is { } a ? (a, []) : Paths.Which("aplay") is { } l ? (l, ["-q"]) : Paths.Which("ffplay") is { } f ? (f, ["-nodisp", "-autoexit", "-loglevel", "quiet"]) : null;

    public static bool Available => OperatingSystem.IsWindows() || Player != null;

    public static IDisposable Start(string wav)
    {
        if (Mute) return new Stop(() => { });
        if (OperatingSystem.IsWindows())
        {
            const uint Async = 1, NoDefault = 2, FileName = 0x20000;
            PlaySound(wav, 0, Async | NoDefault | FileName);
            return new Stop(() => PlaySound(null, 0, 0));
        }
        var (exe, args) = Player ?? throw new NotSupportedException(L.En("Nothing here to play sound with"));
        var run = Process.Start(new ProcessStartInfo(exe, [.. args, wav]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true })!;
        _ = run.StandardError.ReadToEndAsync(); _ = run.StandardOutput.ReadToEndAsync();
        return new Stop(() => { try { if (!run.HasExited) run.Kill(true); } catch (InvalidOperationException) { } run.Dispose(); });
    }

    sealed class Stop(Action stop) : IDisposable
    {
        Action? _stop = stop;
        public void Dispose() => Interlocked.Exchange(ref _stop, null)?.Invoke();
    }
}
