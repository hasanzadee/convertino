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
        text = Clean(text);
        // the dots of a web address or a file name
        if (language switch { "ru" => "точка", "az" => "nöqtə", "tr" => "nokta", "en" => "dot", _ => null } is { } dot)
            text = Sub(text, @"(?<=(?<![\p{L}\d])[a-zA-Z\d-]{2,})\.(?=[a-z]{2,6}(?![\p{L}\d]))|(?<=\bwww)\.(?=[a-z])", $" {dot} ");
        return language switch { "ru" => Ru(text), "az" => Az(text), "tr" => Tr(text), "en" => En(text), _ => text };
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
                _ when char.IsWhiteSpace(c) => ' ',
                _ when char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.Control => '\0',
                _ when char.IsDigit(c) && c > '9' => (char)('0' + (int)char.GetNumericValue(c)),
                _ => c,
            });
        return sb.Replace("\0", "").Replace("…", "...").ToString();
    }

    static string Sub(string s, Regex rx, Func<Match, string> f) => rx.Replace(s, new MatchEvaluator(f));
    static string Sub(string s, string rx, string to) => Regex.Replace(s, rx, to, RegexOptions.CultureInvariant);
    static string Sub(string s, string rx, Func<Match, string> f) => Regex.Replace(s, rx, new MatchEvaluator(f), RegexOptions.CultureInvariant);
    static int Int(string s) => int.Parse(s, CultureInfo.InvariantCulture);

    /// <summary>1 250 000, 1.250.000 or 1,250,000 as one number.</summary>
    static string Ungroup(string s, string by) => Sub(s, $@"(?<![\d.,])\d{{1,3}}(?:[{by}]\d{{3}})+(?![\d]|[.,]\d)", m => string.Concat(m.Value.Where(char.IsAsciiDigit)));

    /// <summary>Whatever digits are left: a number, or digit by digit where it is a code, a telephone, too long.</summary>
    static string Digits(string s, Func<long, string> say) => Sub(s, @"(?<=[\p{L}])(?=\d)|(?<=\d)(?=\p{L})", " ") is var t
        ? Sub(t, @"\d+", m => m.Length > 15 || m.Length > 1 && m.Value[0] == '0' ? string.Join(' ', m.Value.Select(c => say(c - '0'))) : say(long.Parse(m.Value, CultureInfo.InvariantCulture))) : s;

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
        (@"\bт\.\s?е\.", "то есть"), (@"\bт\.\s?к\.", "так как"), (@"\bт\.\s?н\.", "так называемый"), (@"\bи\s+т\.\s?д\.", "и так далее"), (@"\bи\s+т\.\s?п\.", "и тому подобное"), (@"\bи\s+др\.", "и другие"), (@"\bи\s+пр\.", "и прочее"),
        (@"\bдо н\.\s?э\.", "до нашей эры"), (@"\bн\.\s?э\.", "нашей эры"), (@"\bнапр\.", "например"), (@"\bим\.(?=\s)", "имени"), (@"\bул\.(?=\s)", "улица"), (@"\bпр-т\b", "проспект"), (@"\bрис\.(?=\s*\d)", "рисунок"), (@"\bстр\.(?=\s*\d)", "страница"), (@"\bс\.(?=\s*\d)", "страница"),
        (@"\bгл\.(?=\s*\d)", "глава"), (@"\bп\.(?=\s*\d)", "пункт"), (@"\bсм\.(?=\s+\p{L})", "смотри"), (@"\bг\.(?=\s+[А-ЯЁ])", "город"), (@"№\s*", "номер "), (@"§\s*", "параграф "), (@"&", " и "),
    ];
    static readonly (string Rx, string One, string Two, string Five, int G)[] RuUnits =
    [
        ("%", "процент", "процента", "процентов", 0), ("₽|руб\\.?|р\\.", "рубль", "рубля", "рублей", 0), (@"\$", "доллар", "доллара", "долларов", 0), ("€", "евро", "евро", "евро", 0), ("₼", "манат", "маната", "манатов", 0), ("коп\\.", "копейка", "копейки", "копеек", 1),
        ("км/ч", "километр в час", "километра в час", "километров в час", 0), ("км", "километр", "километра", "километров", 0), ("см", "сантиметр", "сантиметра", "сантиметров", 0), ("мм", "миллиметр", "миллиметра", "миллиметров", 0), ("м²|кв\\. ?м", "квадратный метр", "квадратных метра", "квадратных метров", 0), ("м", "метр", "метра", "метров", 0),
        ("кг", "килограмм", "килограмма", "килограммов", 0), ("г(?!\\.)", "грамм", "грамма", "граммов", 0), ("л", "литр", "литра", "литров", 0), ("мин\\.?", "минута", "минуты", "минут", 1), ("сек\\.?", "секунда", "секунды", "секунд", 1), ("ч\\.?", "час", "часа", "часов", 0), ("°C|°С", "градус", "градуса", "градусов", 0), ("°", "градус", "градуса", "градусов", 0),
        ("тыс\\.", "тысяча", "тысячи", "тысяч", 1), ("млн\\.?", "миллион", "миллиона", "миллионов", 0), ("млрд\\.?", "миллиард", "миллиарда", "миллиардов", 0), ("ГБ", "гигабайт", "гигабайта", "гигабайт", 0), ("МБ", "мегабайт", "мегабайта", "мегабайт", 0),
    ];

    static string Ru(string s)
    {
        s = Ungroup(s, @" .\u00A0");
        s = Sub(s, @"(?<![\d.])(\d{1,2})\.(\d{1,2})\.(\d{4})(?![\d.]\d)", m => Int(m.Groups[1].Value) is > 0 and < 32 and var d && Int(m.Groups[2].Value) is > 0 and < 13 and var mo ? $"{RuOrdinal(d, "ого")} {RuMonths[mo - 1]} {RuOrdinal(Int(m.Groups[3].Value), "ого")} года" : m.Value);
        s = Sub(s, $@"(?<!\d)(\d{{1,2}})\s+({string.Join('|', RuMonths)})(?:\s+(\d{{4}})(?!\d)(?:\s*(?:года|г\.))?)?", m => $"{RuOrdinal(Int(m.Groups[1].Value), "ого")} {m.Groups[2].Value}" + (m.Groups[3].Success ? $" {RuOrdinal(Int(m.Groups[3].Value), "ого")} года" : ""));
        s = Sub(s, @"(?<!\d)([01]?\d|2[0-3]):([0-5]\d)(?!\d|:)", m => $"{RuNumber(Int(m.Groups[1].Value))} {(m.Groups[2].Value == "00" ? "ноль ноль" : (m.Groups[2].Value[0] == '0' ? "ноль " : "") + RuNumber(Int(m.Groups[2].Value)))}");
        // years and centuries
        s = Sub(s, @"(?<!\d)(\d{3,4})\s*[-–—]\s*(\d{3,4})\s*гг\.", m => $"{RuOrdinal(Int(m.Groups[1].Value), "ый")} — {RuOrdinal(Int(m.Groups[2].Value), "ый")} годы");
        s = Sub(s, @"(?<=\b[Вв]о?\s)(\d{3,4})\s*г\.", m => RuOrdinal(Int(m.Groups[1].Value), "ом") + " году");
        s = Sub(s, @"(?<!\d)(\d{3,4})\s*г\.", m => RuOrdinal(Int(m.Groups[1].Value), "ый") + " год");
        s = Sub(s, @"(?<![\d,.])(\d{3,4})\s+(год[ауе]?|годом|годов)\b", m => RuOrdinal(Int(m.Groups[1].Value), m.Groups[2].Value switch { "год" => "ый", "года" => "ого", "году" => "ом", "годом" => "ым", "годов" => "ых", _ => "ом" }) + " " + m.Groups[2].Value);
        s = Sub(s, RomanRx + @"(\s*[-–—]\s*(X{0,3}(?:IX|IV|V?I{0,3})))?\s*(веками|веков|веках|века|веке|веку|век|вв\.|в\.|столети[еяю])", m =>
        {
            if (m.Groups[1].Length == 0) return m.Value;
            var (w, e) = m.Groups[4].Value switch { "век" => ("век", "ый"), "века" => ("века", "ого"), "веке" => ("веке", "ом"), "веку" => ("веку", "ому"), "в." => ("век", "ый"), "вв." => ("века", "ый"), "столетие" => ("столетие", "ое"), "столетия" => ("столетия", "ого"), "столетию" => ("столетию", "ому"), var x => (x, "ых") };
            return RuOrdinal(Roman(m.Groups[1].Value), e) + (m.Groups[3].Length > 0 ? " — " + RuOrdinal(Roman(m.Groups[3].Value), e) : "") + " " + w;
        });
        s = Sub(s, @"(?<=\p{Lu}\p{Ll}+\s)" + RomanRx + @"(?![\p{L}\d])", m => m.Length == 0 ? "" : RuOrdinal(Roman(m.Value), "ый"));
        // 5-й, 21-го, 90-х
        s = Sub(s, @"(?<!\d)(\d{1,6})-(ый|ой|ий|й|его|ого|го|ому|му|ем|ом|м|ое|е|ая|я|ую|ю|ых|х|ым|ые)\b", m => RuOrdinal(long.Parse(m.Groups[1].Value), m.Groups[2].Value switch
        { "ый" or "ой" or "ий" or "й" => "ый", "его" or "ого" or "го" => "ого", "ому" or "му" => "ому", "ем" or "ом" or "м" => "ом", "ое" or "е" => "ое", "ая" or "я" => "ая", "ую" or "ю" => "ую", "ых" or "х" => "ых", "ым" => "ым", _ => "ые" }));
        foreach (var (rx, to) in RuShort) s = Sub(s, rx, to);
        s = Sub(s, @"([$€₽₼])\s*(\d+(?:[.,]\d+)?)", "$2 $1");
        s = Sub(s, @"(?<=^|[\s(])[-−](?=\d)", "минус ");
        foreach (var (rx, one, two, five, g) in RuUnits)
            s = Sub(s, $@"(?<![\d,.])(\d{{1,15}})(?:([.,])(\d{{1,3}}))?\s*(?:{rx})(?![\p{{L}}\d])", m => m.Groups[3].Success ? $"{RuDecimal(m.Groups[1].Value, m.Groups[3].Value)} {two}" : $"{RuNumber(long.Parse(m.Groups[1].Value), g)} {RuForm(long.Parse(m.Groups[1].Value), one, two, five)}");
        s = Sub(s, @"(?<![\d,.])(\d{1,15})[,.](\d{1,3})(?![\d]|[.,]\d)", m => RuDecimal(m.Groups[1].Value, m.Groups[2].Value));
        s = Sub(s, @"(?<=\d)\s*[-–—]\s*(?=\d)", " — ");
        // две книги, but два дома: the noun shows which
        s = Sub(s, @"(?<![\d,.])(\d{1,15})(\s+)(\p{Ll}+)", m => long.Parse(m.Groups[1].Value) is var n && n % 100 is not (11 or 12) && (n % 10 == 2 && m.Groups[3].Value[^1] is 'ы' or 'и' && n % 10 == 2 ? 1 : n % 10 == 1 ? m.Groups[3].Value[^1] switch { 'а' or 'я' => 1, 'о' or 'е' => 2, _ => 0 } : 0) is var g and > 0
            ? RuNumber(n, g) + m.Groups[2].Value + m.Groups[3].Value : m.Value);
        s = Digits(s, n => RuNumber(n));
        return Sub(RuLatin(s), @"\s*\+\s*", " плюс ");
    }

    static string RuDecimal(string whole, string part)
    {
        long w = long.Parse(whole), p = long.Parse(part);
        var of = part.Length switch { 1 => ("десятая", "десятых"), 2 => ("сотая", "сотых"), _ => ("тысячная", "тысячных") };
        return $"{RuNumber(w, 1)} {(w % 10 == 1 && w % 100 != 11 ? "целая" : "целых")} {RuNumber(p, 1)} {(p % 10 == 1 && p % 100 != 11 ? of.Item1 : of.Item2)}";
    }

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

    // ---- Azerbaijani and Turkish: numbers are built the same way, endings follow the last vowel

    sealed record Turkic(string Zero, string[] Ones, string[] Tens, string Hundred, string Thousand, string Million, string Billion, string Trillion, string[] Months)
    {
        public string Number(long n)
        {
            if (n == 0) return Zero;
            var w = new List<string>();
            foreach (var (size, name) in new[] { (1_000_000_000_000L, Trillion), (1_000_000_000L, Billion), (1_000_000L, Million), (1000L, Thousand) })
                if (n / size is var q and > 0) { if (q > 1 || size > 1000) w.Add(Number(q)); w.Add(name); n %= size; }
            if (n >= 100) { if (n >= 200) w.Add(Ones[n / 100]); w.Add(Hundred); n %= 100; }
            if (n >= 10) { w.Add(Tens[n / 10]); n %= 10; }
            if (n > 0) w.Add(Ones[n]);
            return string.Join(' ', w);
        }

        public string Ordinal(long n)
        {
            var w = Number(n);
            char last = w.Last(c => "aıoueəiöü".Contains(c)), v = last switch { 'a' or 'ı' => 'ı', 'o' or 'u' => 'u', 'ö' or 'ü' => 'ü', _ => 'i' };
            if (w.EndsWith("dört", StringComparison.Ordinal)) w = w[..^1] + "d";
            return w + ("aıoueəiöü".Contains(w[^1]) ? $"nc{v}" : $"{v}nc{v}");
        }
    }

    static readonly Turkic Azeri = new("sıfır", ["", "bir", "iki", "üç", "dörd", "beş", "altı", "yeddi", "səkkiz", "doqquz"], ["", "on", "iyirmi", "otuz", "qırx", "əlli", "altmış", "yetmiş", "səksən", "doxsan"], "yüz", "min", "milyon", "milyard", "trilyon",
        ["yanvar", "fevral", "mart", "aprel", "may", "iyun", "iyul", "avqust", "sentyabr", "oktyabr", "noyabr", "dekabr"]);
    static readonly Turkic Turkish = new("sıfır", ["", "bir", "iki", "üç", "dört", "beş", "altı", "yedi", "sekiz", "dokuz"], ["", "on", "yirmi", "otuz", "kırk", "elli", "altmış", "yetmiş", "seksen", "doksan"], "yüz", "bin", "milyon", "milyar", "trilyon",
        ["ocak", "şubat", "mart", "nisan", "mayıs", "haziran", "temmuz", "ağustos", "eylül", "ekim", "kasım", "aralık"]);

    static readonly (string, string)[] AzShort =
    [
        (@"\bvə s\.", "və sair"), (@"\bməs\.", "məsələn"), (@"\bY\.?e\.ə\.|\be\.ə\.", "eramızdan əvvəl"), (@"\bb\.e\.", "bizim eranın"), (@"\bm\.(?=\s*\d)", "maddə"), (@"\bsəh\.", "səhifə"), (@"№\s*", "nömrə "), (@"&", " və "),
        (@"(?<=\d)\s*km/saat\b", " kilometr saatda"), (@"(?<=\d)\s*km\b", " kilometr"), (@"(?<=\d)\s*sm\b", " santimetr"), (@"(?<=\d)\s*mm\b", " millimetr"), (@"(?<=\d)\s*m²", " kvadratmetr"), (@"(?<=\d)\s*m\b(?!\.)", " metr"), (@"(?<=\d)\s*kq\b", " kiloqram"), (@"(?<=\d)\s*q\b", " qram"),
        (@"(?<=\d)\s*°C|(?<=\d)\s*°", " dərəcə"), (@"(?<=\d)\s*(?:₼|AZN\b)", " manat"), (@"(?<=\d)\s*\$", " dollar"), (@"(?<=\d)\s*€", " avro"), (@"(?<=\d)\s*%", " faiz"), (@"(?<=\d)\s*mln\.?", " milyon"), (@"(?<=\d)\s*mlrd\.?", " milyard"),
    ];

    static string Az(string s)
    {
        s = Ungroup(s, @" .\u00A0");
        s = Sub(s, @"([$€₼])\s*(\d+(?:[.,]\d+)?)", "$2 $1");
        s = Sub(s, @"(?<![\d.])(\d{1,2})\.(\d{1,2})\.(\d{4})(?![\d.]\d)", m => Int(m.Groups[2].Value) is > 0 and < 13 and var mo && Int(m.Groups[1].Value) is > 0 and < 32 and var d ? $"{Azeri.Number(d)} {Azeri.Months[mo - 1]} {Azeri.Ordinal(Int(m.Groups[3].Value))} il" : m.Value);
        s = Sub(s, @"(?<!\d)([01]?\d|2[0-3]):([0-5]\d)(?!\d|:)", m => Azeri.Number(Int(m.Groups[1].Value)) + (m.Groups[2].Value == "00" ? " tamam" : " " + (m.Groups[2].Value[0] == '0' ? "sıfır " : "") + Azeri.Number(Int(m.Groups[2].Value))));
        s = Sub(s, @"(?<!\d)(\d{1,9})\s*-\s*(?:[iıuü]?nc[iıuü]|c[iıuü])(?=\P{L}|$)", m => Azeri.Ordinal(long.Parse(m.Groups[1].Value)));
        s = Sub(s, RomanRx + @"(?=\s+(?:əsr|fəsil|Şah|bölmə|sinif))", m => m.Length == 0 ? "" : Azeri.Ordinal(Roman(m.Value)));
        foreach (var (rx, to) in AzShort) s = Sub(s, rx, to);
        s = Sub(s, @"(?<![\d,.])(\d{1,15}),(\d{1,3})(?![\d]|[.,]\d)", m => $"{Azeri.Number(long.Parse(m.Groups[1].Value))} tam {(m.Groups[2].Length switch { 1 => "onda", 2 => "yüzdə", _ => "mində" })} {Azeri.Number(long.Parse(m.Groups[2].Value))}");
        s = Sub(s, @"(?<=^|[\s(])[-−](?=\d)", "mənfi ");
        s = Sub(s, @"(?<=\d)\s*[-–—]\s*(?=\d)", " — ");
        s = Sub(s, @"(?<!\d)(\d{1,15})-(?=\p{Ll}{1,6}\b)", m => Azeri.Number(long.Parse(m.Groups[1].Value)));   // 5-də, 2024-dən
        // 14:30-da: the ending joins the word
        return Sub(Digits(s, Azeri.Number), @"(?<=\p{L})-(?=(?:d[aə]n?|[ny]?[aəıiuü]n?)(?!\p{L}))", "");
    }

    static readonly (string, string)[] TrShort =
    [
        (@"\bDr\.", "Doktor"), (@"\bProf\.", "Profesör"), (@"\bDoç\.", "Doçent"), (@"\bAv\.", "Avukat"), (@"\bSn\.", "Sayın"), (@"\bvb\.", "ve benzeri"), (@"\bvs\.", "vesaire"), (@"\bvd\.", "ve diğerleri"), (@"\börn\.", "örneğin"), (@"\b[Bb]kz\.", "bakınız"), (@"\bNo\.?(?=\s*\d)", "numara"), (@"\byy\.", "yüzyıl"), (@"\bMÖ\b|\bM\.\s?Ö\.", "milattan önce"), (@"\bMS(?=\s*\d)|\bM\.\s?S\.(?=\s*\d)", "milattan sonra"), (@"&", " ve "),
        (@"(?<=\d)\s*km/s(?:a)?\b", " kilometre saatte"), (@"(?<=\d)\s*km²", " kilometrekare"), (@"(?<=\d)\s*m²", " metrekare"), (@"(?<=\d)\s*km\b", " kilometre"), (@"(?<=\d)\s*cm\b", " santimetre"), (@"(?<=\d)\s*mm\b", " milimetre"), (@"(?<=\d)\s*m\b", " metre"), (@"(?<=\d)\s*kg\b", " kilogram"), (@"(?<=\d)\s*gr?\b", " gram"),
        (@"(?<=\d)\s*(?:TL\b|₺)", " lira"), (@"(?<=\d)\s*dk\b\.?", " dakika"), (@"(?<=\d)\s*sn\b\.?", " saniye"), (@"(?<=\d)\s*°C|(?<=\d)\s*°", " derece"), (@"(?<=\d)\s*\$", " dolar"), (@"(?<=\d)\s*€", " avro"),
    ];

    static string Tr(string s)
    {
        s = Ungroup(s, @" .\u00A0");
        s = Sub(s, @"([$€₺])\s*(\d+(?:[.,]\d+)?)", "$2 $1");
        s = Sub(s, @"%\s*(\d+)|(\d+)\s*%", "yüzde $1$2");
        s = Sub(s, @"(?<![\d.])(\d{1,2})[./](\d{1,2})[./](\d{4})(?![\d.]\d)", m => Int(m.Groups[2].Value) is > 0 and < 13 and var mo && Int(m.Groups[1].Value) is > 0 and < 32 and var d ? $"{Turkish.Number(d)} {Turkish.Months[mo - 1]} {Turkish.Number(Int(m.Groups[3].Value))}" : m.Value);
        s = Sub(s, @"(?<!\d)([01]?\d|2[0-3])[:.]([0-5]\d)(?!\d|[.:,]\d)(?=['\s]|$)", m => Turkish.Number(Int(m.Groups[1].Value)) + (m.Groups[2].Value == "00" ? "" : " " + (m.Groups[2].Value[0] == '0' ? "sıfır " : "") + Turkish.Number(Int(m.Groups[2].Value))));
        foreach (var (rx, to) in TrShort) s = Sub(s, rx, to);
        s = Sub(s, RomanRx + @"\.(?=\s+\p{L})", m => m.Groups[1].Length == 0 ? m.Value : Turkish.Ordinal(Roman(m.Groups[1].Value)));
        s = Sub(s, @"(?<![\d.,])(\d{1,2})\.(?=\s+\p{L})", m => Turkish.Ordinal(Int(m.Groups[1].Value)));
        s = Sub(s, @"(?<![\d,.])(\d{1,15}),(\d{1,6})(?![\d]|[.,]\d)", m => $"{Turkish.Number(long.Parse(m.Groups[1].Value))} virgül {string.Concat(m.Groups[2].Value.TakeWhile(c => c == '0').Select(_ => "sıfır "))}{(m.Groups[2].Value.Trim('0').Length > 0 ? Turkish.Number(long.Parse(m.Groups[2].Value)) : "")}");
        s = Sub(s, @"(?<=^|[\s(])[-−](?=\d)", "eksi ");
        s = Sub(s, @"(?<=\d)\s*[-–—]\s*(?=\d)", ", ");
        s = Digits(Sub(s, @"(?<=\d)'(?=\p{L})", "\u0001"), Turkish.Number);
        s = Sub(s, "dört\u0001(?=[aeıioöuü])", "dörd").Replace("\u0001", "");
        s = Sub(s, @"(?<!\p{L})\p{Lu}{2,5}(?!\p{Lu}|\p{Ll})", m => m.Value.Count(c => "AEIİOÖUÜ".Contains(c)) >= 2 ? m.Value : string.Join(' ', m.Value.Select(c => c switch { 'A' or 'E' or 'I' or 'İ' or 'O' or 'Ö' or 'U' or 'Ü' => c.ToString(), 'K' => "ka", 'Ğ' => "yumuşak ge", 'X' => "iks", _ => c + "e" })));
        return s.Replace("'", "");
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
        ("%", "percent", "percent"), ("km/h", "kilometer per hour", "kilometers per hour"), ("mph", "mile per hour", "miles per hour"), ("km", "kilometer", "kilometers"), ("cm", "centimeter", "centimeters"), ("mm", "millimeter", "millimeters"), ("m", "meter", "meters"), ("kg", "kilogram", "kilograms"), ("g", "gram", "grams"), ("lbs?", "pound", "pounds"), ("ft", "foot", "feet"), ("°C", "degree Celsius", "degrees Celsius"), ("°F", "degree Fahrenheit", "degrees Fahrenheit"), ("°", "degree", "degrees"), ("GB", "gigabyte", "gigabytes"), ("MB", "megabyte", "megabytes"), ("KB", "kilobyte", "kilobytes"), ("min", "minute", "minutes"), ("sec", "second", "seconds"), ("hrs?", "hour", "hours"),
    ];
    const string EnMonths = "January|February|March|April|May|June|July|August|September|October|November|December";

    static string En(string s)
    {
        s = Ungroup(s, ",");
        s = Sub(s, $@"\b({EnMonths})\s+(\d{{1,2}})(?:st|nd|rd|th)?(?:,?\s+(\d{{4}}))?(?!\d)", m => $"{m.Groups[1].Value} {EnOrdinal(Int(m.Groups[2].Value))}" + (m.Groups[3].Success ? ", " + EnYear(Int(m.Groups[3].Value)) : ""));
        s = Sub(s, $@"(?<!\d)(\d{{1,2}})(?:st|nd|rd|th)?\s+({EnMonths})(?:,?\s+(\d{{4}}))?(?!\d)", m => $"the {EnOrdinal(Int(m.Groups[1].Value))} of {m.Groups[2].Value}" + (m.Groups[3].Success ? ", " + EnYear(Int(m.Groups[3].Value)) : ""));
        s = Sub(s, @"\bthe the\b", "the");
        s = Sub(s, @"(?<!\d)([01]?\d|2[0-3]):([0-5]\d)(?!\d|:)(\s*[ap]\.?m\.?(?!\p{L}))?", m => EnNumber(Int(m.Groups[1].Value)) + (m.Groups[2].Value == "00" ? m.Groups[3].Success ? "" : " o'clock" : m.Groups[2].Value[0] == '0' ? " oh " + EnNumber(Int(m.Groups[2].Value)) : " " + EnNumber(Int(m.Groups[2].Value))) + (m.Groups[3].Success ? m.Groups[3].Value.Contains('a') ? " AM" : " PM" : ""));
        foreach (var (rx, to) in EnShort) s = Sub(s, rx, to);
        s = Sub(s, @"([$£€])\s*(\d{1,15})(?:\.(\d{2}))?(?!\d)(\s+(?:thousand|million|billion|trillion))?", m =>
        {
            var (unit, cent) = m.Groups[1].Value switch { "$" => ("dollar", "cent"), "£" => ("pound", "penny"), _ => ("euro", "cent") };
            long n = long.Parse(m.Groups[2].Value), c = m.Groups[3].Success ? Int(m.Groups[3].Value) : 0;
            return $"{EnNumber(n)}{m.Groups[4].Value} {unit}{(n == 1 && !m.Groups[4].Success ? "" : "s")}" + (c > 0 ? $" and {EnNumber(c)} {(c == 1 ? cent : cent == "penny" ? "pence" : cent + "s")}" : "");
        });
        s = Sub(s, @"(?<=^|[\s(])[-−](?=\d)", "minus ");
        foreach (var (rx, one, many) in EnUnits)
            s = Sub(s, $@"(?<![\d,.])(\d{{1,15}}(?:\.\d+)?)\s*(?:{rx})(?![\p{{L}}\d])", m => $"{m.Groups[1].Value} {(m.Groups[1].Value == "1" ? one : many)}");
        s = Sub(s, @"(?<![\d,.])(\d{1,15})\.(\d{1,15})(?![\d]|[.,]\d)", m => $"{EnNumber(long.Parse(m.Groups[1].Value))} point {string.Join(' ', m.Groups[2].Value.Select(c => EnOnes[c - '0']))}");
        s = Sub(s, @"(?<!\d)(\d{1,9})(?:st|nd|rd|th)\b", m => EnOrdinal(long.Parse(m.Groups[1].Value)));
        s = Sub(s, @"(?<!\d)((?:1[1-9]|20)\d)0s\b", m => EnYear(Int(m.Groups[1].Value) * 10) is var y && y[^1] == 'y' ? y[..^1] + "ies" : y + "s");
        s = Sub(s, @"(?<=\d)\s*[-–—]\s*(?=\d)", " to ");
        s = Sub(s, @"(?<![\d.,\p{L}])(1[1-9]\d\d|20[1-9]\d)(?![\d\p{L}]|[.,]\d)", m => EnYear(Int(m.Value)));
        return Digits(s, EnNumber);
    }
}
