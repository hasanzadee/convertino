using System.Globalization;
using System.Text.RegularExpressions;

namespace Convertino.Services;

// is the answer in what it quotes? That a quote stands in the file says nothing about the sentence above it: a model backs "6 months" with "2 months"
public static partial class Asking
{
    static Regex Ask(string s) => new(s, RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // everything here is matched against text folded by DoWords.Fold: small letters, without the dots and tails of Turkish and Azerbaijani
    static readonly string[] Month =
    [
        "jan(uary)?|январ[а-я]*|yanvar[a-z]*|ocak[a-z]*|ocag[a-z]*", "feb(ruary)?|феврал[а-я]*|fevral[a-z]*|subat[a-z]*", "mar(ch)?|март[а-я]*|mart[a-z]*", "apr(il)?|апрел[а-я]*|aprel[a-z]*|nisan[a-z]*",
        "may[a-z]*|ма[йяе]|маем", "june?|июн[а-я]*|iyun[a-z]*|haziran[a-z]*", "july?|июл[а-я]*|iyul[a-z]*|temmuz[a-z]*", "aug(ust)?|август[а-я]*|avqust[a-z]*|agustos[a-z]*",
        "sep(t|tember)?|сентябр[а-я]*|sentyabr[a-z]*|eylul[a-z]*", "oct(ober)?|октябр[а-я]*|oktyabr[a-z]*|ekim[a-z]*", "nov(ember)?|ноябр[а-я]*|noyabr[a-z]*|kasim[a-z]*", "dec(ember)?|декабр[а-я]*|dekabr[a-z]*|aralik[a-z]*|aralig[a-z]*",
    ];
    static readonly string AnyMonth = string.Join('|', Month.Select((m, i) => $"(?<m{i + 1}>{m})"));
    static readonly Regex Named = Ask($@"(?<![\p{{L}}\d])(?:(?<d>\d{{1,2}})(?:st|nd|rd|th|-?го|-?е)?\s*(?:of\s+)?(?:{AnyMonth})\.?(?![\p{{L}}])(?:,?\s*(?<y>\d{{4}}))?|(?:{AnyMonth})\.?\s+(?:(?<d>\d{{1,2}})(?:st|nd|rd|th)?(?!\d)(?:,?\s*(?<y>\d{{4}}))?|(?<y>\d{{4}})))"),
        Digital = Ask(@"(?<![\d.,/-])(?:(?<y>\d{4})(?<s>[-./])(?<m>\d{1,2})\k<s>(?<d>\d{1,2})|(?<a>\d{1,2})(?<s>[-./])(?<b>\d{1,2})\k<s>(?<y>\d{4}|\d{2}))(?![\d/-]|[.,]\d)");

    static readonly (string Unit, string Is)[] Units =
    [
        ("%", @"%|percent[a-z]*|per\s+cent|процент[а-я]*|проц|faiz[a-z]*|yuzde"), ("day", @"days?|дн[яеюёй][а-я]*|дни|день|сут[а-я]*|gun(?!es)[a-z]*"), ("week", @"weeks?|недел[а-я]*|hefte[a-z]*|hafta[a-z]*"),
        ("month", @"months?|месяц[а-я]*|мес|ay(?:lik|liq|a|i|in|da|dan|dir)?"), ("year", @"years?|год[а-я]*|лет|il(?:lik|e|i|in|de|den|dir)?|yil[a-z]*"), ("hour", @"hours?|час[а-я]*|saat[a-z]*"), ("minute", @"minutes?|mins?|минут[а-я]*|deqiqe[a-z]*|dakika[a-z]*"),
    ];
    static readonly Regex UnitRx = Ask(@"\G[\s-]*(?:(?:calendar|business|working|full|consecutive|календарн[а-я]*|рабоч[а-я]*|полн[а-я]*|teqvim|is|takvim|tam)\s+){0,2}(?:" + string.Join('|', Units.Select((u, i) => $"(?<u{i}>{u.Is})")) + @")(?![\p{L}])"),
        Before = Ask(@"(?:%|yuzde)\s?$");

    static readonly (int N, string Is)[] Spelt =
    [
        (1, "one|од(?:ин|на|но|ного|ной|ну)|bir"), (2, "two|дв[ауе]х?|iki"), (3, "three|тр(?:и|ех)|uc"), (4, "four|четыр[а-я]*|dord|dort"), (5, "five|пят[ьи]|bes"), (6, "six|шест[ьи]|alti"), (7, "seven|сем[ьи]|yeddi|yedi"), (8, "eight|вос[еь]м[ьи]|sekkiz|sekiz"),
        (9, "nine|девят[ьи]|doqquz|dokuz"), (10, "ten|десят[ьи]|on"), (12, "twelve|двенадцат[ьи]|on\\s?iki"), (14, "fourteen|четырнадцат[ьи]|on\\s?dord|on\\s?dort"), (15, "fifteen|пятнадцат[ьи]|on\\s?bes"), (20, "twenty|двадцат[ьи]|iyirmi|yirmi"), (21, "twenty[\\s-]one"),
        (30, "thirty|тридцат[ьи]|otuz"), (60, "sixty|шест[ьи]десят[и]?|altmis"), (90, "ninety|девяност[оа]|doxsan|doksan"),
    ];
    // only before a unit: "one of the parties" is no number, and "on" is a word of its own in English
    static readonly Regex SpeltRx = Ask(@"(?<![\p{L}])(?:" + string.Join('|', Spelt.OrderByDescending(s => s.N is > 10 and < 20 or 21 or 60).Select(s => $"(?<n{s.N}>{s.Is})")) + @")(?=\s*\(?\d*\)?[\s-]+(?:(?:calendar|business|working|full|календарн[а-я]*|рабоч[а-я]*|полн[а-я]*|teqvim|is|takvim)\s+){0,2}(?:" + string.Join('|', Units.Select(u => u.Is)) + @")(?![\p{L}]))"),
        Digits = Ask(@"(?<![\d])\d{1,3}(?:[ \u00A0\u202F']\d{3})+(?!\d)(?:[.,]\d+)?|\d+(?:[.,]\d+)*"), Many = Ask(@"\G\s*(?<k>thousand|тыс[а-я]*|min|bin|mln|million[a-z]*|миллион[а-я]*|млн|milyon[a-z]*)(?![\p{L}])"),
        Listed = Ask(@"(?m)^\s*\d{1,2}[.)]\s+(?=\p{L})");
    static readonly (string Code, Regex Is)[] Coins = [("USD", Ask(@"\$|\busd\b|dollar|доллар")), ("EUR", Ask(@"€|\beur\b|euro|\bевро|avro")), ("GBP", Ask(@"£|\bgbp\b|pound|фунт")), ("AZN", Ask(@"₼|\bazn\b|manat|манат")), ("TRY", Ask(@"₺|\btl\b|\btry\b|\blira|\bлир")), ("RUB", Ask(@"₽|\brub\b|\bруб|rubl"))];

    readonly record struct Fact(string Raw, double Value, string Unit);
    readonly record struct Day(string Raw, int D, int M, int Y, bool Unsure);

    /// <summary>The numbers and dates of a text; dates are taken out first, so that "12 May" isn't also a twelve.</summary>
    static (List<Fact> Numbers, List<Day> Days) Facts(string text)
    {
        var s = Listed.Replace(DoWords.Fold(text), "\n");
        var days = new List<Day>();
        static int I(Group g) => g.Success ? int.Parse(g.Value, CultureInfo.InvariantCulture) : 0;
        static int Full(Group g) => I(g) is var y && g.Length == 2 ? 2000 + y : y;
        s = Digital.Replace(s, m =>
        {
            var year = Full(m.Groups["y"]);
            int a = I(m.Groups["a"]), b = I(m.Groups["b"]);
            var d = m.Groups["m"].Success ? new Day(m.Value, I(m.Groups["d"]), I(m.Groups["m"]), year, false) : a > 12 || m.Groups["s"].Value == "." ? new Day(m.Value, a, b, year, false) : b > 12 ? new Day(m.Value, b, a, year, false) : new Day(m.Value, a, b, year, a != b);
            if (d.M is < 1 or > 12 || d.D is < 1 or > 31) return m.Value;
            days.Add(d);
            return " ; ";
        });
        s = Named.Replace(s, m => { days.Add(new(m.Value, I(m.Groups["d"]), Enumerable.Range(1, 12).First(i => m.Groups["m" + i].Success), I(m.Groups["y"]), false)); return " ; "; });
        var all = new List<Fact>();
        string Unit(int at) => UnitRx.Match(s, at) is { Success: true } u ? Units[Enumerable.Range(0, Units.Length).First(i => u.Groups["u" + i].Success)].Unit : "";
        foreach (Match m in SpeltRx.Matches(s)) all.Add(new(m.Value, Spelt.First(x => m.Groups["n" + x.N].Success).N, Unit(m.Index + m.Length)));
        foreach (Match m in Digits.Matches(s))
        {
            double v = Worth(m.Value);
            int end = m.Index + m.Length;
            if (Many.Match(s, end) is { Success: true } k && Unit(end) != "minute") { v *= k.Groups["k"].Value is "min" or "bin" or "thousand" || k.Groups["k"].Value.StartsWith("тыс", StringComparison.Ordinal) ? 1e3 : 1e6; end = k.Index + k.Length; }
            else if (Many.Match(s, end) is { Success: true } az && az.Groups["k"].Value == "min" && Regex.IsMatch(s[(az.Index + az.Length)..], @"^\s*(manat|azn|₼|nefer|eded)")) { v *= 1e3; end = az.Index + az.Length; }
            all.Add(new(m.Value, v, Before.IsMatch(s[Math.Max(0, m.Index - 8)..m.Index]) ? "%" : Unit(end)));
        }
        return (all, days);
    }

    /// <summary>"1,500", "1.500" and "1 500" are one and a half thousand, "3.5" and "3,50" three and a half.</summary>
    static double Worth(string raw)
    {
        var s = Regex.Replace(raw, @"[ \u00A0\u202F']", "");
        int last = s.LastIndexOfAny(['.', ',']);
        if (last >= 0)
        {
            bool thousands = s.Length - last - 1 == 3 && !s.StartsWith('0') && (s.IndexOfAny(['.', ',']) == last || s.Count(c => c == s[last]) > 1);
            s = thousands ? s.Replace(".", "").Replace(",", "") : s[..last].Replace(".", "").Replace(",", "") + "." + s[(last + 1)..];
        }
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN;
    }

    // "not later than" is a limit and no refusal
    static readonly Regex Limits = Ask(@"\b(no|not)\s+(later|more|less|fewer|earlier|sooner|longer|only|exceed[a-z]*)(\s+than)?\b|\bne[vr]er\s+more\s+than\b|\bне\s+(позднее|позже|более|больше|менее|меньше|ранее|раньше|свыше|выше|ниже|только|превыша[а-я]*)(?![а-я])|\bno\.?\s*(?=\d)"),
        Refusal = Ask(@"\b(no|not|never|none|nobody|nothing|nor|neither|cannot|[a-z]+n't|without|prohibit[a-z]*|forbid[a-z]*|refus[a-z]*|unless|except|exclud[a-z]*|void|banned|bans?|disallow[a-z]*|unable|impermissible)\b"
            + @"|(?<![а-я])(не|нет|ни|нельзя|никогда|никто|ничего|никак[а-я]*|без|запре[тщ][а-я]*|кроме|исключ[а-я]*|не(возможн|допустим|действительн|законн|льзя|доступн)[а-я]*|отказ[а-я]*)(?![а-я])"
            + @"|\b(yox[a-z]*|deyil[a-z]*|qadag[a-z]*|olmaz[a-z]*|yasa[kg][a-z]*|degil[a-z]*|yok[a-z]*|hayir|xeyr|istisna[a-z]*|haric|olmadan)\b"
            + @"|\b(?!(namaz|demir|temir|tamir|omur|komur|emir))[a-z]{2,}(m[ae]z|mir|mur|m[iu]yor|m[ae]y[ae]c[ae][kqg]|m[ae]m[ae]li|m[ae]y[ae]n|m[ae]yib|m[ae]mis|m[ae]di|m[ae]yin)[a-z]*\b"),
        Yes = Ask(@"^\W*(yes|да|beli|he|evet)\b"), No = Ask(@"^\W*(no|нет|xeyr|yox|hayir)\b");

    static bool Refuses(string text) => Refusal.IsMatch(Limits.Replace(DoWords.Fold(text), " "));

    /// <summary>Words of a question that say nothing about what it is about.</summary>
    static readonly HashSet<string> Empty = [.. ("the and for are was were will would should could can may might must shall need want have has had does did doing been being what when where which who whom whose why how much many long often there here this that these those with from into about after before any some all not you your our their his her its they them allow allowed allowable permit permitted possible keep get got make take give tell say says said mean document contract agreement text file "
        + "что это как так где когда кто чей какой какая какие какое каком каков сколько почему зачем можно нельзя могу может могут можем должен должна должны нужно надо есть был была были будет будут для при или если они мне мой моя мои ваш наш его она оно они этом этот эта эти договор договоре документ документе разрешено разрешается разрешен держать иметь делать указано сказано говорится ли "
        + "nedir neqeder nece necedir hansi harada haqqinda haqda kim kimdir nedi olar olarmi olur olan varmi var yoxdur icaze verilir verilirmi bilerem bilerik mumkun mumkundur mumkundurmu saxlamaq saxlaya saxlayim sened senedde muqavile muqavilede ucun ile gore bunu burada "
        + "ne kadar nasil hangi nerede hakkinda kac kim mi mu miyim misin musun olabilir izin verilir veriliyor verilir yapabilir tutabilir besleyebilir belge belgede sozlesme sozlesmede icin gore bunu burada var midir").Split(' ')];

    // "it" is a dog in Azerbaijani, "ev" a house and "su" water: short words count there, but for these
    static readonly HashSet<string> Short = ["ve", "bu", "ne", "mi", "mu", "da", "de", "ki", "ya", "en", "iz", "mı", "ha"];
    static List<string> Topic(string question)
    {
        bool two = TongueOf(question) is "az" or "tr";
        return [.. Regex.Matches(DoWords.Fold(question), @"\p{L}[\p{L}\p{M}]+").Select(m => m.Value).Where(w => w.Length > 2 ? !Empty.Contains(w) : two && !Short.Contains(w)).Distinct()];
    }
    // "vermək", "verebilir": the stem is what the document may have with another ending
    static bool About(string word, string flat) => Regex.Match(word, @"^([a-z]{2,}?)(m[ae][kq]|y?[ae]\s?bil[a-z]*)$") is { Success: true } verb ? Regex.IsMatch(flat, $@"(?<!\p{{L}}){verb.Groups[1].Value}") : Regex.IsMatch(flat, $@"(?<!\p{{L}}){Regex.Escape(word.Length > 5 ? word[..5] : word.Length > 4 ? word[..4] : word)}{(word.Length > 4 ? "" : @"\p{L}{0,3}(?!\p{L})")}");

    /// <summary>
    /// What in the answer its own quotes don't bear out: numbers, dates, percentages, currencies, a yes over a "may not", a subject
    /// the document never names. Empty says no more than that these were found; whether the quote answers the question is for the reader.
    /// </summary>
    internal static List<string> Unborne(string answer, string question, IReadOnlyList<string> quotes, string around, string whole)
    {
        var bad = new List<string>();
        var joined = string.Join("\n", quotes);
        var (numbers, days) = Facts(answer);
        var (hasNumbers, hasDays) = Facts(joined);
        static string Bare(string s) => string.Concat(s.Where(char.IsAsciiDigit));
        var strings = Digits.Matches(DoWords.Fold(joined)).Select(m => Bare(m.Value)).ToHashSet();
        bool Has(Fact a) => hasNumbers.Any(q => Math.Abs(q.Value - a.Value) < 1e-9 && (a.Unit == q.Unit || a.Unit.Length > 0 && a.Unit != "%" && q.Unit.Length == 0 && Regex.IsMatch(DoWords.Fold(joined), $@"(?<!\p{{L}})({Units.First(u => u.Unit == a.Unit).Is})(?!\p{{L}})") || a.Unit.Length == 0 && q.Unit != "%"))
            // part of a date in the quote: "in 2026", "on the 12th"
            || a.Unit.Length == 0 && hasDays.Any(d => a.Value == d.Y || a.Value == d.D)
            // telephone and account numbers, with or without their spaces
            || Bare(a.Raw).Length > 5 && strings.Contains(Bare(a.Raw)) || Bare(a.Raw).Length > 5 && !a.Raw.Contains('.') && !a.Raw.Contains(',') && Bare(joined).Contains(Bare(a.Raw), StringComparison.Ordinal);
        bool Is(Day a) => hasDays.Any(q => q.Raw == a.Raw || !a.Unsure && !q.Unsure && a.M == q.M && (a.D == 0 || a.D == q.D) && (a.Y == 0 || a.Y == q.Y));
        var missing = numbers.Where(n => !Has(n)).Select(n => n.Raw.Trim() + (n.Unit == "%" ? "%" : "")).Concat(days.Where(d => !Is(d)).Select(d => d.Raw.Trim())).Distinct().Take(6).ToList();
        if (missing.Count > 0) bad.Add(L.T("not in the quotes: {0}", string.Join(", ", missing)));

        List<string> In(string s) => [.. Coins.Where(c => c.Is.IsMatch(DoWords.Fold(s))).Select(c => c.Code)];
        var coins = In(answer);
        if (coins.Count > 0 && coins.Except(In(joined) is { Count: > 0 } c ? c : In(whole)).ToList() is { Count: > 0 } odd) bad.Add(L.T("another currency than in the document: {0}", string.Join(", ", odd)));

        var flat = DoWords.Fold(answer);
        bool yes = Yes.IsMatch(flat), no = No.IsMatch(flat), refuses = no || !yes && Refuses(answer);
        if (refuses ? !quotes.Any(Refuses) : yes ? quotes.Any(Refuses) : quotes.All(Refuses)) bad.Add(refuses ? L.T("the answer says no or not, the quotes don't") : L.T("the quotes say no or not, the answer doesn't"));

        var topic = Topic(question);
        if (topic.Count > 0)
        {
            string near = DoWords.Fold(joined + "\n" + around), all = DoWords.Fold(whole);
            // yes and no are said about something: it has to be in the quotes' own passages
            var gone = yes || no ? topic.Where(w => !About(w, all)).ToList() : topic.Any(w => About(w, near)) ? [] : topic;
            if ((yes || no) && gone.Count == 0 && !topic.Any(w => About(w, near))) gone = topic;
            if (gone.Count > 0) bad.Add(L.T("the quotes don't speak of: {0}", string.Join(", ", gone.Take(5))));
        }
        return bad;
    }

    // ---------- what kind of question, in which language ----------

    static readonly Regex Entire = Ask(@"\b(all|every|each|total|sum|altogether|count|how\s+many(?!\s+(calendar\s+|working\s+|business\s+)?(days?|weeks?|months?|years?|hours?|minutes?))|number\s+of|average|mean|longest|shortest|largest|biggest|smallest|highest|lowest|list|entire|whole|overall|most\s+(often|frequent|common|expensive)|(which|what)\s+[a-z]+s\s+are)\b"
        + @"|(?<![а-я])(все|всех|всего|всем|кажд[а-я]*|сумм[а-я]*|итог[а-я]*|сколько(?!\s+(календарных\s+|рабочих\s+)?(дн|недел|месяц|лет|час|минут))|количеств[а-я]*|средн[а-я]*|сам(ый|ая|ое|ые|ого|ой|ую)|перечисл[а-я]*|список|наибол[а-я]*|наимен[а-я]*|максим[а-я]*|миним[а-я]*|весь|вся|целиком|общ(ая|ее|ий|ую))(?![а-я])"
        + @"|\b(butun|hami[a-z]*|cemi|toplam[a-z]*|her\s?(bir|kes)|umumi|siyahi[a-z]*|ortalama|orta|say[iy][a-z]*|tum[a-z]*|kac(?!\s+(gun|hafta|ay|yil|saat|dakika))|nece(?!\s+(gun|hefte|ay|il|saat|deqiqe))|listele[a-z]*|en\s+(cok|cox|az|boyuk|buyuk|uzun|kicik|kucuk|kisa|qisa|yuksek|dusuk|bahali|pahali|ucuz))\b"),
        Adds = Ask(@"\b(sum|total|count|average|how\s+many|altogether)\b|(?<![а-я])(сумм[а-я]*|сколько|итог[а-я]*|средн[а-я]*|количеств[а-я]*)|\b(toplam[a-z]*|cemi|kac|nece|ortalama|say[iy][a-z]*)\b");

    static readonly (string Tongue, HashSet<string> Words)[] Common =
    [
        ("en", [.. "the of and is are to in for with what how does when who which that this shall be by not or on as at from".Split(' ')]),
        ("az", [.. "və üçün ilə nə necə hansı deyil olar edilir tərəfindən haqqında olan bu bir nədir varmı kimdir neçə sonra edir üzrə".Split(' ')]),
        ("tr", [.. "ve için ile ne nasıl hangi değil olarak tarafından hakkında olan bu bir nedir kaç var mı mi kimdir sonra eder göre daha".Split(' ')]),
        ("de", [.. "der die das und ist sind von zu mit was wie wer den dem für nicht ein eine auf im wird".Split(' ')]), ("fr", [.. "le la les des et est sont de du que qui quel quelle pour dans une un pas avec sur au".Split(' ')]),
        ("es", [.. "el la los las de y es son que qué cuál para por con una un no en del se al".Split(' ')]), ("it", [.. "il lo la gli di e è sono che per con una un non del della nel si".Split(' ')]),
    ];

    /// <summary>The language as far as it can be told by its letters and commonest words: "ru", "az", "tr", "en" …, or "" when it can't.</summary>
    internal static string TongueOf(string text)
    {
        if (text.Length > 6000) text = text[..3000] + " " + text.Substring(text.Length / 2, 3000);
        int cyrillic = text.Count(c => c is >= 'Ѐ' and <= 'ӿ'), latin = text.Count(c => char.IsLetter(c) && c < '\u0250'), other = text.Count(char.IsLetter) - cyrillic - latin;
        if (cyrillic + latin + other < 3) return "";
        if (other > latin && other > cyrillic) return "script " + (text.First(c => char.IsLetter(c) && c > '\u0250' && c is not (>= 'Ѐ' and <= 'ӿ')) >> 8 << 8);
        if (cyrillic > latin) return Regex.IsMatch(text, "[іїєґІЇЄҐ]") ? "uk" : "ru";
        if (Regex.IsMatch(text, "[əƏ]")) return "az";
        var words = Regex.Matches(text.ToLower(CultureInfo.InvariantCulture), @"\p{L}+").Select(m => m.Value).ToList();
        var by = Common.Select(c => (c.Tongue, Hits: words.Count(c.Words.Contains))).OrderByDescending(x => x.Hits).ToList();
        return by[0].Hits > 0 && by[0].Hits > by[1].Hits ? by[0].Tongue : "";
    }

    /// <summary>Certain to be different: other letters, or two languages both known.</summary>
    static bool Apart(string question, string document)
    {
        string q = TongueOf(question), d = TongueOf(document);
        bool Letters(string t) => t is "ru" or "uk" || t.StartsWith("script", StringComparison.Ordinal);
        return q != d && (q.Length > 0 && d.Length > 0 || Letters(q) || Letters(d));
    }
}
