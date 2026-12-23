using Convertino.Services;

namespace Convertino;

/// <summary><c>convertino media …</c>: what the trim, speech and join windows do, for the command line.</summary>
static class MediaCli
{
    internal const string Usage = """
        usage: convertino media trim <video> --from <0:10> --to <1:30> [--remove] [--fast]
                   keeps that stretch (--remove: drops it); --fast copies without re-encoding, from the nearest key frame
               convertino media speech <files…> [--to txt,srt,vtt] [--model base|small|large] [--lang <code>]
               convertino media join <videos…>           in the order given
               … --out <subfolder|full path>
        """;

    public static async Task<int> Run(string[] a, TextWriter o)
    {
        var files = new List<string>();
        var opt = new Dictionary<string, string>();
        for (int i = 1; i < a.Length; i++)
        {
            if (a[i] is "--remove" or "--fast") opt[a[i]] = "";
            else if (a[i] is "--from" or "--to" or "--model" or "--lang" or "--out" && i + 1 < a.Length) opt[a[i]] = a[++i];
            else if (a[i].StartsWith("--")) { o.WriteLine(Usage); return 2; }
            else files.Add(a[i]);
        }
        string? place = null;
        if (opt.TryGetValue("--out", out var to) && (place = Output.Valid(to)) == null) { o.WriteLine(Usage); return 2; }
        if (a.Length < 2 || files.Count == 0) { o.WriteLine(Usage); return 2; }
        if (Cli.Files(files, o) is not { } inputs) return 2;
        PetalAction action;
        switch (a[0])
        {
            case "trim" when inputs.Count == 1:
                double? from = opt.TryGetValue("--from", out var f) ? Cuts.Parse(f) : 0, end = opt.TryGetValue("--to", out var t) ? Cuts.Parse(t) : double.MaxValue;
                if (from == null || end == null) { o.WriteLine(Usage); return 2; }
                action = Cuts.Petal(from.Value, end.Value, opt.ContainsKey("--remove"), !opt.ContainsKey("--fast"));
                break;
            case "speech":
                var formats = (opt.GetValueOrDefault("--to") ?? "txt").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var model = opt.GetValueOrDefault("--model") is { } m ? "whisper-" + m.Replace("whisper-", "") : null;
                if (formats.Length == 0 || formats.Any(x => !Speech.Formats.Contains(x)) || model != null && Models.Find(model) == null) { o.WriteLine(Usage); return 2; }
                action = Speech.Petal(formats, model, opt.GetValueOrDefault("--lang"));
                break;
            case "join":
                action = Joiner.Petal();
                break;
            default:
                o.WriteLine(Usage);
                return 2;
        }
        return await Cli.RunJob(action, inputs, o, place);
    }
}
