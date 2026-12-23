using System.Globalization;
using System.Text;

namespace Convertino;

/// <summary>
/// Typing while the flower is open: letters narrow the petals of all rings down by name. A key arrives as two characters,
/// the Latin letter on it and the one the user's layout types, and either may match: "p" on a Russian keyboard finds PDF,
/// and "з" finds "Звук". Names count in the UI language and in English, whatever the accents.
/// </summary>
public static class PetalSearch
{
    public const int MaxLength = 24;

    /// <summary>Lower case, no accents, letters and digits only: "Çıkar" → "cikar".</summary>
    public static string Fold(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) is UnicodeCategory.NonSpacingMark) continue;
            var c = char.ToLowerInvariant(ch);
            if (c == 'ß') { sb.Append("ss"); continue; }
            c = c switch { 'ı' => 'i', 'ə' => 'e', 'ł' => 'l', 'ø' => 'o', 'đ' => 'd', _ => c };
            if (char.IsLetterOrDigit(c)) sb.Append(c);
        }
        return sb.ToString();
    }

    static IEnumerable<string> Words(string? s) => (s ?? "").Split([' ', '-', '/', '.', ',', '(', ')', '→', '+', '&'], StringSplitOptions.RemoveEmptyEntries).Select(Fold);

    static readonly Dictionary<string, string[]> Also = new()
    {
        ["to-jpg"] = ["jpeg", "photo"], ["to-docx"] = ["word"], ["to-xlsx"] = ["excel"], ["to-pptx"] = ["powerpoint"], ["to-tiff"] = ["tif"], ["to-md"] = ["markdown"], ["to-txt"] = ["text"], ["to-mp3"] = ["audio"],
    };

    /// <summary>How well a petal fits what was typed (already folded): 0 best, −1 not at all.</summary>
    public static int Rank(PetalAction a, string q)
    {
        if (q.Length == 0) return 0;
        bool format = a.Id.StartsWith("to-", StringComparison.Ordinal);
        string label = Fold(a.Label), english = Fold(a.EnglishLabel), id = Fold(format ? a.Id[3..] : a.Id);
        if (label.StartsWith(q) || english.StartsWith(q) || format && id.StartsWith(q)) return 0;
        if (Words(a.Label).Concat(Words(a.EnglishLabel)).Any(w => w.StartsWith(q)) || Also.GetValueOrDefault(a.Id)?.Any(w => w.StartsWith(q)) == true || id.StartsWith(q)) return 1;
        // "Convert to …" starts the same for every format: only a tool's sentence says something about it
        if (!format && (Words(a.Verb).Concat(Words(a.EnglishVerb)).Any(w => w.StartsWith(q)) || Fold(a.Verb).StartsWith(q) || Fold(a.EnglishVerb).StartsWith(q))) return 2;
        if (q.Length > 1 && (label.Contains(q) || english.Contains(q)) || Words(a.Hint).Any(w => w.StartsWith(q))) return 3;
        return -1;
    }

    /// <summary>The petals that fit either spelling, best first, each once.</summary>
    public static List<PetalAction> Find(IEnumerable<PetalAction> petals, string latin, string local)
    {
        string a = Fold(latin), b = Fold(local);
        return [.. petals.DistinctBy(p => p.Id)
            .Select(p => (Petal: p, Rank: new[] { a, b }.Where(q => q.Length > 0).Select(q => Rank(p, q)).Where(r => r >= 0).DefaultIfEmpty(-1).Min()))
            .Where(x => x.Rank >= 0).OrderBy(x => x.Rank).Select(x => x.Petal)];
    }

    const string Qwerty = "qwertyuiop[]asdfghjkl;'zxcvbnm,.`", Russian = "йцукенгшщзхъфывапролджэячсмитьбюё", Ukrainian = "йцукенгшщзхїфівапролджєячсмитьбю'";

    /// <summary>The letter a Russian or Ukrainian keyboard has on this key, for systems that only tell which key it was; otherwise the same one.</summary>
    public static char ByPosition(char latin, string language)
    {
        var row = language switch { "ru" => Russian, "uk" => Ukrainian, _ => null };
        int at = Qwerty.IndexOf(char.ToLowerInvariant(latin));
        return row != null && at >= 0 ? row[at] : latin;
    }
}
