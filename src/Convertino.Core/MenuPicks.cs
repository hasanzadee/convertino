namespace Convertino;

/// <summary>The few conversions worth a line in a file manager's right-click menu, per file type.</summary>
public static class MenuPicks
{
    /// <summary>
    /// For one type (".jpg"; null for folders): what this user picks most first, then the first ring in the user's own order.
    /// Only petals that run without a window and leave a file behind.
    /// </summary>
    public static List<PetalAction> For(string? ext, int count, Stats? stats = null)
    {
        stats ??= Stats.Load();
        // the type is judged by the name, so a file that isn't there will do
        var probe = Path.Combine(Paths.Temp, "probe", ext == null ? "folder" : "sample" + ext);
        if (ext == null) Directory.CreateDirectory(probe);
        var p = Catalog.For([probe]);
        var uses = stats.Days.Values.SelectMany(d => d.Actions).GroupBy(a => a.Key).ToDictionary(g => g.Key, g => g.Sum(a => a.Value));
        int Uses(PetalAction a) => uses.GetValueOrDefault(string.IsNullOrEmpty(a.Short) ? a.EnglishLabel : a.EnglishShort);
        static bool Fits(PetalAction a) => a is { Interactive: false, Quick: false } && a.Id is not "getoffice";
        var first = p.Convert.Concat(p.Recipes).Where(Fits).ToList();
        // a tool gets in once it has been used; the first ring is there from the start
        var used = first.Concat(p.Tools.Concat(p.More).Concat(p.MoreFormats).Where(Fits)).Where(a => Uses(a) > 0).OrderByDescending(Uses);
        return [.. used.Concat(first).DistinctBy(a => a.Id).Take(count)];
    }

    /// <summary>Run one of them on what was selected; false when it doesn't fit all of the files.</summary>
    public static PetalAction? Find(string id, IReadOnlyList<string> files) => Catalog.All(files).FirstOrDefault(a => a.Id == id && !a.Interactive);
}
