using System.Text;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <summary>What a translation has to repeat letter for letter: addresses, paths, account and phone numbers, hashes, codes. And the check that numbers came through.</summary>
public static class Exact
{
    const string Link = @"[^\s<>""«»“”\u3000-\u9FFF\uAC00-\uD7AF\uFF00-\uFFEF]";

    const string Latin = "[A-Za-z0-9_]"; // not \w: Japanese goes on right before and after an address

    static readonly Regex Known = new(string.Join("|",
        $@"(?<!{Latin})[a-zA-Z][a-zA-Z0-9+.-]{{1,20}}://{Link}+", $@"(?<!{Latin})(?:www\.|mailto:|tel:|urn:|doi:){Link}+",
        @"[A-Za-z0-9_.+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+",
        $@"(?<![A-Za-z0-9_@.-])(?:[a-zA-Z0-9-]+\.)+[a-zA-Z]{{2,10}}/{Link}*", // docs.example.com/d/…
        @"(?<![A-Za-z0-9_@.-])(?:[a-zA-Z0-9-]+\.)+(?:com|net|org|io|az|ru|tr|uk|de|eu|info|biz|gov|edu)(?![A-Za-z0-9_-]|\.[A-Za-z0-9])",
        @"(?<![A-Za-z0-9_])[A-Za-z]:\\[^\s<>""|?*\u3000-\u9FFF]*", @"\\\\[\w.-]+\\[^\s<>""|?*]+", @"(?<![\w/.<])~?/[\w.\--[\u3000-\u9FFF\uAC00-\uD7AF]]+(?:/[\w.\--[\u3000-\u9FFF\uAC00-\uD7AF]]+)+/?",
        @"(?<![A-Za-z0-9])[A-Z]{2}\d{2}(?:[ ]?[A-Z0-9]{4}){2,7}(?:[ ]?[A-Z0-9]{1,3})?(?![A-Za-z0-9])", // IBAN
        @"(?<!\d)\d{4}(?:[ -]\d{4}){2,4}(?!\d)", // a card
        @"\+\d[\d ().-]{6,20}\d(?!\d)", @"(?<![\d.,])(?:\(0\d{1,4}\)|0\d{1,4})(?:[ .-]?\d{2,4}){2,4}(?!\d)", @"(?<![\d-])\d{3}-\d{3,4}-\d{4}(?![\d-])", // phones
        @"(?<![A-Za-z0-9])[A-Za-z0-9]+(?:[-_./:][A-Za-z0-9]+)*(?![A-Za-z0-9])"), RegexOptions.CultureInvariant);
    static readonly Regex Number = new(@"(?<!\d)\d{1,3}(?:[.,'’٬\s]\d{3})+(?!\d)|\d+", RegexOptions.CultureInvariant);
    static readonly Regex Big = new(@"\G[\s-]*(?:thousand|million|billion|trillion|тыс|млн|млрд|трлн|миллион|миллиард|мільйон|мільярд|min\b|mln|mlrd|milyon|milyar|tausend|mio|mrd|million|milliard|mil\b|mill|bilh|[十百千万萬亿億兆만억천])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The places in a text that stay as they are.</summary>
    /// <param name="numbers">Every number of three digits and more as well.</param>
    public static List<(int At, int Length)> Find(string s, bool numbers = false)
    {
        var r = new List<(int At, int Length)>();
        if (!s.Any(c => char.IsAsciiLetter(c) || char.IsDigit(c))) return r;
        foreach (Match m in Known.Matches(s))
        {
            var t = m.Value;
            // the middle of a longer word in other letters
            if (m.Index > 0 && Joins(s[m.Index - 1]) || m.Index + m.Length < s.Length && Joins(s[m.Index + m.Length]) && char.IsAsciiLetterOrDigit(t[^1])) continue;
            if (t.Contains(' ') && char.IsAsciiLetter(t[0]) && t.Count(char.IsAsciiDigit) < 10) continue; // "AB12 THIS THAT"
            bool link = t.Contains("://") || t.Contains('@') || t.Contains('\\') || t.Contains('/') || Regex.IsMatch(t, @"^(www\.|mailto:|tel:|urn:|doi:)|\.[a-z]{2,10}$", RegexOptions.CultureInvariant);
            if (link)
            {
                // the full stop of the sentence, and the bracket around the address, aren't part of it
                while (t.Length > 1 && (".,;:!?'’…*_".Contains(t[^1]) || t[^1] == ')' && t.Count(c => c == ')') > t.Count(c => c == '(') || t[^1] == ']' && t.Count(c => c == ']') > t.Count(c => c == '['))) t = t[..^1];
            }
            if (!link || !Regex.IsMatch(t, @"[@\\]|://|^(www\.|mailto:|tel:|urn:|doi:)|\.[a-z]{2,10}($|/)|^~?/")) { if (!t.StartsWith('+') && !t.StartsWith('(') && !Code(t)) continue; }
            r.Add((m.Index, t.Length));
        }
        if (numbers)
        {
            foreach (var (at, n, _) in Numbers(s)) if (!r.Any(x => at < x.At + x.Length && x.At < at + n)) r.Add((at, n));
            r.Sort();
        }
        return r;
    }

    static bool Joins(char c) => char.IsLetter(c) && !char.IsAscii(c) && !Languages.Wide(c);

    /// <summary>"AB12CD34", "9f86d081…", "INV-2024-117", "4012888": not "1990s", "10am", "5kg" or "2024", which change with the language.</summary>
    static bool Code(string t)
    {
        int digits = t.Count(char.IsAsciiDigit), letters = t.Count(char.IsAsciiLetter);
        if (letters == 0)
        {
            // digits alone: five in a row, an account written in groups, not a date or a sum
            return Regex.IsMatch(t, @"^\d{5,}$|\d{5}") || Regex.IsMatch(t, @"^0\d+([ .-]?\d{2,4}){2,}$|^\d{4}([ -]\d{4}){2,}$|^\d{3}-\d{3,4}-\d{4}$|^\d{1,3}(\.\d{1,3}){3}(:\d+)?$");
        }
        if (digits == 0) return t.Contains('_') && t.Length > 3;
        if (t.Length < 4) return false;
        return t.Contains('_') || t.Split('-', '.', '/', ':').Any(p =>
        {
            if (Regex.IsMatch(p, @"^\d+[A-Za-z]{1,3}$|^\d+(st|nd|rd|th)$", RegexOptions.IgnoreCase)) return false;
            int turns = 0;
            for (int i = 1; i < p.Length; i++) if (char.IsAsciiDigit(p[i]) != char.IsAsciiDigit(p[i - 1])) turns++;
            return turns >= 2 || turns == 1 && (p.Length >= 8 || p.Count(char.IsAsciiLetterUpper) >= 2) || p.Length >= 5 && p.All(char.IsAsciiDigit);
        }) || Regex.IsMatch(t, @"(^|[-_./:])[A-Z]{2,}[-_./:](.*[-_./:])?\d{3,}([-_./:]|$)");
    }

    /// <summary>Numbers of three digits and more, their digits together. Not "300 million": other languages count in other units.</summary>
    static IEnumerable<(int At, int Length, string Digits)> Numbers(string s)
    {
        foreach (Match m in Number.Matches(s))
        {
            var d = Digits(m.Value);
            if (d.Length >= 3 && !Big.IsMatch(s, m.Index + m.Length)) yield return (m.Index, m.Length, d);
        }
    }

    /// <summary>۲۰۲۴ is 2024 in a language that doesn't write such digits. As long as before.</summary>
    public static string Western(string s, string to)
    {
        if (Languages.Unspaced(to) || Languages.Base(to) is "ar" or "fa" or "ur" or "ps" or "ckb" or "sd" or "ug" or "hi" or "mr" or "ne" or "bn" or "as" or "gu" or "pa" or "ta" or "te" or "kn" or "ml" or "or" or "si" || !s.Any(c => c > 127 && char.IsDigit(c))) return s;
        var r = s.ToCharArray();
        for (int i = 0; i < r.Length; i++)
            if (char.IsDigit(s[i])) r[i] = (char)('0' + (int)char.GetNumericValue(s[i]));
            else if (s[i] is '٬' or '٫' && i > 0 && char.IsDigit(s[i - 1])) r[i] = s[i] == '٬' ? ',' : '.';
        return new(r);
    }

    static string Digits(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s) if (char.IsDigit(c)) sb.Append((char)('0' + (int)char.GetNumericValue(c)));
        return sb.ToString();
    }

    /// <summary>Are the numbers of one in the other? However they are grouped: 1,000 is 1 000 is 1.000.</summary>
    public static bool Same(string source, string answer)
    {
        string? plain = null, flat = null;
        foreach (var (_, _, d) in Numbers(source))
        {
            plain ??= string.Concat(answer.Select(c => char.IsDigit(c) ? (char)('0' + (int)char.GetNumericValue(c)) : c));
            flat ??= Regex.Replace(plain, @"(?<=\d)[.,'’٬٫\s](?=\d{3}(?!\d))", "");
            if (Whole(plain, d) || Whole(flat, d)) continue;
            // "a thousand", "the sixties", "the 60s": right as long as no other number stands there instead
            bool round = Regex.IsMatch(d, "^[1-9]00+$"), years = Regex.IsMatch(source, $@"(?<!\d){d}['’]?(?:s\b|-?[еихй]{{1,2}}\b|\s?年代|-c[iıuü])");
            if (!round && !years || Regex.Matches(flat, @"\d+").Any(m => !Whole(source, m.Value) && !Whole(Digits(source), m.Value) && !(years && m.Value == d[^2..]))) return false;
        }
        return true;
    }

    static bool Whole(string s, string digits)
    {
        for (int i = s.IndexOf(digits, StringComparison.Ordinal); i >= 0; i = s.IndexOf(digits, i + 1, StringComparison.Ordinal))
            if ((i == 0 || !char.IsAsciiDigit(s[i - 1])) && (i + digits.Length == s.Length || !char.IsAsciiDigit(s[i + digits.Length]))) return true;
        return false;
    }
}
