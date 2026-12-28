using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <summary>What changes a video's picture as a whole: vertical 9:16 for Reels and TikTok, and subtitles burned in.</summary>
public static class Reframe
{
    /// <summary>Old camcorder and DVD video has pixels that aren't square: made square before anything is measured against the frame.</summary>
    internal const string Square = "scale='trunc(iw*if(sar,sar,1)/2)*2':ih,setsar=1";

    /// <summary>HDR → ordinary colours, for filters that end in 8-bit video; empty when it isn't HDR (or ffmpeg can't).</summary>
    internal static string Tone(VideoTrack v) => v.Hdr && HasFilter("zscale") && HasFilter("tonemap")
        ? "zscale=t=linear:npl=203,format=gbrpf32le,zscale=p=bt709,tonemap=mobius:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p," : "";

    /// <summary>Ordinary colours, square pixels.</summary>
    internal static string Clean(VideoTrack v) => Tone(v) + Square;

    /// <summary>1080×1920: the middle of the picture fills the screen, or all of it sits on a blurred copy of itself.</summary>
    public static async Task Vertical(Job job, bool blur)
    {
        // the backdrop is blurred small and blown up: the same look for a fraction of the work
        string Filter(VideoTrack t, H264 h) => blur
            ? $"[0:v:0]{Clean(t)},split[a][b];[a]scale=270:480:force_original_aspect_ratio=increase,crop=270:480,gblur=sigma=10,eq=brightness=-0.06,scale=1080:1920:flags=bicubic[bg];"
              + $"[b]scale=1080:1920:force_original_aspect_ratio=decrease:force_divisible_by=2[fg];[bg][fg]overlay=(W-w)/2:(H-h)/2,setsar=1{h.Tail}[v]"
            : $"[0:v:0]{Clean(t)},scale=1080:1920:force_original_aspect_ratio=increase,crop=1080:1920,setsar=1{h.Tail}[v]";
        int n = job.Inputs.Count;
        for (int i = 0; i < n; i++)
        {
            int k = i;
            var src = job.Inputs[i];
            var info = await Read(src, job.Token);
            var dst = Paths.Beside(src, "mp4", "(9x16)");
            try
            {
                await HardwareVideo.Make(dst, info.Duration, (h, report, ct) => Media.Run([.. Words(h.Before), "-i", src, "-filter_complex", Filter(info.Video!, h), "-map", "[v]", "-map", "0:a:0?", .. Words(h.Args), "-r", Math.Min(60, info.Video!.Fps).ToString("0.###", CultureInfo.InvariantCulture),
                    "-c:a", "aac", "-b:a", "160k", "-movflags", "+faststart", dst], info.Duration, report, ct), p => job.Report(k, n, p), job.Token);
            }
            catch { Media.TryDelete(dst); throw; }
            job.Outputs.Add(dst);
        }
        job.Summary = $"1080×1920 · {Paths.HumanSize(job.Outputs.Sum(Paths.SizeOf))}";
    }

    static string[] Words(string args) => args.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    static async Task<MediaInfo> Read(string src, CancellationToken ct)
    {
        var info = await MediaInfo.Read(src, ct);
        return info.Video != null ? info : throw new InvalidDataException(L.En("Couldn't read {0}", Path.GetFileName(src)));
    }

    // ---------- subtitles into the picture ----------

    static readonly string[] SubExts = ["ass", "ssa", "srt", "vtt"];

    /// <summary>Some builds of ffmpeg come without libass (Homebrew's plain one).</summary>
    static bool HasFilter(string name) => Regex.IsMatch(Filters.Value, @"^\s*\S+\s+" + name + @"\s", RegexOptions.Multiline);

    static readonly Lazy<string> Filters = new(() =>
    {
        try
        {
            var psi = new ProcessStartInfo(Media.Exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("-hide_banner");
            psi.ArgumentList.Add("-filters");
            using var p = Process.Start(psi)!;
            p.BeginErrorReadLine();
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return text;
        }
        catch { return ""; }
    });

    /// <summary>
    /// The video and the subtitles to burn into it: dropped together, or a video alone with a same-named file beside it
    /// (movie.srt, movie.en.srt). Null when there are none, or ffmpeg can't draw them.
    /// </summary>
    public static (string Video, string Subs)? BurnPair(IReadOnlyList<string> files)
    {
        string? video = null, subs = null;
        if (files.Count == 2)
        {
            video = files.FirstOrDefault(f => Kinds.Of(f) == Kind.Video);
            subs = files.FirstOrDefault(f => SubExts.Contains(Kinds.Ext(f)));
        }
        else if (files.Count == 1 && Kinds.Of(files[0]) == Kind.Video)
        {
            video = files[0];
            try
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(video))!;
                var stem = Path.GetFileNameWithoutExtension(video);
                bool Tagged(string f) => Path.GetFileNameWithoutExtension(f) is var name && name.StartsWith(stem + ".", StringComparison.OrdinalIgnoreCase)
                    && name[(stem.Length + 1)..] is { Length: >= 2 and <= 7 } tag && tag.All(c => char.IsAsciiLetter(c) || c == '-');
                subs = SubExts.Select(e => Path.Combine(dir, $"{stem}.{e}")).FirstOrDefault(File.Exists)
                    ?? SubExts.SelectMany(e => Directory.EnumerateFiles(dir, "*." + e)).FirstOrDefault(Tagged);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return video != null && subs != null && Media.Available && Media.FFprobe != null && HasFilter("ass") ? (video, subs) : null;
    }

    public static async Task Burn(Job job, string video, string subs)
    {
        if (Paths.SizeOf(subs) > 50_000_000) throw new InvalidDataException(L.En("No subtitles found in {0}", Path.GetFileName(subs)));
        var info = await Read(video, job.Token);
        var ext = Kinds.Ext(subs);
        var text = TextFiles.Decode(await File.ReadAllBytesAsync(subs, job.Token));
        var cues = Subtitles.Parse(text, ext);
        if (cues.Count == 0) throw new InvalidDataException(L.En("No subtitles found in {0}", Path.GetFileName(subs)));
        // ASS brings its own look; for the others ours, sized for this picture
        if (ext is not ("ass" or "ssa")) text = Styled(Subtitles.Write(cues, "ass"), info.Video!);

        // A filter's file name goes through two layers of escaping, where C:\ and quotes go wrong. So it never carries a real
        // path: the subtitles are copied to a folder of their own, and ffmpeg runs in there.
        var dir = Directory.CreateDirectory(Path.Combine(Paths.Temp, "subs-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        var dst = Paths.Beside(video, "mp4", "(subtitled)");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "subs.ass"), text, new UTF8Encoding(false), job.Token);
            await HardwareVideo.Make(dst, info.Duration, (h, report, ct) => Media.Run([.. Words(h.Before), "-i", Path.GetFullPath(video), "-map", "0:v:0", "-map", "0:a:0?", "-vf", Tone(info.Video!) + "ass=subs.ass" + h.Tail, .. Words(h.Args), "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", dst],
                info.Duration, report, ct, dir), job.Report, job.Token);
        }
        catch { Media.TryDelete(dst); throw; }
        finally { try { Directory.Delete(dir, true); } catch { } }
        job.Outputs.Add(dst);
        job.Summary = L.N(cues.Count, "{0} cue", "{0} cues") + " · " + Paths.HumanSize(Paths.SizeOf(dst));
    }

    /// <summary>The converter's header is made for 384×288; here the script has the video's own size and letters that suit it, wide or tall.</summary>
    static string Styled(string ass, VideoTrack v)
    {
        double size = Math.Max(12, Math.Min(v.Height * 0.07, v.Width * 0.06));
        string N(double d) => d.ToString("0.#", CultureInfo.InvariantCulture);
        ass = ass.Replace("PlayResX: 384", $"PlayResX: {v.Width}").Replace("PlayResY: 288", $"PlayResY: {v.Height}");
        return Regex.Replace(ass, @"^Style: Default,[^\r\n]*", $"Style: Default,Arial,{N(size)},&H00FFFFFF,&H00FFFFFF,&H00000000,&H80000000,0,0,0,0,100,100,0,0,1,{N(size / 14)},{N(size / 28)},2,{v.Width / 20},{v.Width / 20},{v.Height / 20},1", RegexOptions.Multiline);
    }
}
