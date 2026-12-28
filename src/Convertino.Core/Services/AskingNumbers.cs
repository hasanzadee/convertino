using System.Text.RegularExpressions;

namespace Convertino.Services;

// numbers in words, in the four languages the checks know: "forty days" over "fourteen days" must not pass for want of knowing the word
public static partial class Asking
{
    /// <summary>What a word is worth. Times: it multiplies what stands before it. Turkic: an Azerbaijani or Turkish word, which "on" (ten) and "min" (thousand) go with, and English ones don't.</summary>
    readonly record struct Word(double Value, bool Times, bool Turkic);

    static readonly Regex WordRx = Ask(@"(?<![\p{L}\p{M}']|\d-)(?:" + string.Join('|', new (double N, string Is, string Turkic)[]
    {
        (1, "one|од(?:ин|на|но|ного|ной|ну|ним|ному)", "bir"), (2, "two|дв(?:а|е|ух|ум|умя)", "iki"), (3, "three|тр(?:и|ех|ем|емя)", "uc"), (4, "four|четыр(?:е|ех|ем|ьмя)", "dord|dort"), (5, "five|пят(?:ь|и|ью)", "bes"),
        (6, "six|шест(?:ь|и|ью)", "alti"), (7, "seven|сем(?:ь|и|ью)", "yeddi|yedi"), (8, "eight|восемь|восьми|восемью", "sekkiz|sekiz"), (9, "nine|девят(?:ь|и|ью)", "doqquz|dokuz"), (10, "ten|десят(?:ь|и|ью)", "on"),
        (11, "eleven|одиннадцат(?:ь|и|ью)", ""), (12, "twelve|двенадцат(?:ь|и|ью)", ""), (13, "thirteen|тринадцат(?:ь|и|ью)", ""), (14, "fourteen|четырнадцат(?:ь|и|ью)", ""), (15, "fifteen|пятнадцат(?:ь|и|ью)", ""),
        (16, "sixteen|шестнадцат(?:ь|и|ью)", ""), (17, "seventeen|семнадцат(?:ь|и|ью)", ""), (18, "eighteen|восемнадцат(?:ь|и|ью)", ""), (19, "nineteen|девятнадцат(?:ь|и|ью)", ""), (20, "twenty|двадцат(?:ь|и|ью)", "iyirmi|yirmi"),
        (30, "thirty|тридцат(?:ь|и|ью)", "otuz"), (40, "fou?rty|сорока?", "qirx|kirk"), (50, "fifty|пят(?:ьдесят|идесяти|ьюдесятью)", "elli"), (60, "sixty|шест(?:ьдесят|идесяти|ьюдесятью)", "altmis"), (70, "seventy|сем(?:ьдесят|идесяти|ьюдесятью)", "yetmis"),
        (80, "eighty|восемьдесят|восьмидесяти|восемьюдесятью", "seksen"), (90, "ninety|девяност[оа]", "doxsan|doksan"), (100, "ст[оа]", ""), (200, "двести|двухсот", ""), (300, "триста|трехсот", ""), (400, "четыреста|четырехсот", ""), (500, "пят[ьи]сот", ""),
        (600, "шест[ьи]сот", ""), (700, "сем[ьи]сот", ""), (800, "восемьсот|восьмисот", ""), (900, "девят[ьи]сот", ""), (1.5, "полтор[аы]|полутора", ""), (-100, "hundred", "yuz"), (-1000, "thousand|тысяч[а-я]*", "min|bin"), (-1e6, "million|миллион[а-я]*", "milyon"),
    }.SelectMany((x, i) => new[] { $"(?<n{i}_{(x.N < 0 ? "x" : "")}{Math.Abs(x.N).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture).Replace('.', 'p')}>{x.Is})", x.Turkic.Length > 0 ? $"(?<t{i}_{(x.N < 0 ? "x" : "")}{Math.Abs(x.N):0}>{x.Turkic})" : "" }).Where(x => x.Length > 0)) + @")(?![\p{L}\p{M}])");
    static readonly string[] WordNames = [.. WordRx.GetGroupNames().Where(n => n.Contains('_'))];
    static readonly Regex Linked = Ask(@"^(?:[\s-]+|\s+(?<and>and|ve)\s+)$"), Repeated = Ask(@"\G\s*\(\s*\d+\s*\)");

    static Word Worth(Match m)
    {
        var name = WordNames.First(n => m.Groups[n].Success);
        var v = name[(name.IndexOf('_') + 1)..];
        return new(double.Parse(v.TrimStart('x').Replace('p', '.'), System.Globalization.CultureInfo.InvariantCulture), v[0] == 'x', name[0] == 't');
    }

    /// <summary>The numbers written in words: "two thousand five hundred", "двадцати четырёх", "on dörd". A lone "one", "bir" or "on" is more often no number, and counts only before a unit.</summary>
    static IEnumerable<(int At, int End, double Value, bool Lone)> Spelled(string s)
    {
        double sum = 0, now = 0;
        int at = -1, end = 0, words = 0;
        Word last = default;
        (int, int, double, bool) Done() => (at, end, sum + now, words == 1 && (last.Value == 1 || last.Turkic && last.Value is 3 or 10 or 100));
        foreach (Match m in WordRx.Matches(s))
        {
            var w = Worth(m);
            var link = at < 0 ? null : Linked.Match(s[end..m.Index]);
            bool goes = link is { Success: true } && (w.Times ? now is > 0 and < 1000 && (w.Value > 100 || now < 10) && (!w.Turkic || last.Turkic)
                : w.Value < 100 && (now == 0 || now % 100 == 0) || w.Value < 1000 && w.Value >= 100 && now == 0 || w.Value < 10 && w.Value == Math.Floor(w.Value) && !link.Groups["and"].Success && now % 100 is >= 10 and <= 90 && now % 10 == 0 && (now % 100 > 10 || last.Turkic && w.Turkic));
            if (!goes)
            {
                if (at >= 0) yield return Done();
                (at, sum, now, words) = (-1, 0, 0, 0);
                // "5 min" is minutes or a thousand after a digit, which the digits see to
                if (w.Times && (w.Turkic && w.Value > 100 || Regex.IsMatch(s[..m.Index], @"\d\s*$"))) continue;
                at = m.Index;
            }
            if (!w.Times) now += w.Value;
            else if (w.Value == 100) now = Math.Max(now, 1) * 100;
            else (sum, now) = (sum + Math.Max(now, 1) * w.Value, 0);
            (end, last) = (m.Index + m.Length, w);
            words++;
        }
        if (at >= 0) yield return Done();
    }
}
