using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <summary>
/// Small raised figures are two things: the mark of a note (word³) and a power (10⁶, m²). Marks are left out and counted,
/// powers are kept as the raised figures Unicode has, so that 10⁶ never becomes 106. What can't be told is kept, too.
/// </summary>
public static partial class SpeakText
{
    const string RaisedDigits = "⁰¹²³⁴⁵⁶⁷⁸⁹", LowDigits = "₀₁₂₃₄₅₆₇₈₉";

    /// <summary>-6 as ⁻⁶.</summary>
    static string Raise(string s) => string.Concat(s.Select(c => c is >= '0' and <= '9' ? RaisedDigits[c - '0'] : c is '-' or '−' or '–' ? '⁻' : c == '+' ? '⁺' : c));

    /// <summary>Follows the notes of a text: they count up from 1, which an exponent doesn't.</summary>
    sealed class NoteRow
    {
        int _last;

        /// <param name="before">The text it hangs on.</param>
        /// <param name="listed">There is a note with this number.</param>
        public Small Is(string before, int n, bool listed = false)
        {
            if (before.Length == 0 || char.IsWhiteSpace(before[^1])) return Small.Power;
            char p = before[^1];
            int word = 0, figures = 0;
            while (word < before.Length && char.IsLetter(before[^(word + 1)])) word++;
            while (figures < before.Length && char.IsAsciiDigit(before[^(figures + 1)])) figures++;
            bool next = n == _last + 1, mark, unsure = false;
            // no power stands after a full stop or a comma
            if (p == ',' || Ends(p) && p is not (')' or '"' or '”' or '»')) mark = true;
            else if (n is 2 or 3 && MeasureRx().IsMatch(before)) mark = false;
            // (r+1)², but not "(see above)²"
            else if (n > 1 && SumRx().IsMatch(before)) mark = false;
            // a sum too long to be seen whole, or a remark
            else if (n > 1 && p is ')' or ']') (mark, unsure) = (listed, true);
            // nobody writes a word to the power of five; a second or third one after notes may be a note named again
            else if (word >= 3 || word == 0 && figures == 0) (mark, unsure) = (n is 1 or >= 4 || next || listed, _last > 0);
            // nothing is raised to the power of one, though 5¹/₂ is written so; "in 2019²" may be a note when its turn has come, "10⁶" and "1024²" aren't
            else if (figures > 0) (mark, unsure) = (n == 1 && figures >= 3, next && _last > 0 && YearRx().IsMatch(before));
            else (mark, unsure) = (word == 2 && next && !UnitRx().IsMatch(before), word == 2 && n >= 4 && !UnitRx().IsMatch(before));
            if (mark || unsure && next) _last = n;
            return mark ? Small.Mark : unsure ? Small.Unsure : Small.Power;
        }
    }

    /// <summary>What a small raised figure is; an unsure one is said as a number of its own, so it is neither lost nor a wrong power.</summary>
    enum Small { Power, Mark, Unsure }

    [GeneratedRegex(@"[(\[][^()\[\]]*[+\-−–*×·/=^][^()\[\]]*[)\]]$|[(\[]\s*(?:\p{L}|\d+)\s*[)\]]$")] private static partial Regex SumRx();
    [GeneratedRegex(@"(?<!\d)(?:1[5-9]|20)\d\d$")] private static partial Regex YearRx();
    [GeneratedRegex(@"(?<!\p{L})(area|met(?:er|re)s?|feet|foot|inch(?:es)?|miles?|yards?|(?:санти|кило|милли)?метр\p{L}*|(?:kilo|santi|milli)?metr\p{L}*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MeasureRx();
    [GeneratedRegex(@"(?<!\p{L})(km|cm|mm|dm|hm|nm|µm|μm|ft|in|yd|mi|ha|км|см|мм|дм|нм|sm)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnitRx();
    [GeneratedRegex(@"^[+\-−–]?\d{1,4}$")] private static partial Regex WholeRx();
    [GeneratedRegex(@"^\d{1,3}(\s*[,;–-]\s*\d{1,3})+$")] private static partial Regex SeveralRx();
    [GeneratedRegex(@"([⁰¹²³⁴⁵⁶⁷⁸⁹]+)\s?[/⁄]\s?([\d₀-₉]+)")] private static partial Regex PartsRx();
    [GeneratedRegex(@"^[⁰¹²³⁴⁵⁶⁷⁸⁹]+(?![/⁄])\s*")] private static partial Regex FirstRx();
    [GeneratedRegex("\uD835[\uDC00-\uDFFF]")] private static partial Regex DressedRx();

    /// <summary>5¹/₂ as 5 1/2, and a raised figure a paragraph begins with as an ordinary one: nothing stands before it that it could be a power of.</summary>
    static string Fractions(string s)
    {
        if (s.IndexOfAny([.. RaisedDigits]) < 0) return s;
        static string Flat(string x) => string.Concat(x.Select(c => RaisedDigits.IndexOf(c) is >= 0 and var i ? (char)('0' + i) : LowDigits.IndexOf(c) is >= 0 and var k ? (char)('0' + k) : c));
        s = PartsRx().Replace(s, m => (m.Index > 0 && !char.IsWhiteSpace(s[m.Index - 1]) ? " " : "") + Flat(m.Groups[1].Value) + "/" + Flat(m.Groups[2].Value));
        return FirstRx().Replace(s, m => Flat(m.Value.TrimEnd()) + " ");
    }

    /// <summary>Is this part raised or lowered? Word and OpenDocument say so by a style. 1, -1, or 0 for neither.</summary>
    static int Height(Html n)
    {
        if (n.Tag is "sup" or "sub") return n.Tag == "sup" ? 1 : -1;
        if (n.Tag != "span") return 0;
        var style = n["style"].Replace(" ", "");
        if (style.Contains("vertical-align:super", StringComparison.OrdinalIgnoreCase)) return 1;
        if (style.Contains("vertical-align:sub", StringComparison.OrdinalIgnoreCase)) return -1;
        return n["class"].ToLowerInvariant().Split(' ').Any(c => c is "sup" or "super" or "superscript") ? 1 : n["class"].ToLowerInvariant().Split(' ').Any(c => c is "sub" or "subscript") ? -1 : 0;
    }

    /// <summary>Writes a raised or lowered part so that no figure of it runs into the one before it. False: there is nothing special about it.</summary>
    static bool Raised(Html n, StringBuilder sb, NoteRow row, SpeakLeft left)
    {
        if (Height(n) is not (not 0 and var height) || n.Tag == "span" && n.Find("sup") != null) return false;
        var t = All(n).Trim();
        char p = sb.Length > 0 ? sb[^1] : ' ';
        if (height < 0)
        {
            if (t.Length == 0 || !char.IsAsciiDigit(t[0]) || !char.IsAsciiDigit(p)) return false;
            sb.Append(string.Concat(t.Select(c => c is >= '0' and <= '9' ? LowDigits[c - '0'] : c)));
            return true;
        }
        if (NoteMark(n, sb)) { left.Add(LeftOut.Marks, 1); return true; }
        if (WholeRx().IsMatch(t))
        {
            var what = char.IsAsciiDigit(t[0]) ? row.Is(sb.ToString(Math.Max(0, sb.Length - 40), Math.Min(40, sb.Length)), int.Parse(t, CultureInfo.InvariantCulture)) : Small.Power;
            if (what == Small.Mark) left.Add(LeftOut.Marks, 1);
            else if (what == Small.Unsure) sb.Append(' ').Append(t).Append(' ');
            else sb.Append(Raise(t));
            return true;
        }
        int word = 0;
        for (int i = sb.Length - 1; i >= 0 && char.IsLetter(sb[i]); i--) word++;
        if (SeveralRx().IsMatch(t))
        {
            if (word >= 3 || p == ',' || Ends(p)) left.Add(LeftOut.Marks, 1); else sb.Append(' ').Append(t).Append(' ');
            return true;
        }
        // xⁿ, 10^(n+1); "5th" and "Mme" stay words
        if (t.Length > 0 && (t.Any(char.IsAsciiDigit) || t.Length == 1 && word == 1 && t[0] is 'n' or 'k' or 'm' or 'x' or 'y' or 'i' or 'j') && (word is 1 or 2 || char.IsAsciiDigit(p) || p == ')')) { sb.Append('^').Append(t); return true; }
        return false;
    }
}

public static partial class SpeakWords
{
    /// <summary>
    /// Powers in words, for every voice: 10⁶ and 10^6 as "10 to the power of 6". After letters ² and ³ stay as they are,
    /// the voices of the system read "m²" well and the downloaded ones get theirs with the units.
    /// </summary>
    public static string Powers(string s, string language)
    {
        s = Sub(s, @"(?<=[\p{L}\d)])\^(?:\(([-−–]?\d{1,4})\)|([-−–]?\d{1,4})(?![\d.,]\d|\d))", m => string.Concat((m.Groups[1].Value + m.Groups[2].Value).Select(c => char.IsAsciiDigit(c) ? "⁰¹²³⁴⁵⁶⁷⁸⁹"[c - '0'] : '⁻')));
        return Sub(s, @"(?<=([\p{L}\d)]))(⁻?)([⁰¹²³⁴⁵⁶⁷⁸⁹]{1,4})(?![⁰¹²³⁴⁵⁶⁷⁸⁹])", m =>
        {
            var n = string.Concat(m.Groups[3].Value.Select(c => (char)('0' + "⁰¹²³⁴⁵⁶⁷⁸⁹".IndexOf(c))));
            bool minus = m.Groups[2].Length > 0, letter = char.IsLetter(m.Groups[1].Value[0]);
            if (letter && !minus && n is "2" or "3" && letter) return m.Value;
            var after = m.Index + m.Length < s.Length && char.IsLetterOrDigit(s[m.Index + m.Length]) ? " " : "";
            return language[..Math.Min(2, language.Length)] switch
            {
                "en" => n switch { "2" when !minus => " squared", "3" when !minus => " cubed", _ => $" to the power of {(minus ? "minus " : "")}{n}" },
                "ru" => n switch { "2" when !minus => " в квадрате", "3" when !minus => " в кубе", _ => $" в {(minus ? "минус " : "")}{RuOrdinal(int.Parse(n), "ой")} степени" },
                "az" => n switch { "2" when !minus => " kvadratı", "3" when !minus => " kubu", _ => $" üstü {(minus ? "mənfi " : "")}{n}" },
                _ => " ^ " + (minus ? "-" : "") + n,
            } + after;
        });
    }
}
