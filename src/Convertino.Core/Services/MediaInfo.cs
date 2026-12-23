using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Convertino.Services;

/// <summary>What ffprobe says about a file: the parts trimming, joining and size targets need.</summary>
public sealed record MediaInfo(double Duration, double Start, VideoTrack? Video, AudioTrack? Audio)
{
    /// <summary>Width and Height as shown, i.e. after the phone's rotation flag; Key: everything a loss-free join needs to be equal.</summary>
    static readonly string[] Query =
    [
        "-v", "error", "-show_data_hash", "sha256", "-show_format", "-show_streams", "-of", "json",
    ];

    public static async Task<MediaInfo> Read(string path, CancellationToken ct = default)
    {
        var json = await Probe([.. Query, path], ct);
        using var doc = JsonDocument.Parse(json.Length == 0 ? "{}" : json);
        VideoTrack? video = null;
        AudioTrack? audio = null;
        double duration = 0, start = 0, longest = 0;
        if (doc.RootElement.TryGetProperty("format", out var f)) { duration = Num(f, "duration"); start = Num(f, "start_time"); }
        if (doc.RootElement.TryGetProperty("streams", out var streams))
            foreach (var s in streams.EnumerateArray())
            {
                var type = Str(s, "codec_type");
                if (type is "video" or "audio") longest = Math.Max(longest, Num(s, "duration"));
                if (type == "video" && video == null && !(s.TryGetProperty("disposition", out var d) && Num(d, "attached_pic") > 0))
                {
                    int w = (int)Num(s, "width"), h = (int)Num(s, "height");
                    double sar = Ratio(Str(s, "sample_aspect_ratio").Replace(':', '/'));
                    if (sar is > 0.05 and < 20) w = Math.Max(1, (int)Math.Round(w * sar));
                    int turn = 0;
                    if (s.TryGetProperty("side_data_list", out var side))
                        foreach (var x in side.EnumerateArray()) if (x.TryGetProperty("rotation", out _)) turn = (int)Num(x, "rotation");
                    if (Math.Abs(turn) % 180 == 90) (w, h) = (h, w);
                    double fps = Ratio(Str(s, "avg_frame_rate"));
                    if (fps is <= 0 or > 1000) fps = Ratio(Str(s, "r_frame_rate"));
                    video = new(w, h, fps is > 0 and <= 1000 ? fps : 30, Str(s, "codec_name"),
                        string.Join('|', Str(s, "codec_name"), Str(s, "profile"), Str(s, "width"), Str(s, "height"), Str(s, "pix_fmt"), Str(s, "sample_aspect_ratio"), turn, Str(s, "time_base"), Math.Round(fps, 2).ToString(CultureInfo.InvariantCulture), Str(s, "extradata_hash")))
                    {
                        Hdr = (Str(s, "color_transfer") is "smpte2084" or "arib-std-b67") && Str(s, "color_primaries") == "bt2020" && (Str(s, "color_space") is "bt2020nc" or "bt2020c"),
                    };
                }
                if (type == "audio" && audio == null)
                    audio = new(Str(s, "codec_name"), (int)Num(s, "sample_rate"), Math.Max(1, (int)Num(s, "channels")),
                        string.Join('|', Str(s, "codec_name"), Str(s, "profile"), Str(s, "sample_rate"), Str(s, "channels"), Str(s, "extradata_hash")));
            }
        return new(duration > 0 ? duration : longest, start, video, audio);
    }

    /// <summary>When the picture can start without re-encoding, from <paramref name="from"/> on: the first key frame there, or null.</summary>
    public static async Task<double?> KeyframeFrom(string path, double from, double start, CancellationToken ct)
    {
        foreach (var span in new[] { "%+30", "%" })
        {
            var text = await Probe(["-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts_time,flags", "-of", "csv=p=0",
                "-read_intervals", (from + start).ToString("0.######", CultureInfo.InvariantCulture) + span, path], ct);
            foreach (var line in text.Split('\n'))
            {
                var p = line.Trim().Split(',');
                if (p.Length >= 2 && p[1].StartsWith('K') && double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var t) && t - start >= from - 0.001) return t - start;
            }
        }
        return null;
    }

    static async Task<string> Probe(IEnumerable<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(Media.FFprobe ?? throw new InvalidOperationException(L.En("ffprobe not found (it comes with ffmpeg)")))
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        var err = p.StandardError.ReadToEndAsync(CancellationToken.None);
        var text = await p.StandardOutput.ReadToEndAsync(CancellationToken.None);
        await p.WaitForExitAsync(CancellationToken.None);
        await err;
        ct.ThrowIfCancellationRequested();
        return text;
    }

    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ToString() : "";
    static double Num(JsonElement e, string name) => double.TryParse(Str(e, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : 0;

    static double Ratio(string s)
    {
        var p = s.Split('/');
        return p.Length == 2 && double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var a) && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var b) && b > 0 ? a / b : 0;
    }
}

/// <param name="Key">Equal for two tracks that can follow each other in one file without re-encoding.</param>
public sealed record VideoTrack(int Width, int Height, double Fps, string Codec, string Key)
{
    /// <summary>Colours for bright screens (PQ or HLG, what iPhones record): in ordinary 8-bit video they'd look washed out.</summary>
    public bool Hdr { get; init; }
}
public sealed record AudioTrack(string Codec, int Rate, int Channels, string Key);
