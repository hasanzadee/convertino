using System.IO;

namespace Convertino.Services;

/// <summary>
/// Steps of a recipe that carry a value of their own where a petal would open a window: "fit-7.5" (MB) and "translate-ru"
/// (always the translator on this computer: a recipe never sends text anywhere by itself).
/// </summary>
static class Steps
{
    const string To = "translate-";

    public static PetalAction? For(string id, IReadOnlyList<string> files)
    {
        if (FitSize.ById(id, files) is { } fit) return fit;
        if (Language(id) is not { } to || files.Count == 0 || !files.All(Fits)) return null;
        var t = Translate.Petal(new(to));
        return new() { Id = id, Label = t.Label, Icon = t.Icon, Verb = t.Verb, Short = t.Short, Run = t.Run };
    }

    // a recipe is checked with stand-ins, which aren't there to be looked into
    static bool Fits(string file) => Translatable.Handles(file) && Kinds.Ext(file) != "log" && !Directory.Exists(file);

    static string? Language(string id) => id.StartsWith(To, StringComparison.Ordinal) && id != "translate-to" && Languages.Find(id[To.Length..]) is { } c && c == id[To.Length..] ? c : null;

    /// <summary>Its name without files at hand.</summary>
    public static string? Label(string id) => For(id, ["sample.pdf"])?.Verb ?? (Language(id) is { } c ? L.T("Translate to {0}", Languages.Name(c)) : null);

    /// <summary>What it makes of a file of this type; null: can't be told ahead.</summary>
    public static string? Makes(string id, string type) => id.StartsWith("fit-", StringComparison.Ordinal)
        ? Kinds.Of("x." + type) switch { Kind.Pdf => "pdf", Kind.Video => "mp4", _ => null }
        : Language(id) != null && type != "pdf" ? type : null;
}
