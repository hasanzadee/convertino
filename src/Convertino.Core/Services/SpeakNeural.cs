namespace Convertino.Services;

/// <summary>The better voices: optional downloads that run on ONNX Runtime.</summary>
public static class NeuralVoices
{
    public static readonly IReadOnlyList<SpeakVoice> All = [];
    public static IEnumerable<string> Languages => All.Where(v => Models.Offered(v.Model!)).Select(v => v.Language).Distinct();
    public static IEnumerable<SpeakVoice> For(string language) => All.Where(v => Services.Languages.Same(v.Language, language) && Models.Offered(v.Model!));
    public static ISpeaker Open(SpeakVoice voice, double speed) => throw new NotSupportedException();
}
