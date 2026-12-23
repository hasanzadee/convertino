using System.Globalization;
using System.Text;

namespace Convertino.Services;

/// <summary>
/// Several videos into one, in the given order. Alike ones (same codec settings, size, frame rate) are joined without touching the
/// picture; otherwise everything is brought to the largest one's size and the highest frame rate, with black bars, and encoded again.
/// </summary>
public static class Joiner
{
    /// <summary>ffmpeg keeps them all open at once.</summary>
    public const int Max = 60;

    public static PetalAction Petal() => new()
    {
        Id = "joinvideos", Label = L.T("Join"), Icon = "merge", Verb = L.T("Join the videos"), Short = L.T("Join"), Run = Run,
    };

    public static async Task Run(Job job)
    {
        var files = job.Inputs;
        if (files.Count < 2) throw new ArgumentException(L.En("Joining needs at least two videos"));
        if (files.Count > Max) throw new ArgumentException(L.En("At most {0} videos can be joined at once", Max));
        var infos = new List<MediaInfo>();
        foreach (var f in files)
        {
            var i = await MediaInfo.Read(f, job.Token);
            if (i.Video == null || i.Duration <= 0) throw new InvalidDataException(L.En("Couldn't read {0}", Path.GetFileName(f)));
            infos.Add(i);
        }
        double total = infos.Sum(i => i.Duration);
        bool same = infos.All(i => i.Video!.Key == infos[0].Video!.Key && i.Audio?.Key == infos[0].Audio?.Key);
        var ext = Kinds.Ext(files[0]) is "mkv" or "mov" or "webm" or "m4v" && files.All(f => Kinds.Ext(f) == Kinds.Ext(files[0])) ? Kinds.Ext(files[0]) : "mp4";

        if (same)
        {
            var dst = Paths.Beside(files[0], ext, "(joined)");
            try
            {
                await Glue(files, null, dst, total, job.Report, job.Token);
                // trust, but measure: a stream that can't be glued shows as a wrong length
                if (Math.Abs(Media.Duration(dst) - total) < 0.5 + total * 0.02) { Done(dst, L.T("no quality lost")); return; }
            }
            catch (OperationCanceledException) { Media.TryDelete(dst); throw; }
            catch (IOException ex) { Log.Info($"join: copying didn't work, encoding: {ex.Message}"); }
            Media.TryDelete(dst);
        }

        // one canvas for all: the largest picture's, at most 4K
        var big = infos.Select(i => i.Video!).MaxBy(v => (long)v.Width * v.Height)!;
        double k = Math.Min(1, 3840.0 / Math.Max(big.Width, big.Height));
        int w = Math.Max(2, (int)(big.Width * k) / 2 * 2), h = Math.Max(2, (int)(big.Height * k) / 2 * 2);
        var fps = Math.Clamp(infos.Max(i => i.Video!.Fps), 10, 60).ToString("0.###", CultureInfo.InvariantCulture);
        bool sound = infos.Any(i => i.Audio != null);
        List<string> args = [];
        foreach (var f in files) args.AddRange(["-i", f]);
        var g = new StringBuilder();
        for (int i = 0; i < files.Count; i++)
        {
            var len = Cuts.S(infos[i].Duration);
            g.Append($"[{i}:v:0]{Reframe.Clean(infos[i].Video!)},scale={w}:{h}:force_original_aspect_ratio=decrease:force_divisible_by=2,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={fps},format=yuv420p[v{i}];");
            if (!sound) continue;
            // sound that is missing or shorter than its picture is silence, so the next file's stays in step
            g.Append(infos[i].Audio != null
                ? $"[{i}:a:0]aresample=48000:async=1:first_pts=0,aformat=sample_fmts=fltp:channel_layouts=stereo,apad=whole_dur={len},atrim=0:{len}[a{i}];"
                : $"anullsrc=r=48000:cl=stereo,atrim=0:{len},aformat=sample_fmts=fltp[a{i}];");
        }
        for (int i = 0; i < files.Count; i++) g.Append($"[v{i}]").Append(sound ? $"[a{i}]" : "");
        g.Append($"concat=n={files.Count}:v=1:a={(sound ? 1 : 0)}[v]").Append(sound ? "[a]" : "");
        var made = Paths.Beside(files[0], ext == "webm" ? "mp4" : ext, "(joined)");
        try
        {
            string[] maps = sound ? ["-map", "[v]", "-map", "[a]"] : ["-map", "[v]"];
            await Media.Run([.. args, "-filter_complex", g.ToString(), .. maps, .. Cuts.Encode, .. Cuts.FastStart(made), made], total, job.Report, job.Token);
        }
        catch { Media.TryDelete(made); throw; }
        Done(made, $"{w}×{h}");

        void Done(string path, string note)
        {
            job.Outputs.Add(path);
            job.Summary = $"{L.N(files.Count, "{0} video", "{0} videos")} · {Cuts.Clock(Media.Duration(path))} · {Paths.HumanSize(Paths.SizeOf(path))} · {note}";
        }
    }

    /// <summary>Stream copy through ffmpeg's concat list. Names in <paramref name="files"/> may be relative to <paramref name="dir"/>.</summary>
    internal static async Task Glue(IReadOnlyList<string> files, string? dir, string dst, double seconds, Action<double>? report, CancellationToken ct, string codec = "")
    {
        // Apple's players only know HEVC under this name, and it doesn't survive a trip through MKV
        string[] tag = codec == "hevc" && Kinds.Ext(dst) is ("mp4" or "mov" or "m4v") ? ["-tag:v", "hvc1"] : [];
        var list = Path.Combine(dir ?? Paths.Temp, "list-" + Guid.NewGuid().ToString("N")[..8] + ".txt");
        // in the list a quote closes, \' is a quote, and it opens again; a line break can't be written at all
        if (files.Any(f => f.AsSpan().ContainsAny('\n', '\r'))) throw new IOException("line break in a file name");
        await File.WriteAllLinesAsync(list, files.Select(f => $"file '{f.Replace("'", @"'\''")}'"), new UTF8Encoding(false), ct);
        try { await Media.Run(["-f", "concat", "-safe", "0", "-i", list, "-map", "0:v:0", "-map", "0:a:0?", "-c", "copy", .. tag, .. Cuts.FastStart(dst), dst], seconds, report, ct); }
        finally { Media.TryDelete(list); }
    }
}
