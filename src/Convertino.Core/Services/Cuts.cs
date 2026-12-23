using System.Diagnostics;
using System.Globalization;

namespace Convertino.Services;

/// <summary>
/// Trimming a video: keep one stretch, or drop one out of the middle. Exact re-encodes and cuts on the frame; fast copies the
/// stream, so it is instant and loses nothing, but can only start where the video has a key frame.
/// </summary>
public static class Cuts
{
    /// <summary>What the trim window edits, shared by both UIs.</summary>
    public sealed class Plan(double duration)
    {
        /// <summary>The shortest stretch the handles can make.</summary>
        public const double Min = 0.1;
        public double Duration { get; } = duration;
        public double From { get; private set; }
        public double To { get; private set; } = duration;
        /// <summary>Drop what is between the handles instead of keeping it.</summary>
        public bool Remove { get; set; }
        public bool Exact { get; set; } = true;

        public void SetFrom(double t) => From = Math.Clamp(t, 0, Math.Max(0, To - Min));
        public void SetTo(double t) => To = Math.Clamp(t, Math.Min(Duration, From + Min), Duration);
        public void Reset() { From = 0; To = Duration; }

        public double Result => Remove ? Duration - (To - From) : To - From;
        /// <summary>There is something to do, and something left after it.</summary>
        public bool Valid => (From > 0.001 || To < Duration - 0.001) && Result >= Min;
    }

    /// <summary>1:02.5, 1:00:02.5: for people, and <see cref="Parse"/> reads it back.</summary>
    public static string Clock(double t)
    {
        long tenths = (long)Math.Round(Math.Max(0, t) * 10);
        long s = tenths / 10;
        var head = s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
        return $"{head}.{tenths % 10}";
    }

    /// <summary>"90", "1:30", "1:02:03.5"; null when it isn't a time.</summary>
    public static double? Parse(string? text)
    {
        var parts = (text ?? "").Trim().Replace(',', '.').Split(':');
        if (parts.Length is 0 or > 3) return null;
        double t = 0;
        foreach (var p in parts)
        {
            if (!double.TryParse(p, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v)) return null;
            t = t * 60 + v;
        }
        return double.IsFinite(t) ? t : null;
    }

    public static PetalAction Petal(double from, double to, bool remove, bool exact) => new()
    {
        Id = "cutvideo", Label = L.T("Trim"), Icon = "cut", Verb = L.T("Trim the video"), Short = L.T("Trim"),
        Run = j => Run(j, from, to, remove, exact),
    };

    public static async Task Run(Job job, double from, double to, bool remove, bool exact)
    {
        var src = job.Inputs[0];
        var info = await MediaInfo.Read(src, job.Token);
        if (info.Video == null || info.Duration <= 0) throw new InvalidDataException(L.En("Couldn't read {0}", Path.GetFileName(src)));
        from = Math.Clamp(from, 0, info.Duration);
        to = Math.Clamp(to, 0, info.Duration);
        if (to - from < 0.04) throw new ArgumentException(L.En("The end has to come after the start"));
        List<(double From, double To)> keep = remove ? [(0, from), (to, info.Duration)] : [(from, to)];
        keep.RemoveAll(k => k.To - k.From < 0.04);
        if (keep.Count == 0) throw new ArgumentException(L.En("Nothing would be left of the video"));

        var ext = Kinds.Ext(src);
        if (exact && ext is not ("mp4" or "mov" or "mkv" or "m4v")) ext = "mp4";
        var dst = Paths.Beside(src, ext, "(trimmed)");
        try
        {
            if (exact) await Exact(src, dst, keep, info, job);
            else await Fast(src, dst, keep, info, job);
        }
        catch { Media.TryDelete(dst); throw; }
        job.Outputs.Add(dst);
        job.Summary = $"{Clock(info.Duration)} → {Clock(Media.Duration(dst))} · {Paths.HumanSize(Paths.SizeOf(dst))}";
    }

    internal static readonly string[] Encode = ["-c:v", "libx264", "-preset", "medium", "-crf", "18", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k"];
    internal static string[] FastStart(string dst) => Kinds.Ext(dst) is "mp4" or "mov" or "m4v" ? ["-movflags", "+faststart"] : [];
    internal static string S(double t) => t.ToString("0.######", CultureInfo.InvariantCulture);

    static Task Exact(string src, string dst, List<(double From, double To)> keep, MediaInfo info, Job job)
    {
        List<string> args = [];
        foreach (var (a, b) in keep) args.AddRange(["-ss", S(a), "-t", S(b - a), "-i", src]);
        string tone = Reframe.Tone(info.Video!);
        if (keep.Count == 1) args.AddRange(["-map", "0:v:0", "-map", "0:a?", .. tone.Length > 0 ? new[] { "-vf", tone.TrimEnd(',') } : []]);
        else
        {
            bool sound = info.Audio != null;
            args.AddRange(["-filter_complex", string.Concat(keep.Select((_, i) => tone.Length > 0 ? $"[{i}:v:0]{tone.TrimEnd(',')}[t{i}];" : "")) + string.Concat(keep.Select((_, i) => (tone.Length > 0 ? $"[t{i}]" : $"[{i}:v:0]") + (sound ? $"[{i}:a:0]" : ""))) + $"concat=n={keep.Count}:v=1:a={(sound ? 1 : 0)}[v]" + (sound ? "[a]" : ""), "-map", "[v]"]);
            if (sound) args.AddRange(["-map", "[a]"]);
        }
        return Media.Run([.. args, .. Encode, .. FastStart(dst), dst], keep.Sum(k => k.To - k.From), job.Report, job.Token);
    }

    static async Task Fast(string src, string dst, List<(double From, double To)> keep, MediaInfo info, Job job)
    {
        double total = keep.Sum(k => k.To - k.From), done = 0;
        var dir = Directory.CreateDirectory(Path.Combine(Paths.Temp, "cut-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var parts = new List<string>();
            foreach (var (from, to) in keep)
            {
                double a = from;
                // what comes after a removed piece starts at the next key frame: an earlier one would show some of it again
                if (a > 0 && keep.Count > 1)
                    a = await MediaInfo.KeyframeFrom(src, from, info.Start, job.Token) is { } k && k < to - 0.04 ? k
                        : throw new InvalidOperationException(L.En("There is no key frame after the cut. Use the exact mode"));
                bool only = keep.Count == 1; // pieces are MKV: MP4 ones come out of step by some 70 ms when glued
                var part = only ? dst : Path.Combine(dir, $"{parts.Count}.mkv");
                double before = done;
                await Media.Run(["-ss", S(a), "-t", S(to - a), "-i", src, "-map", "0:v:0", "-map", only ? "0:a?" : "0:a:0?", "-c", "copy",
                    "-avoid_negative_ts", "make_zero", .. only ? FastStart(dst) : [], part], to - a, p => job.Report((before + p * (to - from)) / total), job.Token);
                done += to - from;
                parts.Add(part);
            }
            if (parts.Count > 1) await Joiner.Glue(parts.Select(p => Path.GetFileName(p)).ToList(), dir, dst, total, null, job.Token, info.Video!.Codec);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    /// <summary>One frame as PNG, at most <paramref name="height"/> high; null when there's none at that time.</summary>
    public static async Task<byte[]?> Frame(string src, double at, int height, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(Media.Exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-v", "error", "-nostdin", "-ss", S(Math.Max(0, at)), "-i", src, "-frames:v", "1", "-an", "-sn",
            "-vf", $"scale=-2:'min({height},ih)'", "-c:v", "png", "-compression_level", "1", "-f", "image2pipe", "pipe:1" }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        var err = p.StandardError.ReadToEndAsync(CancellationToken.None);
        using var ms = new MemoryStream();
        await p.StandardOutput.BaseStream.CopyToAsync(ms, CancellationToken.None);
        await p.WaitForExitAsync(CancellationToken.None);
        await err;
        ct.ThrowIfCancellationRequested();
        return ms.Length > 0 ? ms.ToArray() : null;
    }

    /// <summary>The filmstrip: <paramref name="count"/> frames spread over the video, handed over as they come.</summary>
    public static Task Strip(string src, double duration, int count, int height, Action<int, byte[]> got, CancellationToken ct) =>
        Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, async (i, t) =>
        {
            if (await Frame(src, duration * (i + 0.5) / count, height, t) is { } png) got(i, png);
        });
}
