using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <summary>How ffmpeg makes H.264.</summary>
/// <param name="Args">The encoder and its quality, no spaces inside an argument.</param>
/// <param name="Before">Goes before the first input.</param>
/// <param name="Filter">Goes last in the picture's filters.</param>
public sealed record H264(string Name, string Args, string Before = "", string Filter = "")
{
    /// <summary>The processor (x264): always there, and the smallest files.</summary>
    public static readonly H264 Cpu = new("libx264", "-c:v libx264 -preset medium -crf 20 -pix_fmt yuv420p");
    /// <summary>-vf with these filters and what the encoder needs after them; "" when there are none.</summary>
    public string Vf(string filters = "") => string.Join(",", new[] { filters, Filter }.Where(f => f.Length > 0)) is { Length: > 0 } all ? $"-vf \"{all}\"" : "";
    /// <summary>The end of a filter chain: a comma and the filter, or nothing.</summary>
    public string Tail => Filter.Length > 0 ? "," + Filter : "";
}

/// <summary>
/// The graphics chip's own H.264 encoder (NVENC, Quick Sync, AMF, VideoToolbox, VAAPI): several times faster on 4K and a little
/// on small video, with the processor mostly free, for files a tenth to a third bigger. So it makes video where the size isn't
/// the point (MP4, MOV, 720p, vertical, burned-in subtitles) and never where it is ("Compress", "Fit into …") or where every
/// frame counts (the exact cut).
/// ffmpeg lists encoders the machine has no chip or driver for: one counts only after it made a tiny video that looks right.
/// </summary>
public static class HardwareVideo
{
    static readonly H264 Nvenc = new("h264_nvenc", "-c:v h264_nvenc -preset p5 -rc vbr -cq 21 -b:v 0 -pix_fmt yuv420p");
    static readonly H264 QuickSync = new("h264_qsv", "-c:v h264_qsv -preset medium -global_quality 21 -pix_fmt nv12");
    static readonly H264 Amf = new("h264_amf", "-c:v h264_amf -quality quality -rc cqp -qp_i 20 -qp_p 22 -pix_fmt yuv420p");
    // quality by number works on Apple's own chips; an Intel Mac fails the test and stays with x264
    static readonly H264 VideoToolbox = new("h264_videotoolbox", "-c:v h264_videotoolbox -q:v 65 -pix_fmt yuv420p");
    static H264 Vaapi(string device) => new("h264_vaapi", "-c:v h264_vaapi -rc_mode CQP -qp 21", $"-vaapi_device {device}", "format=nv12,hwupload");

    static IEnumerable<H264> Candidates() =>
        OperatingSystem.IsWindows() ? [Nvenc, QuickSync, Amf]
        : OperatingSystem.IsMacOS() ? [VideoToolbox]
        : [Nvenc, .. Directory.Exists("/dev/dri") ? Directory.EnumerateFiles("/dev/dri", "renderD*").Order(StringComparer.Ordinal).Select(Vaapi) : []];

    // ---------- which one works here ----------

    /// <summary>The answer on disk: for this ffmpeg (its place, size and date), asked again every month, as drivers come and go.</summary>
    sealed class Answer
    {
        public string Ffmpeg { get; set; } = "";
        public DateTime Asked { get; set; }
        /// <summary>"" when there is none.</summary>
        public string Encoder { get; set; } = "";
        public string Before { get; set; } = "";
    }

    static string File_ => Path.Combine(Paths.AppData, "video-encoder.json");
    static readonly SemaphoreSlim Gate = new(1, 1);
    static (string Ffmpeg, H264? Encoder)? _found;
    static int _failures;

    static string Stamp(string exe) { var f = new FileInfo(exe); return $"{exe}|{f.Length}|{f.LastWriteTimeUtc.Ticks}"; }

    /// <summary>The encoder to use, or null for the processor's. The first call for an ffmpeg takes a few seconds, later ones nothing.</summary>
    public static async Task<H264?> Find(CancellationToken ct)
    {
        // tests: 0 is off, a name skips the look at whether it works
        var env = Environment.GetEnvironmentVariable("CONVERTINO_HWVIDEO");
        if (env == "0" || env == null && !Settings.Current.HardwareVideo || Media.FFmpeg is not { } exe) return null;
        if (env is { Length: > 1 }) return Candidates().Append(Nvenc).FirstOrDefault(c => c.Name == env);
        await Gate.WaitAsync(ct);
        try
        {
            var stamp = Stamp(exe);
            if (_found is { } f && f.Ffmpeg == stamp) return f.Encoder;
            if (Read() is { } a && a.Ffmpeg == stamp && a.Asked > DateTime.UtcNow.AddDays(-30) && a.Asked < DateTime.UtcNow.AddDays(1)
                && (a.Encoder.Length == 0 ? null : Candidates().FirstOrDefault(c => c.Name == a.Encoder && c.Before == a.Before)) is var known && (known != null || a.Encoder.Length == 0))
            {
                _found = (stamp, known);
                return known;
            }
            H264? best = null;
            var has = (await Say(exe, "-hide_banner -encoders", ct)).Said;
            foreach (var c in Candidates())
                if (Regex.IsMatch(has, $@"\s{c.Name}\s") && await Works(exe, c, ct)) { best = c; break; }
            Log.Info($"video encoder: {best?.Name ?? "none on the graphics chip, libx264"}");
            _found = (stamp, best);
            Write(new() { Ffmpeg = stamp, Asked = DateTime.UtcNow, Encoder = best?.Name ?? "", Before = best?.Before ?? "" });
            return best;
        }
        finally { Gate.Release(); }
    }

    static Answer? Read()
    {
        try { return File.Exists(File_) ? JsonSerializer.Deserialize<Answer>(File.ReadAllText(File_)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    static void Write(Answer a)
    {
        try { File.WriteAllText(File_, JsonSerializer.Serialize(a)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("video encoder", ex); }
    }

    /// <summary>Half a second of a moving test picture, and back: some drivers "succeed" with a green or empty video.</summary>
    static async Task<bool> Works(string exe, H264 c, CancellationToken ct)
    {
        Directory.CreateDirectory(Paths.Temp);
        var file = Path.Combine(Paths.Temp, "encoder-" + Guid.NewGuid().ToString("N")[..8] + ".mp4");
        const string Picture = "-f lavfi -i testsrc2=s=640x360:r=30:d=0.5";
        try
        {
            if ((await Say(exe, $"-v error -nostdin -y {c.Before} {Picture} {c.Vf()} {c.Args} \"{file}\"", ct)).Code != 0) return false;
            var (code, said) = await Say(exe, $"-hide_banner -nostdin -i \"{file}\" {Picture} -lavfi \"[0:v]format=yuv420p[a];[1:v]format=yuv420p[b];[a][b]ssim\" -f null -", ct);
            return code == 0 && Regex.Match(said, @"All:([\d.]+)") is { Success: true } m && double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) > .9;
        }
        finally { Media.TryDelete(file); }
    }

    static async Task<(int Code, string Said)> Say(string exe, string args, CancellationToken ct)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true })!;
        // a driver that hangs is one that doesn't work
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(15_000);
        using (limit.Token.Register(() => { try { p.Kill(true); } catch { } }))
        {
            var err = p.StandardError.ReadToEndAsync(CancellationToken.None);
            var text = await p.StandardOutput.ReadToEndAsync(CancellationToken.None) + await err;
            await p.WaitForExitAsync(CancellationToken.None);
            ct.ThrowIfCancellationRequested();
            return (limit.IsCancellationRequested ? -1 : p.ExitCode, text);
        }
    }

    // ---------- making a video ----------

    static readonly int Patience = int.TryParse(Environment.GetEnvironmentVariable("CONVERTINO_HWVIDEO_PATIENCE"), out var s) ? s : 120;

    /// <summary>
    /// Make <paramref name="dst"/> with the graphics chip, and when that goes wrong at any point (the driver, the chip's limits, a
    /// video that came out short, two minutes without a new frame), from the start with the processor. <paramref name="seconds"/>: how long
    /// it should come out; 0 is unknown.
    /// </summary>
    internal static async Task Make(string dst, double seconds, Func<H264, Action<double>, CancellationToken, Task> run, Action<double> report, CancellationToken ct)
    {
        if (await Find(ct) is { } chip)
        {
            using var stuck = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var done = new CancellationTokenSource();
            long frame = -1;
            int still = 0;
            // a driver can hang without an error. Seconds are counted here, not read off a clock: a computer that slept isn't stuck
            async Task Watch()
            {
                while (!done.IsCancellationRequested)
                {
                    await Task.Delay(1000, done.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    // after the last frame the index is moved to the front, a copy of the whole file without a word: 20 MB a second at least
                    if (Interlocked.Increment(ref still) > Patience + Paths.SizeOf(dst) / 20_000_000) { stuck.Cancel(); return; }
                }
            }
            var watch = Watch();
            try
            {
                // where in the video ffmpeg is, not what part of it: nobody may know how long it is
                Media.At = us => { if (us > frame) { frame = us; Interlocked.Exchange(ref still, 0); } };
                try { await run(chip, report, stuck.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("the encoder hangs"); }
                finally { Media.At = null; done.Cancel(); await watch; }
                if (Paths.SizeOf(dst) > 0 && (seconds <= 0 || Media.FFprobe == null || Media.Duration(dst) >= seconds * .95 - .5)) { _failures = 0; return; }
                throw new IOException("the video came out short");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Log.Error($"{chip.Name}: again with libx264", ex);
                Media.TryDelete(dst);
                // one odd video, or an encoder that stopped working? After three in a row it's looked at anew
                if (Interlocked.Increment(ref _failures) >= 3) { _failures = 0; _found = null; Media.TryDelete(File_); }
            }
        }
        await run(H264.Cpu, report, ct);
    }
}
