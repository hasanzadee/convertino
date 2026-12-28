using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <summary>
/// "12 марта 1985 г." as a person would say it. The system's voices do this themselves; the downloaded ones know letters only.
/// What isn't recognised stays as it is, nothing is ever dropped.
/// </summary>
public static partial class SpeakWords
{
    public static string Of(string text, string language)
    {
        // what is left of raised, lowered and circled figures are numbers of their own
        text = Clean(Sub(Powers(text, language), @"[⁰¹⁴⁵⁶⁷⁸⁹]+|[₀-₉]+|[①-⑳]", m => " " + m.Value.Normalize(NormalizationForm.FormKC) + " "));
        // 2024-03-12T14:30Z, >=, $-3
        text = Sub(text, @"(?<=\d{4}-\d\d-\d\d)T(\d\d:\d\d(?::\d\d)?)(?:\.\d+)?Z?(?![\p{L}\d])", " $1").Replace(">=", "≥").Replace("<=", "≤").Replace("!=", "≠");
        text = Sub(text, @"([$€£₽₼₺¥])[-−](?=\d)", "-$1");
        // the dots of a web address or a file name
        if (language switch { "ru" => "точка", "az" => "nöqtə", "en" => "dot", _ => null } is { } dot)
            text = Sub(text, @"(?<=(?<![\p{L}\d])[a-zA-Z\d-]{2,})\.(?=[a-z]{2,6}(?![\p{L}\d]))|(?<=\bwww)\.(?=[a-z])", $" {dot} ");
        // letters no accent can be taken off: a voice that doesn't know them would swallow them
        if (language is "ru" or "az" or "en")
            text = Sub(text, "[ßẞæÆœŒøØđĐðÐþÞŋŊħĦłŁıİəƏ]", m => m.Value switch
            {
                "ı" or "İ" or "ə" or "Ə" when language == "az" => m.Value,
                "ß" or "ẞ" => "ss", "æ" => "ae", "Æ" => "Ae", "œ" => "oe", "Œ" => "Oe", "ø" => "o", "Ø" => "O", "đ" => "d", "Đ" => "D", "ð" => "th", "Ð" => "Th", "þ" => "th", "Þ" => "Th", "ŋ" => "ng", "Ŋ" => "Ng", "ħ" => "h", "Ħ" => "H", "ł" => "l", "Ł" => "L", "ı" => "i", "İ" => "I", "ə" => "a", _ => "A",
            });
        return language switch { "ru" => Ru(text), "az" => Az(text), "en" => En(text), _ => text };
    }

    /// <summary>One kind of quote, dash and space; no marks nobody sees; digits as digits.</summary>
    static string Clean(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s.Normalize(NormalizationForm.FormC))
            sb.Append(c switch
            {
                '\u2019' or '\u2018' or '\u02BC' or '`' or '\u00B4' => '\'',
                '\u201C' or '\u201D' or '\u201E' or '\u00AB' or '\u00BB' => '"',
                '\u2010' or '\u2011' => '-',
                // the spaces printers put between thousands
                '\u00A0' or '\u2007' or '\u2008' or '\u2009' or '\u200A' or '\u202F' => '\u00A0',
                D => '\0',
                _ when char.IsWhiteSpace(c) => ' ',
                _ when char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.Control => '\0',
                _ when char.IsDigit(c) && c > '9' => (char)('0' + (int)char.GetNumericValue(c)),
                _ => c,
            });
        // between two figures they mean something, anywhere else they are spaces
        return Sub(sb.Replace("\0", "").Replace("…", "...").ToString(), @"(?<!\d)\u00A0|\u00A0(?!\d)", " ");
    }

    static string Sub(string s, Regex rx, Func<Match, string> f) => rx.Replace(s, new MatchEvaluator(f));
    static string Sub(string s, string rx, string to) => Regex.Replace(s, rx, to, RegexOptions.CultureInvariant);
    static string Sub(string s, string rx, Func<Match, string> f, RegexOptions how = default) => Regex.Replace(s, rx, new MatchEvaluator(f), RegexOptions.CultureInvariant | how);
    static int Int(string s) => int.Parse(s, CultureInfo.InvariantCulture);

    /// <summary>Whatever digits are left: a number, or digit by digit where it is a code, a telephone, too long.</summary>
    static string Digits(string s, Func<long, string> say) => Sub(s, @"(?<=[\p{L}])(?=\d)|(?<=\d)(?=\p{L})", " ") is var t
        ? Sub(t.Replace(D, ' '), @"\d+", m => m.Length > 15 || m.Length > 1 && m.Value[0] == '0' ? string.Join(' ', m.Value.Select(c => say(c - '0'))) : say(long.Parse(m.Value, CultureInfo.InvariantCulture))) : s;

    static int Roman(string s)
    {
        int total = 0, prev = 0;
        foreach (var c in s.Reverse()) { int v = c switch { 'I' => 1, 'V' => 5, 'X' => 10, 'L' => 50, _ => 100 }; total += v < prev ? -v : v; prev = Math.Max(prev, v); }
        return total;
    }
    const string RomanRx = @"(?<![\p{L}\d])(?=[XVI])(X{0,3}(?:IX|IV|V?I{0,3}))";

    // ---- Russian

    static readonly string[] RuOnes = ["", "один", "два", "три", "четыре", "пять", "шесть", "семь", "восемь", "девять", "десять", "одиннадцать", "двенадцать", "тринадцать", "четырнадцать", "пятнадцать", "шестнадцать", "семнадцать", "восемнадцать", "девятнадцать"];
    static readonly string[] RuTens = ["", "", "двадцать", "тридцать", "сорок", "пятьдесят", "шестьдесят", "семьдесят", "восемьдесят", "девяносто"];
    static readonly string[] RuHundreds = ["", "сто", "двести", "триста", "четыреста", "пятьсот", "шестьсот", "семьсот", "восемьсот", "девятьсот"];
    static readonly string[] RuNth = ["нулев", "перв", "втор", "трет", "четвёрт", "пят", "шест", "седьм", "восьм", "девят", "десят", "одиннадцат", "двенадцат", "тринадцат", "четырнадцат", "пятнадцат", "шестнадцат", "семнадцат", "восемнадцат", "девятнадцат"];
    static readonly string[] RuTenth = ["", "", "двадцат", "тридцат", "сороков", "пятидесят", "шестидесят", "семидесят", "восьмидесят", "девяност"];
    static readonly string[] RuOf = ["", "", "двух", "трёх", "четырёх", "пяти", "шести", "семи", "восьми", "девяти"];
    static readonly string[] RuMonths = ["января", "февраля", "марта", "апреля", "мая", "июня", "июля", "августа", "сентября", "октября", "ноября", "декабря"];

    /// <summary>день, дня, дней.</summary>
    static string RuForm(long n, string one, string two, string five) => (n % 100 is > 10 and < 20) ? five : (n % 10) switch { 1 => one, 2 or 3 or 4 => two, _ => five };

    /// <param name="g">0 один, 1 одна, 2 одно.</param>
    internal static string RuNumber(long n, int g = 0)
    {
        if (n == 0) return "ноль";
        var w = new List<string>();
        foreach (var (size, one, two, five) in new[] { (1_000_000_000_000L, "триллион", "триллиона", "триллионов"), (1_000_000_000L, "миллиард", "миллиарда", "миллиардов"), (1_000_000L, "миллион", "миллиона", "миллионов"), (1000L, "тысяча", "тысячи", "тысяч") })
            if (n / size is var q and > 0) { if (q > 1 || size > 1000) Three((int)q, size == 1000 ? 1 : 0); w.Add(RuForm(q, one, two, five)); n %= size; }
        Three((int)n, g);
        return string.Join(' ', w);

        void Three(int x, int gender)
        {
            if (x >= 100) w.Add(RuHundreds[x / 100]);
            x %= 100;
            if (x >= 20) { w.Add(RuTens[x / 10]); x %= 10; }
            if (x > 0) w.Add(x == 1 && gender > 0 ? gender == 1 ? "одна" : "одно" : x == 2 && gender == 1 ? "две" : RuOnes[x]);
        }
    }

    /// <summary>"тысяча девятьсот восемьдесят пятого": the last word in the case the ending names (ый, ого, ому, ом, ое, ая, ую, ой, ых, ым, ые).</summary>
    static string RuOrdinal(long n, string end)
    {
        string head, stem;
        if (n % 100 is > 0 and < 20) (head, stem) = (Rest(n - n % 100), RuNth[n % 100]);
        else if (n % 10 > 0) (head, stem) = (Rest(n - n % 10), RuNth[n % 10]);
        else if (n % 100 > 0) (head, stem) = (Rest(n - n % 100), RuTenth[n % 100 / 10]);
        else if (n % 1000 > 0) (head, stem) = (Rest(n - n % 1000), (n % 1000 / 100) switch { 1 => "сот", var h => RuOf[h] + "сот" });
        else if (n > 0 && n < 10_000) (head, stem) = ("", (n == 1000 ? "" : RuOf[n / 1000]) + "тысячн");
        else if (n == 0) (head, stem) = ("", RuNth[0]);
        else return RuNumber(n);
        if (stem == "трет") end = end switch { "ый" => "ий", "ого" => "ьего", "ому" => "ьему", "ом" => "ьем", "ое" => "ье", "ая" => "ья", "ую" => "ью", "ой" => "ьей", "ых" => "ьих", "ым" => "ьим", _ => "ьи" };
        else if (end == "ый" && stem is "нулев" or "втор" or "шест" or "седьм" or "восьм" or "сороков" && end == "ый") end = "ой";
        return head + stem + end;
        static string Rest(long r) => r == 0 ? "" : RuNumber(r) + " ";
    }

    static readonly (string, string)[] RuShort =
    [
        (@"\bг\.\s?р\.", "года рождения"), (@"\bт\.\s?е\.", "то есть"), (@"\bт\.\s?к\.", "так как"), (@"\bт\.\s?н\.", "так называемый"), (@"\bи\s+т\.\s?д\.", "и так далее"), (@"\bи\s+т\.\s?п\.", "и тому подобное"), (@"\bи\s+др\.", "и другие"), (@"\bи\s+пр\.", "и прочее"),
        (@"\bдо н\.\s?э\.", "до нашей эры"), (@"\bн\.\s?э\.", "нашей эры"), (@"\bнапр\.", "например"), (@"\bим\.(?=\s)", "имени"), (@"\bул\.(?=\s)", "улица"), (@"\bпр-т\b", "проспект"), (@"(?<!\d\s*)\bрис\.(?=\s*\d)", "рисунок"), (@"(?<!\d\s*)\bстр\.(?=\s*\d)", "страница"), (@"(?<!\d\s*)\bс\.(?=\s*\d)", "страница"),
        (@"(?<!\d\s*)\bгл\.(?=\s*\d)", "глава"), (@"(?<!\d\s*)\bп\.(?=\s*\d)", "пункт"), (@"(?<![\d½¼¾]\s*)\bсм\.(?=\s+[\p{L}\d№§])", "смотри"), (@"(?<!\d\s*)\bг\.(?=\s+[А-ЯЁ])", "город"), (@"№\s*", "номер "), (@"§\s*", "параграф "), (@"&", " и "),
    ];
    static readonly (string Rx, string One, string Two, string Five, int G)[] RuUnits =
    [
        ("%", "процент", "процента", "процентов", 0), ("коп\\.", "копейка", "копейки", "копеек", 1),
        ("км/ч", "километр в час", "километра в час", "километров в час", 0), ("км", "километр", "километра", "километров", 0), ("см", "сантиметр", "сантиметра", "сантиметров", 0), ("мм", "миллиметр", "миллиметра", "миллиметров", 0), ("м²|кв\\. ?м", "квадратный метр", "квадратных метра", "квадратных метров", 0), ("м", "метр", "метра", "метров", 0),
        ("кг", "килограмм", "килограмма", "килограммов", 0), ("г(?!\\.)", "грамм", "грамма", "граммов", 0), ("л", "литр", "литра", "литров", 0), ("мин\\.?", "минута", "минуты", "минут", 1), ("сек\\.?", "секунда", "секунды", "секунд", 1), ("ч\\.?", "час", "часа", "часов", 0), ("°C|°С", "градус", "градуса", "градусов", 0), ("°", "градус", "градуса", "градусов", 0),
        ("тыс\\.", "тысяча", "тысячи", "тысяч", 1), ("млн\\.?", "миллион", "миллиона", "миллионов", 0), ("млрд\\.?", "миллиард", "миллиарда", "миллиардов", 0), ("ГБ", "гигабайт", "гигабайта", "гигабайт", 0), ("МБ", "мегабайт", "мегабайта", "мегабайт", 0),
    ];

    static string Ru(string s)
    {
        s = Sub(s, $@"(?<!\d)(\d{{1,2}})\s+({string.Join('|', RuMonths)})(?:\s+(\d{{4}})(?!\d)(?:\s*(?:года|г\.))?)?", m => $"{RuOrdinal(Int(m.Groups[1].Value), "ого")} {m.Groups[2].Value}" + (m.Groups[3].Success ? $" {RuOrdinal(Int(m.Groups[3].Value), "ого")} года" : ""));
        s = Sub(s, @"(?<=\d:\d\d)\s*[-–—]\s*(?=\d?\d:\d\d)", " — ");
        s = Sub(s, @"(?<![\d:])([01]?\d|2[0-3]):([0-5]\d)(?::([0-5]\d))?(?!\d|:\d)", m => $"{RuNumber(Int(m.Groups[1].Value))} {(m.Groups[2].Value == "00" ? "ноль ноль" : (m.Groups[2].Value[0] == '0' ? "ноль " : "") + RuNumber(Int(m.Groups[2].Value)))}" + (m.Groups[3].Success ? $" {RuNumber(Int(m.Groups[3].Value), 1)} {RuForm(Int(m.Groups[3].Value), "секунда", "секунды", "секунд")}" : ""));
        s = Figures(s, Ru_);
        // years and centuries
        s = Sub(s, @"(?<!\d)(\d{3,4})\s*[-–—]\s*(\d{3,4})\s*гг\.", m => $"{RuOrdinal(Int(m.Groups[1].Value), "ый")} — {RuOrdinal(Int(m.Groups[2].Value), "ый")} годы");
        s = Sub(s, @"(?<!\d)(\d{3,4})\s*[-–—]\s*(\d{3,4})(?=\s+год(?:ы|ов|ам|ами|ах)\b)", m => m.Value.Replace("-", "–"));
        // 250 г. is a weight, 1500 г. can be one: a year is only what must be one, the others stay the number they are
        s = Sub(s, @"(?<=\b[Вв]о?\s)(1[0-9]\d\d|20\d\d)\s*г\.(?!\s?р\.)", m => RuOrdinal(Int(m.Groups[1].Value), "ом") + " году");
        s = Sub(s, @"(?<!\d)(1[6-9]\d\d|20\d\d)\s*г\.(?!\s?р\.)", m => RuOrdinal(Int(m.Groups[1].Value), "ый") + " год");
        s = Sub(s, @"(?<![\d\uE001])(\d{3,4})\s+(год[ауе]?|годом|годов)\b", m => RuOrdinal(Int(m.Groups[1].Value), m.Groups[2].Value switch { "год" => "ый", "года" => "ого", "году" => "ом", "годом" => "ым", "годов" => "ых", _ => "ом" }) + " " + m.Groups[2].Value);
        s = Sub(s, RomanRx + @"(\s*[-–—]\s*(X{0,3}(?:IX|IV|V?I{0,3})))?\s*(веками|веков|веках|века|веке|веку|век|вв\.|в\.|столети[еяю])", m =>
        {
            if (m.Groups[1].Length == 0) return m.Value;
            var (w, e) = m.Groups[4].Value switch { "век" => ("век", "ый"), "века" => ("века", "ого"), "веке" => ("веке", "ом"), "веку" => ("веку", "ому"), "в." => ("век", "ый"), "вв." => ("века", "ый"), "столетие" => ("столетие", "ое"), "столетия" => ("столетия", "ого"), "столетию" => ("столетию", "ому"), var x => (x, "ых") };
            return RuOrdinal(Roman(m.Groups[1].Value), e) + (m.Groups[3].Length > 0 ? " — " + RuOrdinal(Roman(m.Groups[3].Value), e) : "") + " " + w;
        });
        // II мировая, II группа, II квартал: the word after it says the ending; without one it is a plain number
        s = Sub(s, RomanRx + @"(?=\s+(\p{Ll}+))", m => m.Length == 0 ? "" : RuAdjective(m.Groups[2].Value) is { } e ? RuOrdinal(Roman(m.Value), e) : m.Value);
        s = Sub(s, @"(?<=(?i:глав|част|групп|степен)\p{Ll}+\s)" + RomanRx + @"(?![\p{L}\d])", m => m.Length == 0 ? "" : RuOrdinal(Roman(m.Value), "ая"));
        s = Sub(s, @"(?<=\p{Lu}\p{Ll}+\s)" + RomanRx + @"(?![\p{L}\d])", m => m.Length == 0 ? "" : RuOrdinal(Roman(m.Value), "ый"));
        s = Romans(s, "", n => RuNumber(n));
        // 5-й, 21-го, 90-х
        // 60–70-х: the ending belongs to both
        s = Sub(s, @"(?<![\d\uE001-])(?:(\d{1,6})\s?[-–—]\s?)?(\d{1,6})-(ый|ой|ий|й|его|ого|го|ому|му|ем|ом|м|ое|е|ая|я|ую|ю|ых|х|ыми|ми|ым|ые)(?!\p{L})(\s*гг\.|\s+\p{L}+)?", m =>
        {
            long n = long.Parse(m.Groups[2].Value);
            var (next, end) = (m.Groups[4].Value, m.Groups[3].Value switch { "ый" or "ой" or "ий" or "й" => "ый", "его" or "ого" or "го" => "ого", "ому" or "му" => "ому", "ем" or "ом" or "м" => "ом", "ое" => "ое", "е" => RuMany(n, m.Groups[4].Value.Trim()) ? "ые" : "ое", "ая" or "я" => "ая", "ую" or "ю" => "ую", "ых" or "х" => "ых", "ым" => "ым", "ыми" or "ми" => "ыми", _ => "ые" });
            if (next.EndsWith("гг.", StringComparison.Ordinal)) next = end switch { "ых" => " годов", "ым" => " годам", "ыми" => " годами", _ => " годы" };
            return (m.Groups[1].Success ? RuOrdinal(long.Parse(m.Groups[1].Value), end) + " — " : "") + RuOrdinal(n, end) + next;
        });
        s = Sub(s, @"(?<=\d)\s*гг\.", " годы");
        foreach (var (rx, to) in RuShort) s = Sub(s, rx, to);
        s = Spans(s, Ru_, RuScale);
        s = Money(s, RuScale, RuScale, (n, cents, whole, scale, c) =>
        {
            if (scale == null && whole == null && n == 0 && cents > 0) return $"{RuNumber(cents, c[7] == "1" ? 1 : 0)} {RuForm(cents, c[4], c[5], c[6])}";
            if (scale == null && whole == null) return $"{RuNumber(n, c[3] == "1" ? 1 : 0)} {RuForm(n, c[0], c[1], c[2])}" + (cents > 0 ? $" {RuNumber(cents, c[7] == "1" ? 1 : 0)} {RuForm(cents, c[4], c[5], c[6])}" : "");
            if (scale == null) return $"{RuDecimal(whole!)} {c[1]}";
            var (one, two, five, g) = scale[..2] switch { "ты" => ("тысяча", "тысячи", "тысяч", 1), "тр" => ("триллион", "триллиона", "триллионов", 0), _ when scale.StartsWith("млр", StringComparison.Ordinal) || scale.StartsWith("миллиа", StringComparison.Ordinal) => ("миллиард", "миллиарда", "миллиардов", 0), _ => ("миллион", "миллиона", "миллионов", 0) };
            return (whole!.Contains(D) ? $"{RuDecimal(whole)} {two}" : $"{RuNumber(n, g)} {RuForm(n, one, two, five)}") + " " + c[2];
        }, c => c.Ru);
        foreach (var (rx, one, two, five, g) in RuUnits)
            s = Sub(s, $@"(?<![\d\uE001])({N})\s*(?:{rx})(?![\p{{L}}\d])", m => m.Groups[1].Value.Contains(D) ? $"{RuDecimal(m.Groups[1].Value)} {two}" : $"{RuNumber(long.Parse(m.Groups[1].Value), g)} {RuForm(long.Parse(m.Groups[1].Value), one, two, five)}");
        s = Sub(Apart(s), "(?<![\\d\uE001])\\d{1,15}\uE001\\d+", m => RuDecimal(m.Value));
        // две книги, but два дома: the noun shows which
        s = Sub(s, @"(?<!\d)(\d{1,15})(\s+)(?!точка|запятая)(\p{Ll}+)", m => long.Parse(m.Groups[1].Value) is var n && n % 100 is not (11 or 12) && (n % 10 == 2 && m.Groups[3].Value[^1] is 'ы' or 'и' && n % 10 == 2 ? 1 : n % 10 == 1 ? m.Groups[3].Value[^1] switch { 'а' or 'я' => 1, 'о' or 'е' => 2, _ => 0 } : 0) is var g and > 0
            ? RuNumber(n, g) + m.Groups[2].Value + m.Groups[3].Value : m.Value);
        s = Digits(s, n => RuNumber(n));
        return Marks(Sub(RuLatin(s), @"\s*\+\s*", " плюс "), "ru");
    }

    /// <summary>"90-е" is the nineties, "5-е" the fifth: the word after it tells, and without one a round number is years.</summary>
    static bool RuMany(long n, string next) => next.Length == 0 ? n % 10 == 0 && n > 10 : next == "гг." || next[^1] is 'ы' or 'и' || next == "числа" || RuEndsRx().IsMatch(next)
        || n % 10 == 0 && n > 10 && !RuMonths.Contains(next) && next[^1] is not 'о' && !next.EndsWith("ие", StringComparison.Ordinal);
    [GeneratedRegex("(?:ые|кие|шие|щие|хие|гие)$")] private static partial Regex RuEndsRx();

    /// <summary>The ending an ordinal takes before a word; null when that can't be told.</summary>
    static string? RuAdjective(string next) => next switch
    {
        "группа" or "часть" or "глава" or "степень" or "категория" or "ступень" or "половина" or "очередь" => "ая", "группы" or "части" or "главы" or "степени" or "категории" or "очереди" or "половины" or "половине" or "группе" => "ой", "группу" or "половину" => "ую",
        "квартал" or "том" or "этап" or "тур" or "съезд" or "раунд" or "класс" or "курс" or "раздел" => "ый", "квартала" or "тома" or "этапа" or "тура" or "съезда" or "класса" or "курса" or "раздела" => "ого", "квартале" or "томе" or "этапе" or "туре" or "классе" => "ом",
        "полугодие" or "место" => "ое", "полугодия" or "места" => "ого",
        _ when next.Length < 5 => null,
        _ when next.EndsWith("ая", StringComparison.Ordinal) => "ая", _ when next.EndsWith("ую", StringComparison.Ordinal) => "ую", _ when next.EndsWith("ый", StringComparison.Ordinal) || next.EndsWith("кий", StringComparison.Ordinal) => "ый",
        _ when next.EndsWith("ое", StringComparison.Ordinal) => "ое", _ when next.EndsWith("ого", StringComparison.Ordinal) => "ого", _ when next.EndsWith("ой", StringComparison.Ordinal) => "ой", _ => null,
    };

    /// <summary>"две целых пять десятых"; past thousandths figure by figure.</summary>
    static string RuDecimal(string n)
    {
        var (whole, part) = (n.Split(D)[0], n.Split(D)[1]);
        if (part.Length > 3) return $"{RuNumber(long.Parse(whole))} запятая {Ru_.Each(part)}";
        long w = long.Parse(whole), p = long.Parse(part);
        var of = part.Length switch { 1 => ("десятая", "десятых"), 2 => ("сотая", "сотых"), _ => ("тысячная", "тысячных") };
        return $"{RuNumber(w, 1)} {(w % 10 == 1 && w % 100 != 11 ? "целая" : "целых")} {RuNumber(p, 1)} {(p % 10 == 1 && p % 100 != 11 ? of.Item1 : of.Item2)}";
    }

    static readonly Tongue Ru_ = new("ru", "точка", "запятая", "плюс", "минус", "—", (d, m, y) => $"{RuOrdinal(d, "ого")} {RuMonths[m - 1]} {RuOrdinal(y, "ого")} года", y => RuNumber(y), n => RuNumber(n))
    { Units = @"[$€£₽₼₺¥%°]|руб|р\.|коп\.|USD|EUR|RUB|AZN|тыс|млн|млрд|трлн|миллион\p{L}*|миллиард\p{L}*|тысяч\p{L}*|процент\p{L}*|км/ч|км|см|мм|м²|м|кг|г|л|ч|мин|сек|ГБ|МБ" };
    const string RuScale = @"трлн\.?|триллион(?:а|ов)?|млрд\.?|миллиард(?:а|ов)?|млн\.?|миллион(?:а|ов)?|тыс\.?|тысяч[аиу]?";

    /// <summary>Latin words among Russian ones, about as a Russian reads them: the voice has no Latin letters and would skip them.</summary>
    static string RuLatin(string s)
    {
        s = Sub(s, @"(?<!\p{L})[A-Z]{2,5}(?!\p{L})", m => string.Join('-', m.Value.Select(c => RuLetters[c - 'A'])));
        return Sub(s, @"[A-Za-z\u00C0-\u024F]+", m =>
        {
            var w = string.Concat(m.Value.ToLowerInvariant().Normalize(NormalizationForm.FormD).Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));
            if (w.Length == 1 && w[0] is >= 'a' and <= 'z') return RuLetters[w[0] - 'a'];
            if (w.Length > 3 && w[^1] == 'e' && w[^2] is not ('e' or 'i' or 'o' or 'c' or 'g')) w = w[..^1];
            foreach (var (from, to) in RuSounds) w = w.Replace(from, to);
            return w;
        });
    }
    static readonly string[] RuLetters = ["эй", "би", "си", "ди", "и", "эф", "джи", "эйч", "ай", "джей", "кей", "эл", "эм", "эн", "оу", "пи", "кью", "ар", "эс", "ти", "ю", "ви", "дабл ю", "экс", "уай", "зет"];
    static readonly (string, string)[] RuSounds =
    [
        ("tch", "ч"), ("sch", "ш"), ("shch", "щ"), ("sh", "ш"), ("ch", "ч"), ("th", "т"), ("ph", "ф"), ("ck", "к"), ("qu", "кв"), ("oo", "у"), ("ee", "и"), ("ea", "и"), ("ai", "ей"), ("ay", "ей"), ("ow", "оу"), ("ou", "ау"), ("igh", "ай"), ("kh", "х"), ("zh", "ж"), ("ts", "ц"), ("ya", "я"), ("yu", "ю"), ("yo", "ё"),
        ("ce", "се"), ("ci", "си"), ("cy", "си"), ("ge", "дже"), ("gi", "джи"), ("a", "а"), ("b", "б"), ("c", "к"), ("d", "д"), ("e", "е"), ("f", "ф"), ("g", "г"), ("h", "х"), ("i", "и"), ("ı", "ы"), ("j", "дж"), ("k", "к"), ("l", "л"), ("m", "м"), ("n", "н"), ("o", "о"), ("p", "п"), ("q", "к"), ("r", "р"), ("s", "с"), ("t", "т"), ("u", "у"), ("v", "в"), ("w", "в"), ("x", "кс"), ("y", "и"), ("z", "з"), ("ə", "э"), ("ß", "сс"),
    ];

    // ---- Azerbaijani: endings follow the last vowel

    static class Azeri
    {
        static readonly string[] Ones = ["", "bir", "iki", "üç", "dörd", "beş", "altı", "yeddi", "səkkiz", "doqquz"], Tens = ["", "on", "iyirmi", "otuz", "qırx", "əlli", "altmış", "yetmiş", "səksən", "doxsan"];
        public static readonly string[] Months = ["yanvar", "fevral", "mart", "aprel", "may", "iyun", "iyul", "avqust", "sentyabr", "oktyabr", "noyabr", "dekabr"];

        public static string Number(long n)
        {
            if (n == 0) return "sıfır";
            var w = new List<string>();
            foreach (var (size, name) in new[] { (1_000_000_000_000L, "trilyon"), (1_000_000_000L, "milyard"), (1_000_000L, "milyon"), (1000L, "min") })
                if (n / size is var q and > 0) { if (q > 1 || size > 1000) w.Add(Number(q)); w.Add(name); n %= size; }
            if (n >= 100) { if (n >= 200) w.Add(Ones[n / 100]); w.Add("yüz"); n %= 100; }
            if (n >= 10) { w.Add(Tens[n / 10]); n %= 10; }
            if (n > 0) w.Add(Ones[n]);
            return string.Join(' ', w);
        }

        public static string Ordinal(long n)
        {
            var w = Number(n);
            char last = w.Last(c => "aıoueəiöü".Contains(c)), v = last switch { 'a' or 'ı' => 'ı', 'o' or 'u' => 'u', 'ö' or 'ü' => 'ü', _ => 'i' };
            return w + ("aıoueəiöü".Contains(w[^1]) ? $"nc{v}" : $"{v}nc{v}");
        }

        /// <summary>"iki tam onda beş"; past thousandths figure by figure.</summary>
        public static string Decimal(string n) => n.Split(D) is [var w, var p] ? p.Length > 3 ? $"{Number(long.Parse(w))} vergül {Az_.Each(p)}"
            : $"{Number(long.Parse(w))} tam {(p.Length switch { 1 => "onda", 2 => "yüzdə", _ => "mində" })} {Number(long.Parse(p))}" : Number(long.Parse(n));
    }

    static readonly Tongue Az_ = new("az", "nöqtə", "vergül", "plyus", "mənfi", "—", (d, m, y) => $"{Azeri.Number(d)} {Azeri.Months[m - 1]} {Azeri.Ordinal(y)} il", y => Azeri.Number(y), Azeri.Number)
    { Units = @"[$€£₽₼₺¥%°]|AZN|USD|EUR|manat|faiz|mln|mlrd|milyon|milyard|min|km|sm|mm|m²|m|kq|q|l|saat" };
    const string AzScale = @"trln\.?|trilyon|mlrd\.?|milyard|mln\.?|milyon|min";

    static readonly (string, string)[] AzShort =
    [
        (@"\bvə s\.", "və sair"), (@"\bməs\.", "məsələn"), (@"\bY\.?e\.ə\.|\be\.ə\.", "eramızdan əvvəl"), (@"\bb\.e\.", "bizim eranın"), (@"\bm\.(?=\s*\d)", "maddə"), (@"\bsəh\.", "səhifə"), (@"№\s*", "nömrə "), (@"&", " və "),
        (@"(?<=\d)\s*km/saat\b", " kilometr saatda"), (@"(?<=\d)\s*km\b", " kilometr"), (@"(?<=\d)\s*sm\b", " santimetr"), (@"(?<=\d)\s*mm\b", " millimetr"), (@"(?<=\d)\s*m²", " kvadratmetr"), (@"(?<=\d)\s*m\b(?!\.)", " metr"), (@"(?<=\d)\s*kq\b", " kiloqram"), (@"(?<=\d)\s*q\b", " qram"),
        (@"(?<=\d)\s*°C|(?<=\d)\s*°", " dərəcə"), (@"(?<=\d)\s*%-?", " faiz"), (@"(?<=\d)\s*mln\.?", " milyon"), (@"(?<=\d)\s*mlrd\.?", " milyard"),
    ];

    [GeneratedRegex("^(?:əsr|fəsil|fəsl|Şah|bölmə|sini[fv]|qrup|kateqoriya|dərəcə|mərhələ|rüb|yarı|tur|cild|hissə|minillik|kurs|Pyotr|Dünya)", RegexOptions.CultureInvariant)] private static partial Regex AzCounted();

    static string Az(string s)
    {
        s = Sub(s, @"(?<=\d:\d\d)\s*[-–—]\s*(?=\d?\d:\d\d)", " — ");
        // 14:30:15, a time from 9:00 to 18:00
        s = Sub(s, @"(?<![\d:])([01]?\d|2[0-3]):([0-5]\d)(?::([0-5]\d))?(?!\d|:\d)", m => Azeri.Number(Int(m.Groups[1].Value)) + (m.Groups[2].Value == "00" ? " tamam" : " " + (m.Groups[2].Value[0] == '0' ? "sıfır " : "") + Azeri.Number(Int(m.Groups[2].Value))) + (m.Groups[3].Success ? $" {Azeri.Number(Int(m.Groups[3].Value))} saniyə" : ""));
        s = Figures(s, Az_);
        // 2020-2024-cü: the first is a number of its own
        s = Sub(s, @"(?<![\d\uE001-])(?:(\d{1,9})\s?[-–—]\s?)?(\d{1,9})\s*-\s*(?:[iıuü]?nc[iıuü]|c[iıuü])(?=\P{L}|$)", m => (m.Groups[1].Success ? Azeri.Number(long.Parse(m.Groups[1].Value)) + " — " : "") + Azeri.Ordinal(long.Parse(m.Groups[2].Value)));
        // XIX-XX əsrlər, II Dünya müharibəsi: before a word they count, a single letter only before one that is counted
        s = Sub(s, RomanRx + @"\s?[-–—]\s?" + RomanRx + @"(?=\s+\p{L})", m => m.Groups[1].Length == 0 || m.Groups[2].Length == 0 ? m.Value : Azeri.Ordinal(Roman(m.Groups[1].Value)) + " — " + Azeri.Ordinal(Roman(m.Groups[2].Value)));
        s = Sub(s, RomanRx + @"(?=\s+(\p{L}+))", m => m.Length == 0 ? "" : m.Length > 1 || m.Value == "I" && char.IsUpper(m.Groups[2].Value[0]) || AzCounted().IsMatch(m.Groups[2].Value) ? Azeri.Ordinal(Roman(m.Value)) : m.Value);
        s = Romans(s, "", Azeri.Number);
        s = Spans(s, Az_, AzScale);
        s = Money(s, AzScale, AzScale, (n, cents, whole, scale, c) => n == 0 && cents > 0 ? $"{Azeri.Number(cents)} {c[1]}" : $"{(whole != null ? Azeri.Decimal(whole) : Azeri.Number(n))} "
            + (scale == null ? "" : scale[..2] switch { "tr" => "trilyon ", "ml" when scale.StartsWith("mlr", StringComparison.Ordinal) => "milyard ", "mi" when scale.StartsWith("milya", StringComparison.Ordinal) => "milyard ", "mi" when scale == "min" => "min ", _ => "milyon " })
            + c[0] + (cents > 0 ? $" {Azeri.Number(cents)} {c[1]}" : ""), c => c.Az);
        foreach (var (rx, to) in AzShort) s = Sub(s, rx, to);
        s = Sub(Apart(s), "(?<![\\d\uE001])\\d{1,15}\uE001\\d+", m => Azeri.Decimal(m.Value));
        // 5-də, 2024-dən: only an ending joins the number, a word stays a word
        s = Sub(s, @"(?<![\d\uE001])(\d{1,15})-(?=(?:[dt][aə]n?|[nys]?[ıiuü]n?|[ny]?[aə]|l[ıiuü][kq]?|l[aə]r\p{Ll}{0,4}|d[ıiuü]r)(?!\p{L}))", m => Azeri.Number(long.Parse(m.Groups[1].Value)));
        s = Sub(s, @"\s*\+\s*(?=\d)", " üstəgəl ");
        // 14:30-da: the ending joins the word
        return Marks(Sub(Digits(s, Azeri.Number), @"(?<=\p{L})-(?=(?:d[aə]n?|[ny]?[aəıiuü]n?)(?!\p{L}))", ""), "az");
    }

    // ---- English

    static readonly string[] EnOnes = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];
    static readonly string[] EnTens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];

    internal static string EnNumber(long n)
    {
        if (n < 20) return EnOnes[n];
        if (n < 100) return EnTens[n / 10] + (n % 10 > 0 ? " " + EnOnes[n % 10] : "");
        if (n < 1000) return EnOnes[n / 100] + " hundred" + (n % 100 > 0 ? " and " + EnNumber(n % 100) : "");
        foreach (var (size, name) in new[] { (1_000_000_000_000L, "trillion"), (1_000_000_000L, "billion"), (1_000_000L, "million"), (1000L, "thousand") })
            if (n >= size) return EnNumber(n / size) + " " + name + (n % size > 0 ? (n % size < 100 ? " and " : " ") + EnNumber(n % size) : "");
        return "";
    }

    static string EnOrdinal(long n)
    {
        var w = EnNumber(n);
        int at = w.LastIndexOf(' ') + 1;
        var last = w[at..];
        return w[..at] + (last switch { "one" => "first", "two" => "second", "three" => "third", "five" => "fifth", "eight" => "eighth", "nine" => "ninth", "twelve" => "twelfth", _ when last[^1] == 'y' => last[..^1] + "ieth", _ => last + "th" });
    }

    /// <summary>1985, 1905, 2024 as years are said; 2000 to 2009 are plain numbers.</summary>
    static string EnYear(int y) => y % 1000 < 10 || y is < 1100 or > 2099 ? EnNumber(y) : EnNumber(y / 100) + (y % 100 == 0 ? " hundred" : y % 100 < 10 ? " oh " + EnOnes[y % 100] : " " + EnNumber(y % 100));

    static readonly (string, string)[] EnShort =
    [
        (@"\bMr\.", "Mister"), (@"\bMrs\.", "Missus"), (@"\bMs\.", "Miz"), (@"\bDr\.", "Doctor"), (@"\bProf\.", "Professor"), (@"\bSt\.(?=\s+[A-Z])", "Saint"), (@"\bJr\.", "Junior"), (@"\bSr\.", "Senior"), (@"\be\.\s?g\.,?", "for example,"), (@"\bi\.\s?e\.,?", "that is,"), (@"\betc\.", "et cetera"), (@"\bvs\.", "versus"), (@"\bapprox\.", "approximately"), (@"\bNo\.(?=\s*\d)", "number"), (@"\bpp?\.(?=\s*\d)", "page"), (@"\bch\.(?=\s*\d)", "chapter"), (@"\bfig\.(?=\s*\d)", "figure"), (@"\bFig\.(?=\s*\d)", "Figure"),
        (@"#(?=\d)", "number "), (@"&", " and "), (@"@", " at "), (@"\s\+\s", " plus "), (@"\s=\s", " equals "),
    ];
    static readonly (string Rx, string One, string Many)[] EnUnits =
    [
        ("%", "percent", "percent"), ("km/h", "kilometer per hour", "kilometers per hour"), ("mph", "mile per hour", "miles per hour"), ("km", "kilometer", "kilometers"), ("cm", "centimeter", "centimeters"), ("mm", "millimeter", "millimeters"), ("m", "meter", "meters"), ("kg", "kilogram", "kilograms"), ("g", "gram", "grams"), ("lbs?", "pound", "pounds"), ("ft", "foot", "feet"), ("°C", "degree Celsius", "degrees Celsius"), ("°F", "degree Fahrenheit", "degrees Fahrenheit"), ("°", "degree", "degrees"), ("bn", "billion", "billion"), ("mln|mn", "million", "million"), ("trn|tn", "trillion", "trillion"), ("GB", "gigabyte", "gigabytes"), ("MB", "megabyte", "megabytes"), ("KB", "kilobyte", "kilobytes"), ("min", "minute", "minutes"), ("sec", "second", "seconds"), ("hrs?", "hour", "hours"),
    ];
    const string EnMonths = "January|February|March|April|May|June|July|August|September|October|November|December";

    static string EnDecimal(string n) => n.Split(D) is [var w, var p] ? $"{EnNumber(long.Parse(w))} point {string.Join(' ', p.Select(c => EnOnes[c - '0']))}" : EnNumber(long.Parse(n));

    static readonly Tongue En_ = new("en", "point", "comma", "plus", "minus", "to", (d, m, y) => $"the {EnOrdinal(d)} of {EnMonths.Split('|')[m - 1]}, {EnYear(y)}", EnYear, EnNumber)
    { Units = @"[$€£₽₼₺¥%°]|USD|EUR|GBP|AZN|percent|million|billion|km|kg|cm|mm|m|g" };
    const string EnScale = "thousand|million|billion|trillion|mln|bn";

    static string En(string s)
    {
        s = Sub(s, $@"\b({EnMonths})\s+(\d{{1,2}})(?:st|nd|rd|th)?(?:,?\s+(\d{{4}}))?(?!\d)", m => $"{m.Groups[1].Value} {EnOrdinal(Int(m.Groups[2].Value))}" + (m.Groups[3].Success ? ", " + EnYear(Int(m.Groups[3].Value)) : ""));
        s = Sub(s, $@"(?<!\d)(\d{{1,2}})(?:st|nd|rd|th)?\s+({EnMonths})(?:,?\s+(\d{{4}}))?(?!\d)", m => $"the {EnOrdinal(Int(m.Groups[1].Value))} of {m.Groups[2].Value}" + (m.Groups[3].Success ? ", " + EnYear(Int(m.Groups[3].Value)) : ""));
        s = Sub(s, @"\bthe the\b", "the");
        s = Sub(s, @"(?<=\d:\d\d)\s*[-–—]\s*(?=\d?\d:\d\d)", " to ");
        s = Sub(s, @"(?<![\d:])([01]?\d|2[0-3]):([0-5]\d):([0-5]\d)(?!\d|:\d)", m => $"{EnNumber(Int(m.Groups[1].Value))} {(m.Groups[2].Value[0] == '0' ? "oh " : "")}{EnNumber(Int(m.Groups[2].Value))} and {EnNumber(Int(m.Groups[3].Value))} seconds");
        s = Sub(s, @"(?<![\d:])([01]?\d|2[0-3]):([0-5]\d)(?!\d|:\d)(\s*[ap]\.?m\.?(?!\p{L}))?", m => EnNumber(Int(m.Groups[1].Value)) + (m.Groups[2].Value == "00" ? m.Groups[3].Success ? "" : " o'clock" : m.Groups[2].Value[0] == '0' ? " oh " + EnNumber(Int(m.Groups[2].Value)) : " " + EnNumber(Int(m.Groups[2].Value))) + (m.Groups[3].Success ? m.Groups[3].Value.Contains('a') ? " AM" : " PM" : ""));
        s = Figures(s, En_);
        foreach (var (rx, to) in EnShort) s = Sub(s, rx, to);
        s = Spans(s, En_, EnScale);
        s = Money(s, EnScale, "bn|[kKmMbB]", (n, cents, whole, scale, c) =>
        {
            if (scale == null && whole == null && n == 0 && cents > 0) return $"{EnNumber(cents)} {(cents == 1 ? c[2] : c[3])}";
            if (scale == null && whole == null) return $"{EnNumber(n)} {(n == 1 ? c[0] : c[1])}" + (cents > 0 ? $" and {EnNumber(cents)} {(cents == 1 ? c[2] : c[3])}" : "");
            var big = scale?.ToLowerInvariant() switch { null => "", "k" or "thousand" => " thousand", "bn" or "b" or "billion" => " billion", "trillion" => " trillion", _ => " million" };
            return $"{EnDecimal(whole!)}{big} {c[1]}";
        }, c => c.En);
        foreach (var (rx, one, many) in EnUnits)
            s = Sub(s, $@"(?<![\d\uE001])({N})\s*(?:{rx})(?![\p{{L}}\d])", m => $"{m.Groups[1].Value} {(m.Groups[1].Value == "1" ? one : many)}");
        s = Sub(s, "(?<=\\d)M(?![\\p{L}\\d])", " million");
        s = Sub(Apart(s), "(?<![\\d\uE001])\\d{1,15}\uE001\\d+", m => EnDecimal(m.Value));
        s = Sub(s, @"(?<=\d)\+(?=\d)", " plus ");
        s = Sub(s, @"(?<!\d)(\d{1,9})(?:st|nd|rd|th)\b", m => EnOrdinal(long.Parse(m.Groups[1].Value)));
        s = Sub(s, @"(?<!\d)((?:1[1-9]|20)\d)0s\b", m => EnYear(Int(m.Groups[1].Value) * 10) is var y && y[^1] == 'y' ? y[..^1] + "ies" : y + "s");
        // in his 20s, the '90s; "wait 30s" is seconds
        s = Sub(s, @"(?<=(?<!\p{L})(?:the|his|her|their|my|our|your|early|mid|late)[\s-])'?([2-9])0s\b", m => EnNumber(Int(m.Groups[1].Value) * 10)[..^1] + "ies", RegexOptions.IgnoreCase);
        // World War II, Henry VIII
        s = Romans(s, @"(?<=\p{Lu}\p{Ll}+\s)", EnNumber);
        s = Sub(s, @"(?<![\d.,\p{L}])(1[1-9]\d\d|20[1-9]\d)(?![\d\p{L}]|[.,]\d)", m => EnYear(Int(m.Value)));
        return Marks(Digits(s, EnNumber), "en");
    }
}
