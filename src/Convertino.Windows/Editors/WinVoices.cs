using Convertino.Services;
using Windows.Media.SpeechSynthesis;
using Windows.Storage.Streams;

namespace Convertino.Editors;

/// <summary>The voices of Windows itself (Settings › Time &amp; language › Speech).</summary>
sealed class WinVoices : ISystemVoices
{
    public static readonly WinVoices Instance = new();

    public IReadOnlyList<SpeakVoice> List() => [.. SpeechSynthesizer.AllVoices.Select(v => new SpeakVoice(v.DisplayName.Replace("Microsoft ", ""), v.DisplayName.Replace("Microsoft ", ""), v.Language))];

    public async Task<byte[]> Say(SpeakVoice voice, string text, double speed, CancellationToken ct)
    {
        using var synth = new SpeechSynthesizer { Voice = SpeechSynthesizer.AllVoices.First(v => v.DisplayName.EndsWith(voice.Id, StringComparison.Ordinal)) };
        synth.Options.SpeakingRate = Math.Clamp(speed, .5, 3);
        using var s = await synth.SynthesizeTextToStreamAsync(text).AsTask(ct);
        var d = new byte[s.Size];
        using var reader = new DataReader(s.GetInputStreamAt(0));
        await reader.LoadAsync((uint)d.Length).AsTask(ct);
        reader.ReadBytes(d);
        return d;
    }
}
