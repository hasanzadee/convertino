using System.Globalization;
using Convertino.Services;

namespace Convertino;

/// <summary>What the size, speech and join windows know and say, shared by the Windows and the Linux / Mac ones.</summary>
public static class MediaForms
{
    // ---------- size ----------

    /// <summary>"7.5" or "7,5", in megabytes; null when it isn't a size we can aim at.</summary>
    public static double? ParseMb(string? text) =>
        double.TryParse((text ?? "").Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var mb) && mb is >= FitSize.MinMb and <= FitSize.MaxMb ? mb : null;

    /// <summary>What to expect: nothing to do, the picture a video would get, or that it can't be done.</summary>
    public static string Expect(IReadOnlyList<string> files, MediaInfo? video, double? mb)
    {
        if (mb is not { } m) return L.T("Between {0} and {1}", FitSize.Label(FitSize.MinMb), FitSize.Label(FitSize.MaxMb));
        long limit = (long)(m * FitSize.MB);
        if (files.All(f => Paths.SizeOf(f) <= limit)) return L.T("Already under {0}", FitSize.Label(m));
        if (files.Count != 1 || video?.Video is not { } v) return L.T("Quality goes down only as far as it has to");
        return FitSize.PlanVideo(limit, video.Duration, v.Width, v.Height, v.Fps, video.Audio != null) is { } p
            ? L.T("The picture will be about {0}p", p.Short) + (p.Fps < v.Fps - 0.5 ? $" · {p.Fps:0} fps" : "")
            : L.T("Too small for a video this long");
    }

    public static string Now(IReadOnlyList<string> files) => L.T("Now: {0}", Paths.HumanSize(files.Sum(Paths.SizeOf)));

    // ---------- speech ----------

    /// <summary>"465 MB to download" or "installed".</summary>
    public static string ModelState(string id) => Models.Get(id) is var m && m.Installed ? L.T("installed") : L.T("{0} to download", Paths.HumanSize(m.Size));

    // ---------- join ----------

    public static string Describe(MediaInfo? i) => i?.Video is { } v ? $"{v.Width}×{v.Height} · {v.Fps:0.##} fps · {Cuts.Clock(i.Duration)}" : "…";

    public static string JoinPlan(IReadOnlyCollection<MediaInfo?> infos)
    {
        if (infos.Any(i => i?.Video == null)) return "…";
        var total = Cuts.Clock(infos.Sum(i => i!.Duration));
        var first = infos.First()!;
        return total + " · " + (infos.All(i => i!.Video!.Key == first.Video!.Key && i.Audio?.Key == first.Audio?.Key)
            ? L.T("All alike: joined as they are, no quality lost")
            : L.T("They differ: all are fitted into the largest one's picture and encoded again"));
    }
}
