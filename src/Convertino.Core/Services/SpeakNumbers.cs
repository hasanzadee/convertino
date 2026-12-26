using System.Text;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <summary>
/// The figures in a text, before the words of a language are put in their place: which dot parts thousands, which is a decimal
/// sign, what is a date, a telephone, a version. Where a form can mean two things ("03/04/2024", "1.250" in Russian) it is
/// read out as it stands, piece by piece, never guessed.
/// </summary>
public static partial class SpeakWords
{
    /// <summary>Stands for the decimal sign once it is known to be one.</summary>
    const char D = '\uE001';
    /// <summary>A number after <see cref="Figures"/>.</summary>
    const string N = "\\d{1,15}(?:\uE001\\d+)?";

    /// <param name="Point">What a dot between figures is called.</param>
    /// <param name="Date">Day, month, year in words.</param>
    /// <param name="Year">A year on its own.</param>
    /// <param name="Number">A whole number.</param>
    sealed record Tongue(string Code, string Point, string Comma, string Plus, string Minus, string To, Func<int, int, int, string> Date, Func<int, string> Year, Func<long, string> Number)
    {
        public bool CommaGroups => Code == "en";
        /// <summary>What may follow a figure and settles that a dot or comma in it is a decimal sign.</summary>
        public required string Units { get; init; }
        public string Each(string figures) => string.Join(' ', figures.Select(c => Number(c - '0')));
    }

    static string Figures(string s, Tongue t)
    {
        s = Phones(s, t);
        s = Dates(s, t);
        // "$.50" is fifty cents, not a dollar sign and a point
        s = Sub(s, $@"({Sign})\s?\.(\d{{1,2}})(?![\d.])", $"${{1}}0{D}${{2}}");
        // half, a quarter
        s = Sub(s, @"(?<![\d/])([123])/([234])(?![\d/]|\s*[-–])", m => m.Value switch { "1/2" => "½", "1/3" => "⅓", "2/3" => "⅔", "1/4" => "¼", "3/4" => "¾", _ => m.Value });
        // 978-3-16: a code, not a range
        s = Sub(s, @"(?<![\d-])\d+(?:-\d+){2,}(?![\d-])", m => m.Value.Replace("-", ", "));
        s = Sub(s, @"(?<![\p{L}\d.,\uE001])\.(\d+)", m => $"{t.Point} {t.Each(m.Groups[1].Value)}");
        // the word before says it's a version, a section: no decimal there
        s = Sub(s, @"(?<=\b(?:v|ver|version|versions|section|chapter|верси[яиюей]+|раздел[ауе]?|пункт[ауе]?|глав[аеыу]|versiya\p{Ll}*|bölmə\p{Ll}*|fəsil|bənd\p{Ll}*)\.?\s?)\d+(?:\.\d+)+(?!\d)", m => string.Join($" {t.Point} ", m.Value.Split('.')), RegexOptions.IgnoreCase);
        // "$1,250" where a comma is the decimal sign can be either: the figures as they stand, then the money
        if (!t.CommaGroups) s = Sub(s, $@"({Sign})\s?(\d{{1,3}}[.,]\d{{3}})(?!\d|[.,]\d)", "$2 $1");
        s = Sub(s, @"(?<!\d)\d+(?:[ \u00A0.,']\d+)*", m => Chain(m, s, t));
        // 500/125 mg
        s = Sub(s, @"(?<=\d{3})/(?=\d{2,}(?!\d|/|\s*=))", ", ");
        return Sums(s.Replace('\u00A0', ' '));
    }

    /// <summary>Figures with separators between them: the longest stretch that is one number, then the next.</summary>
    static string Chain(Match m, string all, Tongue t)
    {
        var g = Regex.Matches(m.Value, @"\d+").Select(x => x.Value).ToList();
        if (g.Count == 1) return m.Value;
        var by = m.Value.Where(c => !char.IsAsciiDigit(c)).ToList();
        int stop = m.Index + m.Length;
        string left = all[Math.Max(0, m.Index - 6)..m.Index], right = all[stop..Math.Min(all.Length, stop + 14)];
        bool money = Regex.IsMatch(left, @"[$€£₽₼₺¥]\s?$"), unit = money || Regex.IsMatch(right, @"^\s?(?:" + t.Units + @")(?![\p{L}\d])", RegexOptions.IgnoreCase);
        // "chapter 5 100 people": the first figure belongs to the word before it. "2 000" can only be one number
        bool loose = !money && by[0] == ' ' && g[1][0] != '0' && LabelRx().IsMatch(all[Math.Max(0, m.Index - 24)..m.Index]);
        // A4 500, CO2 400, COVID-19 500, section 5.2 300: the first figure belongs to what it hangs on, whatever comes next
        loose |= by[0] is ' ' or '\u00A0' or ',' && g[1].Length == 3 && (by[0] != ',' || t.CommaGroups) && (HungRx().IsMatch(all[..m.Index]) || all.AsSpan(0, m.Index).EndsWith($" {t.Point} "));
        // "take 2 500 mg tablets" is two of 500: in English a single space parts thousands only when no amount of something can be meant
        bool Dose(int i) => t.Code == "en" && !money && by[i] is ' ' or '\u00A0' && g[i + 1].Length == 3 && g[i + 1][0] != '0' && (i + 2 >= g.Count || by[i + 1] != by[i])
            && (DoseRx().IsMatch(all[stop..Math.Min(all.Length, stop + 60)]) || TakeRx().IsMatch(all[Math.Max(0, m.Index - 40)..m.Index]));
        var sb = new StringBuilder();
        for (int i = 0; i < g.Count;)
        {
            int to = g.Count - 1;
            string? one = null;
            // after a decimal or a version the next group is another number
            bool alone = i > 0 && by[i - 1] is '.' or ',' && by[Math.Min(i, by.Count - 1)] is ' ' or '\u00A0';
            bool split = i < to && (alone || i == 0 && loose || Dose(i));
            if (split) to = i;
            for (; to > i; to--) if ((one = One(g, by, i, to, i == 0 && money || to == g.Count - 1 && unit, t)) != null) break;
            // 1,250 is no year
            sb.Append(one is { Length: 4 } && t.Code == "en" && !unit && !Regex.IsMatch(left, @"[-–—]\s?$") && !Regex.IsMatch(right, @"^\s?[-–—]") && !one.Contains(D) ? t.Number(long.Parse(one)) : one ?? g[i]);
            i = to + 1;
            if (i < g.Count) sb.Append(by[i - 1] switch { '.' => $" {t.Point} ", ',' => unit && g.Count == 2 ? $" {t.Comma} " : ", ", _ => split || one?.Contains(D) == true ? ", " : " " });
        }
        return sb.ToString();
    }

    static string Sums(string s)
    {
        // 5 - 3 = 2: in a sum it is a minus, not a range or a score, and a slash divides
        s = Sub(s, $@"(?<![\p{{L}}\d\uE001])({N}|\p{{L}})(\s*[-−–+*×÷/]\s*({N}|\p{{L}}(?!\p{{L}})))+(?=\s*=\s*[-−]?[\p{{L}}\d])",
            m => m.Value.Any(char.IsAsciiDigit) ? Sub(Sub(Sub(Sub(m.Value, @"\s*[-−–]\s*", " − "), @"\s*\*\s*", " × "), @"\s*/\s*", " ÷ "), @"\s*\+\s*", " + ") : m.Value);
        return Sub(s, $@"(?<==\s*)({N}) [-–] ({N})(?![\p{{L}}\d\uE001])", m => Value(m.Groups[1].Value) > Value(m.Groups[2].Value) ? $"{m.Groups[1].Value} − {m.Groups[2].Value}" : m.Value);
    }

    /// <summary>A letter, or a word and a hyphen.</summary>
    [GeneratedRegex(@"(?:\p{L}|\p{L}[-‐‑–])(?<!USD|EUR|GBP|AZN|RUB|TRY)$")] private static partial Regex HungRx();
    const string Amounts = @"(?i:mg|mcg|ml|iu|g|tab(?:let)?s?|caps?|capsules?|pills?|doses?|drops?|puffs?|vials?|ampoules?|sachets?)|[µμmkcdn]?g|mcg|[mcdµμ]?l|[kcmdnµμ]?m|IU|iu|units?|[kM]?W|[kM]?Wh|[mk]?V|[mk]?A|mAh|[kMG]?Hz|[KkMGT]B|lbs?|oz|ft|in|yd|k?cal|k?J|sq|°|%|milli\p{L}+|micro\p{L}+|kilo\p{L}+|centi\p{L}+|mega\p{L}+|giga\p{L}+|tera\p{L}+|grams?|grammes?|lit(?:er|re)s?|met(?:er|re)s?|watts?|volts?|ounces?|pounds?|inch(?:es)?|f(?:ee|oo)t|percent|calories|euro|dollar|manat|cent";
    /// <summary>What follows a figure that may be the strength or the size of each: "mg", "-mg", "/125 mg", "to 600 mg".</summary>
    [GeneratedRegex(@"^\s?(?:(?:[/x×+–—-]|to|or|and)\s?[\d.,]+\s?)*[-‐‑]?\s?(?:" + Amounts + @")(?![\p{L}\d])")] private static partial Regex DoseRx();
    [GeneratedRegex(@"(?<!\p{L})(?:tak(?:e|es|en|ing)|took|giv(?:e|es|en|ing)|gave|swallow\p{L}*|inject\p{L}*|administer\p{L}*|prescrib\p{L}*|dos(?:e|es|age)(?: of)?|use)\s(?:(?:only|just|about|up to)\s)?$", RegexOptions.IgnoreCase)] private static partial Regex TakeRx();

    /// <summary>Words a small number follows: what stands after it is another one.</summary>
    [GeneratedRegex(@"(?<!\p{L})(chapter|section|part|phase|stage|step|level|type|class|grade|room|table|figure|fig|page|pages|line|day|week|item|question|volume|no|code|pin|version|глав\p{Ll}*|раздел\p{Ll}*|част[ьи]|этап\p{Ll}*|фаз[аеуы]|шаг\p{Ll}*|уров\p{Ll}*|класс\p{Ll}*|рис|рисун\p{Ll}*|таблиц\p{Ll}*|стр|страниц\p{Ll}*|пункт\p{Ll}*|код|кабинет\p{Ll}*|том[аеу]?|вопрос\p{Ll}*|fəsil|bölmə|hissə|mərhələ|addım|səviyyə|sinif|cədvəl|şəkil|səhifə|otaq|kod|sual|cild)\.?\s$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LabelRx();

    /// <summary>Groups i to j as one number, null when they aren't one or could be two things.</summary>
    static string? One(List<string> g, List<char> by, int i, int j, bool unit, Tongue t)
    {
        char last = by[j - 1];
        // 1,2,3 and 1.2.3 go on: neither has a decimal sign
        if (j < by.Count && by[j] == last && last is '.' or ',' && j < by.Count) return null;
        bool Groups(int a, int b) => g[a].Length is >= 1 and <= 3 && g[a][0] != '0' && Enumerable.Range(a + 1, b - a).All(k => g[k].Length == 3) && Enumerable.Range(a, b - a).All(k => by[k] == by[a]);
        string Whole(int a, int b) => string.Concat(g.Skip(a).Take(b - a + 1));
        int n = j - i;
        if (Groups(i, j))
        {
            bool address = last == '.' && n == 3 && g.Skip(i).Take(4).All(x => int.Parse(x) < 256 && (x == "0" || x[0] != '0'));
            if (last switch { '\u00A0' or '\'' => true, ' ' => true, ',' => t.CommaGroups || n > 1, _ => n > 1 && !address }) return Whole(i, j);
            if (address) return null;
        }
        if (last is not ('.' or ',') || n == 1 && i > 0 && by[i - 1] == last) return null;
        if (n > 1) return by[i] != last && Groups(i, j - 1) && !(last == ',' && t.CommaGroups && g[j].Length == 3) ? Whole(i, j - 1) + D + g[j] : null;
        // one sign only
        bool three = g[j].Length == 3 && g[i].Length <= 3 && g[i] != "0";
        if (last == '.') return t.Code == "en" || unit && !three ? g[i] + D + g[j] : null;
        return t.CommaGroups ? unit && !three ? g[i] + D + g[j] : null : three && unit ? null : g[i] + D + g[j];
    }

    static string Dates(string s, Tongue t)
    {
        static bool Real(int d, int m, int y) => y is >= 1000 and < 3000 && m is > 0 and < 13 && d > 0 && d <= DateTime.DaysInMonth(y, m);
        s = Sub(s, @"(?<![\d./-])(\d{4})([-./])(\d{1,2})\2(\d{1,2})(?!\d|[-./]\d)", m => Int(m.Groups[1].Value) is var y && Int(m.Groups[3].Value) is var mo && Int(m.Groups[4].Value) is var d && Real(d, mo, y) ? t.Date(d, mo, y) : m.Value);
        return Sub(s, @"(?<![\d./-])(\d{1,2})([-./])(\d{1,2})\2(\d{4})(?!\d|[-./]\d)(?:\s?(?:года|г\.)|-?c[iıuü]\s+il(?!\p{L}))?", m =>
        {
            int a = Int(m.Groups[1].Value), b = Int(m.Groups[3].Value), y = Int(m.Groups[4].Value);
            bool dm = Real(a, b, y), md = Real(b, a, y);
            // 03/04/2024 is March in one country and April in the next; with dots the day comes first everywhere
            if (dm && (!md || a == b || m.Groups[2].Value == ".")) return t.Date(a, b, y);
            if (md && !dm) return t.Date(b, a, y);
            return dm ? $"{t.Number(a)}, {t.Number(b)}, {t.Year(y)}" : m.Value;
        });
    }

    static string Phones(string s, Tongue t)
    {
        string Say(Match m)
        {
            var g = Regex.Matches(m.Value, @"\d+").Select(x => x.Value).ToList();
            if (g.Sum(x => x.Length) is < 7 or > 15) return m.Value;
            return (m.Value[0] == '+' ? t.Plus + " " : "") + string.Join(", ", g.Select(x => t.Code == "en" || x[0] == '0' || x.Length > 3 ? t.Each(x) : t.Number(long.Parse(x))));
        }
        const string Free = @"(?<![\p{L}\d.,+-])", End = @"(?!\d|-\d|[.,]\d)";
        s = Sub(s, Free + @"\+\d{1,3}(?:[\s-]?\(?\d{2,4}\)?)(?:[\s-]?\d{2,4}){2,4}" + End, Say);
        s = Sub(s, Free + @"\+\d{9,15}" + End, Say);
        s = Sub(s, Free + @"(?:\d[\s-]?)?\(\d{3,5}\)\s?\d{2,3}(?:[\s-]\d{2,4}){1,2}" + End, Say);
        s = Sub(s, Free + @"(?:8[\s-]\d{3}[\s-]\d{3}[\s-]\d\d[\s-]\d\d|0\d{1,2}[\s-]\d{3}[\s-]\d\d[\s-]\d\d|\d{3}-\d{3}-\d{4}|\d{3}-\d\d-\d\d)" + End, Say);
        return s;
    }

    /// <summary>1–5 as "one to five"; anything falling (a score, 2023-24) or longer is only a pause.</summary>
    static string Ranges(string s, Tongue t) => Sub(s, $@"(?<=\d)\s*[-–—]\s*(?={Sign}\s?\d)", $" {t.To} ") is var r
        ? Sub(r, $@"(?<![\d\uE001])({N})\s*[-–—]\s*({N})(?![\d\uE001])", m => Value(m.Groups[1].Value) < Value(m.Groups[2].Value) ? $"{m.Groups[1].Value} {t.To} {m.Groups[2].Value}" : $"{m.Groups[1].Value}, {m.Groups[2].Value}") : s;

    static decimal Value(string n) => decimal.Parse(n.Replace(D, '.'), System.Globalization.CultureInfo.InvariantCulture);

    // ---- money

    const string Sign = "[$€£₽₼₺¥]";
    /// <summary>In English one, many, a cent, cents; in Russian один, два, пять рублей, its gender and the same for копейки; in Azerbaijani the two names.</summary>
    /// <remarks>What may stand before the figure, "|", more that only comes after it.</remarks>
    static readonly (string Before, string After, string En, string Ru, string Az)[] Coins =
    [
        (@"(?:US)?\$|USD", @"dollars|доллар(?:а|ов)?|dollar", "dollar,dollars,cent,cents", "доллар,доллара,долларов,0,цент,цента,центов,0", "dollar,sent"), ("€|EUR", "euros?|евро|avro", "euro,euros,cent,cents", "евро,евро,евро,0,цент,цента,центов,0", "avro,sent"),
        ("£|GBP", "pounds|фунт(?:а|ов)?|funt", "pound,pounds,penny,pence", "фунт,фунта,фунтов,0,пенс,пенса,пенсов,0", "funt,pens"), ("₽|RUB", @"rubles|рубл(?:ь|я|ей)|руб\.?|р\.|rubl", "ruble,rubles,kopeck,kopecks", "рубль,рубля,рублей,0,копейка,копейки,копеек,1", "rubl,qəpik"),
        ("₼|AZN", "manats?|манат(?:а|ов)?", "manat,manats,qapik,qapiks", "манат,маната,манатов,0,гяпик,гяпика,гяпиков,0", "manat,qəpik"), ("₺|TRY|TL", "liras|лир[аы]?|lirə", "lira,liras,kurus,kurus", "лира,лиры,лир,1,куруш,куруша,курушей,0", "lirə,quruş"), ("¥|JPY", "yen|иен[аы]?", "yen,yen,sen,sen", "иена,иены,иен,1,сен,сена,сенов,0", "yen,sen"),
    ];

    /// <param name="scale">million, млн: a pattern.</param>
    /// <param name="brief">The same for the letters after "$5".</param>
    /// <param name="say">Whole part, two figures of cents or null, everything as a decimal or null, the scale or null, the names.</param>
    static string Money(string s, string scale, string brief, Func<long, int, string?, string?, string[], string> say, Func<(string Before, string After, string En, string Ru, string Az), string> names)
    {
        foreach (var coin in Coins)
        {
            string One(Match m)
            {
                var n = m.Groups["n"].Value.Split(D);
                var sc = m.Groups["sc"].Success ? m.Groups["sc"].Value : null;
                // 1,250.5 or 1.2345 dollars aren't dollars and cents
                bool cents = sc == null && (n.Length == 1 || n[1].Length == 2);
                return say(long.Parse(n[0]), cents && n.Length > 1 ? int.Parse(n[1]) : 0, cents ? null : m.Groups["n"].Value, sc, names(coin).Split(','));
            }
            s = Sub(s, $@"(?<![\p{{L}}$])(?<!\d\s?(?=\p{{L}}))(?:{coin.Before})\s?(?<n>{N})(?:\s?(?<sc>{scale}|{brief}))?(?![\p{{L}}\d\uE001])", One);
            s = Sub(s, $@"(?<![\d\uE001])(?<n>{N})(?:\s?(?<sc>{scale}))?\s?(?:{coin.Before}|{coin.After})(?![\p{{L}}\d])", One);
        }
        return Sub(s, @"(?<![\d\uE001])(\d{1,9})\s?¢", m => say(0, int.Parse(m.Groups[1].Value), null, null, names(Coins[0]).Split(',')));
    }

    /// <summary>Two figures or a figure and a letter never run into one another: what is put in words between them needs its room.</summary>
    static string Apart(string s) => Sub(Sub(s, "(\\d\uE001\\d+)(?=\\p{L})", "$1 "), "(?<=\\p{L})(?=\\d+\uE001)", " ");

    /// <summary>II, XIV as numbers where nothing told more; one letter alone is a letter.</summary>
    static string Romans(string s, string after, Func<long, string> say) => Sub(s, after + RomanRx + @"(?![\p{L}\d'’.]\p{L}|[\p{L}\d])", m => m.Length < 2 ? m.Value : say(Roman(m.Value)));

    /// <summary>Minus signs and ranges, "$5–10 million" as "5 to 10 million $".</summary>
    static string Spans(string s, Tongue t, string scale)
    {
        s = Sub(s, $@"(?<=^|[\s(=])[-−–](?={Sign}?\d)", t.Minus + " ");
        s = Sub(s, $@"({Sign})\s?({N})\s*[-–—]\s*({N}(?:\s?(?:{scale}))?)(?![\p{{L}}\d\uE001])", $"$2 {t.To} $3$1");
        return Ranges(s, t);
    }

    // ---- signs a voice has no sound for

    static readonly string[] Greek = ["alpha|альфа|alfa", "beta|бета|beta", "gamma|гамма|qamma", "delta|дельта|delta", "epsilon|эпсилон|epsilon", "zeta|дзета|zeta", "eta|эта|eta", "theta|тета|teta", "iota|йота|yota", "kappa|каппа|kappa", "lambda|лямбда|lambda", "mu|мю|mü", "nu|ню|nü", "xi|кси|ksi", "omicron|омикрон|omikron", "pi|пи|pi", "rho|ро|ro", "", "sigma|сигма|siqma", "tau|тау|tau", "upsilon|ипсилон|ipsilon", "phi|фи|fi", "chi|хи|xi", "psi|пси|psi", "omega|омега|omeqa"];
    static readonly (string Sign, string Words)[] Signs =
    [
        ("½", "one half|одна вторая|yarım"), ("⅓", "one third|одна третья|üçdə bir"), ("⅔", "two thirds|две третьих|üçdə iki"), ("¼", "one quarter|одна четвёртая|dörddə bir"), ("¾", "three quarters|три четвёртых|dörddə üç"), ("⅛", "one eighth|одна восьмая|səkkizdə bir"),
        ("≤", "at most|не больше|ən çoxu"), ("≥", "at least|не меньше|ən azı"), ("≈", "about|примерно|təxminən"), ("≠", "is not equal to|не равно|bərabər deyil"), ("±", "plus or minus|плюс-минус|üstəgəl-çıx"), ("×", "times|на|vur"), ("÷", "divided by|разделить на|böl"),
        ("²", "squared|в квадрате|kvadrat"), ("³", "cubed|в кубе|kub"), ("%", "percent|процентов|faiz"), ("‰", "per thousand|промилле|promil"),
        ("$", "dollars|долларов|dollar"), ("€", "euros|евро|avro"), ("£", "pounds|фунтов|funt"), ("₽", "rubles|рублей|rubl"), ("₼", "manats|манатов|manat"), ("₺", "liras|лир|lirə"), ("¥", "yen|иен|yen"), ("¢", "cents|центов|sent"), ("−", "minus|минус|minus"),
    ];

    /// <summary>Last of all: what is left of signs gets its word, and what has none at least keeps two words apart.</summary>
    static string Marks(string s, string language)
    {
        int at = language switch { "en" => 0, "ru" => 1, _ => 2 };
        string Word(string words) => " " + words.Split('|')[at] + " ";
        s = s.Replace('µ', 'μ');
        s = Sub(s, @"(?<!\p{IsGreek})[\u0391-\u03A9\u03B1-\u03C9](?!\p{IsGreek})", m => Greek[char.ToLowerInvariant(m.Value[0]) is 'ς' ? 18 : char.ToLowerInvariant(m.Value[0]) - 'α'] is { Length: > 0 } w ? Word(w) : m.Value);
        foreach (var (sign, words) in Signs) if (s.Contains(sign, StringComparison.Ordinal)) s = s.Replace(sign, Word(words));
        s = Sub(s, @"(?<=[\s\d])<(?=[\s\d])", Word("less than|меньше|kiçikdir"));
        s = Sub(s, @"(?<=[\s\d])>(?=[\s\d])", Word("greater than|больше|böyükdür"));
        s = Sub(s, @"(?<=[\p{L}\d]\s?)=(?=\s?[\p{L}\d-])", Word("equals|равно|bərabərdir"));
        s = Sub(s, @"(?<=\p{L}):(?=\p{L})", ", ");
        s = Sub(Sub(s, @"[/\\|_*<>=~^\[\]{}•·→←↔]", " "), " {2,}", " ");
        return Sub(s, @"(?<=\p{L}) (?=[.,;:!?](?:\s|$))", "").Trim();
    }
}
