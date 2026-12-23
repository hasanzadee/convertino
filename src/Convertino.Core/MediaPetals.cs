using Convertino.Services;

namespace Convertino;

/// <summary>The petals for sizes, trimming, joining, speech and sound; <see cref="Catalog"/> places them on its rings.</summary>
static class MediaPetals
{
    static bool Ready => Media.Available && Media.FFprobe != null;

    static PetalAction? Window(string id, string label, string icon, string verb) =>
        Platform.Current.Editor(id) is { } run ? Catalog.Tool(id, label, icon, verb, run, interactive: true) : null;

    static PetalAction Ai(string model, string id, string label, string icon, string verb, Func<Job, Task> run) =>
        Catalog.Tool(id, label, icon, verb, async j => { await Models.Require(j, model); await run(j); });

    /// <summary>"10 MB" … "100 MB" and a size of your own.</summary>
    public static IEnumerable<PetalAction> Sizes()
    {
        foreach (var (mb, hint) in FitSize.Presets) yield return FitSize.Petal(mb, hint);
        if (Window("fit", "Size", "fit", "Fit into a size of your choice") is { } own) yield return own;
    }

    /// <summary>For the Tools ring of videos, after Compress.</summary>
    public static IEnumerable<PetalAction> VideoTools(IReadOnlyList<string> files)
    {
        if (!Ready) yield break;
        if (files.Count == 1 && Window("cutvideo", "Trim", "cut", "Trim the video") is { } trim) yield return trim;
        if (files.Count > 1) yield return Window("joinvideos", "Join", "merge", "Join the videos") ?? Joiner.Petal();
        if (Burn(files) is { } burn) yield return burn;
        if (SpeechWindow is { } speech) yield return speech;
        yield return DenoiseA;
    }

    /// <summary>For the More ring of videos.</summary>
    public static IEnumerable<PetalAction> VideoMore()
    {
        if (!Ready) yield break;
        foreach (var p in Sizes()) yield return p;
        yield return Catalog.Tool("reels", "Reels", "reels", "Vertical 9:16, the middle of the picture", j => Reframe.Vertical(j, blur: false));
        yield return Catalog.Tool("reelsblur", "Reels blur", "reelsblur", "Vertical 9:16 on a blurred background", j => Reframe.Vertical(j, blur: true));
        foreach (var p in Sound()) yield return p;
    }

    /// <summary>For the Tools ring of sound files.</summary>
    public static IEnumerable<PetalAction> AudioTools()
    {
        if (!Ready) yield break;
        if (SpeechWindow is { } speech) yield return speech;
        yield return DenoiseA;
        foreach (var p in Sound()) yield return p;
    }

    static PetalAction DenoiseA => Catalog.Tool("denoise", "Denoise", "denoise", "Remove background noise", Voice.Denoise);

    static IEnumerable<PetalAction> Sound()
    {
        if (Models.Offered("voice")) yield return Ai("voice", "cleanvoice", "Clean voice", "voice", "Clean the voice with AI", Voice.Clean);
        if (Models.Offered("vocals")) yield return Ai("vocals", "vocals", "Vocals", "vocals", "Split into vocals and music", Vocals.Run);
    }

    static PetalAction? SpeechWindow => Speech.Offered ? Window("speech", "Speech", "speech", "Write down the speech") : null;

    /// <summary>TXT, SRT and VTT from speech, one tap each with the best model that's here.</summary>
    public static IEnumerable<PetalAction> Transcripts() => Ready && Speech.Offered ? Speech.Formats.Select(f => Speech.Petal([f])) : [];

    /// <summary>A video with its subtitles, dropped together or lying side by side.</summary>
    public static PetalAction? Burn(IReadOnlyList<string> files) => Reframe.BurnPair(files) is not { } pair ? null
        : Catalog.Tool("burnsubs", "Burn in", "subtitles", "Put the subtitles into the picture", j => Reframe.Burn(j, Kinds.Of(j.Inputs[0]) == Kind.Video ? j.Inputs[0] : j.Inputs[^1], j.Inputs.Count == 2 ? j.Inputs.First(f => Kinds.Of(f) == Kind.Subtitles) : pair.Subs));
}
