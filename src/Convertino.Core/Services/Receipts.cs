using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <summary>
/// "Data to Excel": what a receipt, invoice or waybill says, as fields and a table of its lines. Rules read ordinary layouts; a
/// model, if one is set up, may fill what they missed. A value counts only if it stands in the recognised text, numbers
/// digit for digit; what doesn't add up is marked, not mended.
/// </summary>
public static partial class Receipts
{
    /// <summary>A number as it stands in the text, and its value.</summary>
    internal readonly record struct Num(double Value, string Raw) { public int Decimals => Raw.LastIndexOfAny(['.', ',']) is var i and >= 0 && Raw.Length - i - 1 < 3 ? Raw.Length - i - 1 : 0; }

    [Flags]
    internal enum Cell { None = 0, Name = 1, Code = 2, Qty = 4, Price = 8, Sum = 16, Unit = 32, Numbers = Qty | Price | Sum }

    internal sealed record Item(string Code, string Name, Num? Qty, string Unit, Num? Price, Num? Sum)
    {
        public string Note { get; set; } = "";
        /// <summary>The cells not to rely on.</summary>
        public Cell Marks { get; set; }
        public void Doubt(Cell cells, string note) { Marks |= cells; Note = Join(Note, note); }
    }

    static string Join(string had, string note) => had.Length == 0 || had == note ? note : had.Contains(note, StringComparison.Ordinal) ? had : had + "; " + note;

    internal sealed class Paper
    {
        public required string File { get; init; }
        public required PaperText Source { get; init; }
        public string Seller = "", Tax = "", Number = "", Currency = "", By = "";
        public DateTime? Date;
        public string DateRaw = "";
        public Num? Total, Net, Vat;
        /// <summary>In percent, as printed.</summary>
        public double? Rate;
        public List<Item> Items = [];
        /// <summary>Notes by field ("total", "vat" …): what to look at again.</summary>
        public Dictionary<string, string> Notes = [];
        /// <summary>Discounts, and what is added for delivery or service.</summary>
        public double Less, More;
        /// <summary>Every amount called a total, 0 the plainest, 2 a balance; and whether its line has others.</summary>
        public List<(Num Value, int Rank, bool Several)> Said = [];
        /// <summary>Amounts under the last of the totals.</summary>
        public List<Num> Below = [];
        /// <summary>Which pages of the file it is on, when there are several papers in it.</summary>
        public string Part = "";
        public void Doubt(string key, string note) => Notes[key] = Join(Notes.GetValueOrDefault(key, ""), note);
        public bool Empty => Total == null && Items.Count == 0 && Date == null && Tax.Length == 0;
    }

    // ---------- letters ----------

    /// <summary>For labels: lower case, one alphabet per word, and the letters OCR swaps in capitals of another language made alike.</summary>
    internal static string Fold(string s) => DoWords.Fold(s).Replace('№', '#');

    static bool Cyrillic(string s) => s.Any(c => c is >= 'Ѐ' and <= 'ӿ');

    [GeneratedRegex(@"(?<![\d\p{L}.,/-])[-−–]?\d{1,3}(?:[  \u202F'’.,]\d{3})+(?:[.,]\d{1,2})?(?![\d\p{L}]|[.,/-]\d)|(?<![\d\p{L}.,/-])[-−–]?\d+(?:[.,]\d{1,4})?(?![\d\p{L}]|[.,/-]\d)")]
    private static partial Regex NumberRx();

    /// <summary>The numbers in a piece of text. "1,250" is a weight or a thousand: <paramref name="comma"/> says what this paper's decimals look like.</summary>
    internal static List<Num> Numbers(string s, bool comma)
    {
        var list = new List<Num>();
        // currency signs and the star Turkish tills print stand right against the digits
        s = Regex.Replace(s, @"[$€£¥₽₼₺₴₸*=≡]|(?<=\d)\s?(руб|rub|azn|man|tl|usd|eur|р|p)\b\.?", " ", RegexOptions.IgnoreCase);
        foreach (Match m in NumberRx().Matches(s))
            if (Value(m.Value, comma) is { } v && !Regex.IsMatch(s[(m.Index + m.Length)..], @"^\s?%") && !Regex.IsMatch(s[..m.Index], @"%\s?$"))
            {
                var n = new Num(v, m.Value.Trim());
                // "(150.00)" and "15.00-" are how books write less than nothing
                bool minus = v > 0 && n.Decimals == 2 && (Regex.IsMatch(s[(m.Index + m.Length)..], @"^[-−–](?![\p{L}\d])") || Regex.IsMatch(s[..m.Index], @"\(\s*$") && Regex.IsMatch(s[(m.Index + m.Length)..], @"^\s*\)"));
                list.Add(minus ? new(-v, "-" + n.Raw) : n);
            }
        return list;
    }

    static double? Value(string raw, bool comma)
    {
        var t = Regex.Replace(raw.Trim(), "[  \u202F'’]", "");
        bool minus = t[0] is '-' or '−' or '–';
        t = t.TrimStart('-', '−', '–');
        int c = t.LastIndexOf(','), p = t.LastIndexOf('.');
        char point = c >= 0 && p >= 0 ? c > p ? ',' : '.'
            : c < 0 && p < 0 ? '\0'
            : t.Count(x => x is ',' or '.') > 1 ? '\0' // 1.234.567
            : t.Length - Math.Max(c, p) - 1 != 3 ? c >= 0 ? ',' : '.'
            : t[0] == '0' ? c >= 0 ? ',' : '.' // 0,350
            : c >= 0 == comma ? c >= 0 ? ',' : '.' : '\0';
        var digits = string.Concat(t.Where(x => char.IsAsciiDigit(x) || x == point)).Replace(',', '.');
        return digits.Count(char.IsAsciiDigit) <= 15 && double.TryParse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) ? minus ? -v : v : null;
    }

    /// <summary>Decimal comma or point: what most amounts with two decimals here use.</summary>
    static bool Comma(string text) => Regex.Matches(text, @"\d,\d\d(?!\d)").Count > Regex.Matches(text, @"\d\.\d\d(?![\d.])").Count;

    // ---------- labels (folded) ----------

    const string Lands = "(?:at|be|bg|ch|cy|cz|de|dk|ee|el|es|eu|fi|fr|gb|hr|hu|ie|it|lt|lu|lv|mt|nl|pl|pt|ro|se|si|sk|xi)";
    const string Hash = @"(?:(?:n[2q9ogesa]|[мm][ое2])(?=[\s.:;])|no|nr|num|number|nomre\w*|номер|№|nº|n|#|м)";
    /// <summary>Tax numbers under the names they go by, with the letters of the country in front. "VAT GB 123…" is one too, and no amount of tax.</summary>
    static readonly Regex TaxRx = Rx(@"\b(?:(v[o0]en|инн|инк|vat\s*(?:reg\w*\.?\s*)?(?:no|nr|number|id\w*|#)|vat(?:\s*1[0o]\b)?(?=\W{0,3}(?:" + Lands + @"[ -]?u?\d|\d{3}\s?\d{4}\s?\d{2}(?![\d.,])|\d{10,12}(?![\d.,])))|tax\s*(?:id|no|number|reg\w*)|tin|ein|vkn|tckn|gst(?:in)?(?:\s*(?:no|reg\w*|#))?|abn|унп|иин|бин|edrpou|едрпоу|vergi\s*(?:no|numarasi|kimlik\s*no)"
            + @"|u\.?st\.?[\s-]*id(?:[\s.-]*n(?:r|ummer))?|umsatzsteuer[\s-]*id\w*(?:[\s.-]*n(?:r|ummer))?|st(?:euer|\.)?[\s-]*(?:nr|nummer)|tva(?:\s*intra\w*)?(?:\s*n\w{0,5}\W?)?(?=\W{0,4}" + Lands + @"[ -]?\w{2}\s?\d{3})|sire[tn]|p(?:artita|\.)?\s*iva|n\.?i\.?f|c\.?i\.?f|btw[\s-]*(?:nr|nummer|no|id)|nip))"
            + @"(?:\s*/\s*кпп)?[:.;#•·*'\s]*(?:(?:no|nr)\b[:.;#\s]*)?(?<v>\d{2,3}/\d{3,4}/\d{4,5}|(?:" + Lands + @"[ -]?(?:u|[a-z]{2}\s?)?|[a-z]-?)?\d(?:[\d \-]{5,17})\d(?:b\d\d)?)(?!\d|[.,]\d|/\d(?!\d{8}(?!\d)))"),
        BuyerRx = Rx(@"^\W*(alici|sifarisci|musteri|покупатель|заказчик|плательщик|грузополучатель|получатель|(bill|invoice|deliver|ship|sold|issued)(ed|d)?\s*to|consignee|customer|buyer|client|to\s*:|sayin|a[li1]{2}c[il1])\b|\b(alici|a[li1]{2}c[il1]|покупатель|грузополучатель|(bill|invoice|ship|sold)(ed|d)?\s*to|customer|buyer)\s*:"),
        SellerRx = Rx(@"^\W*(sat[il1]c[il1]{1,2}|icraci|te[dc][ah]?r[iu]kcu|techizatci|gonderen|shipper|consignor|sender|supplied\s*by|поставщик|продавец|исполнитель|грузоотправитель|отправитель|seller|vendor|supplier|from|sold\s*by|issued\s*by)\s*[:.\-]\s*(?<v>.+)$"),
        TotalRx = Rx(@"^\W*(?<a>total\s*due|amount\s*due|grand\s*total|balance\s*due|total\s*to\s*pay|(please\s*)?pay\b|total\s*payable|(всего\s*)?к\s*оплате|итого\s*к\s*оплате|всего\s*с\s*ндс|итого\s*с\s*ндс|yekun\s*mebl\w*|odenilecek|umumi\s*mebl\w*|genel\s*toplam|odenecek|(gesamt|rechnungs|zahl|end)\s*betrag|zu\s*zahlen\w*|(total|totale|net|montant)\s*([aà]\s*payer|ttc|a\s*pagar|da\s*pagare|generale?|complessivo|fattura|documento)|montant\s*total|importe\s*total)\b|^\W*(?<b>total|итого?|итог0|всего|yekun|c[aeo0]m[il1]|top\s?lam|summe|gesamt(summe)?|totale|suma|сумма\s*по\s*чеку|сумма\s*итого)\b"),
        NetRx = Rx(@"^\W*(sub\s*-?\s*total|before\s*tax|net(?!\s*[aà]\s*payer)(\s*(total|amount))?|total\s*(excl|before|net|ex)\w*|(zwischen|netto)\s*-?\s*(summe|betrag)|(summe\s*|gesamt(betrag\s*|\s*)?)?netto|sous\s*-?\s*total|(total|montant)\s*h\.?t|(totale\s*)?(base\s*)?imponibi?le|subtotale|без\s*ндс\s*\D*\d|итого\s*без\s*ндс|сумма\s*без\s*ндс|ara\s*toplam|matrah|e?dv-?siz|edvsiz)\b"),
        VatRx = Rx(@"^\W*(\d{1,2}([.,]\d)?\s*%\s*)?((в\s*т\W*ч\W*|в\s*том\s*числе|incl\w*|including|inkl\w*|zzgl\w*|enthalten\w*|dont|di\s*cui)[\s.]*)?(\d{1,2}([.,]\d)?\s*%\s*)?(сумма\s*)?(vat|ндс|hдc|[e3оo0з]dv|kdv|topkdv|top\.?\s*kdv|gst|sales\s*tax|tax|mwst|mehrwertsteuer|umsatzsteuer|ust|tva|iva|i\.v\.a|btw)\b(?![\s.\-]*(id\w*|reg\w*|no|nr|number|nummer|intra\w*)\b)"),
        PaidRx = Rx(@"^\W*(cash|card|visa|mastercard|change|paid|tendered|налич\w*|безнал\w*|сдача|картой|карта|получено|оплачено|электронными|nagd|nagdsiz|qaytar\w*|odenilib|kart\w*|kredi\s*kart\w*|nakit|para\s*ustu|bonus|discount|скидка|endirim|indirim|rounding|округл\w*|savings|points)\b|^\W*(bar|(ec-?\s*)?karte|ruckgeld|gegeben|esp[eè]ces|carte(\s*bancaire)?|rendu|efectivo|tarjeta|cambio|contanti|resto)(?=\W*(eur\W*)?\d)"),
        TitleRx = Rx(@"^\W*(tax\s*)?(invoice|receipt|cash\s*receipt|bill|счет|накладная|товарная|кассовый|чек|товарный|hesab|faktura|qaime|elektron|qebz|cek|fis|fatura|copy|duplicate|копия|welcome|добро|спасибо|thank)\b"),
        NumberLabel = Rx($@"\b(?<k>invoice|receipt|bill|document|doc|чек|чека|счет|счет-фактура|фактура|накладная|квитанция|упд|hesab-faktura|faktura|qaime|cek|qebz|fis|fatura|sened|q[eo]bz|f[il1t]s)\b[^\d\n]{{0,28}}?(?:\b|(?<=\W)){Hash}\s*[:.;]*\s*(?<v>[\p{{L}}\d][\p{{L}}\d/\-–—‑]*)(?![^\s.,;:)])"),
        NumberLoose = Rx(@"\b(?:ref(?:erence)?|receipt|invoice|чек|cek|q[eo]bz|fis|order|заказ)\b\s*[:.#]*\s*(?<v>[\p{L}\d]*\d[\p{L}\d/\-]*)(?![^\s.,;:)])"),
        LegalRx = Rx(@"(?<!\p{L})(ооо|000|зао|оао|пао|ао|ип|тоо|чп|mmc|asc|qsc|ltd|llc|inc|corp|plc|gmbh|a\.\s*s|ltd\.?\s*sti|co\.|s\.a|sp\.\s*z)(?!\p{L})");
    /// <summary>A tax number a little behind a label, with no share or amount in between: "USt-1dNr. DE104281197", whatever was made of "Id".</summary>
    static readonly Regex TaxShape = Rx(@"^(?:(?!\d[.,]\d|%).){0,24}?(?<![\p{L}\d.,])(?:" + Lands + @"[ -]?(?:u|[a-z]{2}\s?)?(?:\d[ .-]?){6,}|[a-z]?\d{8,}|[a-z]\d{7}|\d{7,8}[a-z]|\d{3}\s\d{4}\s\d{2})(?!\s?\d|[.,]\d)"),
        // Irish and Spanish numbers (Cypriot ones too) end in a letter
        Lettered = Rx(@"^(?:(?:ie)?\d{7}[a-w][a-iw]?|(?:es)?(?:\d{8}|[xyzklm]\d{7})[a-z]|(?:es)?[pqrsnw]\d{7}[a-j]|cy\d{8}[a-z])$");
    static Regex Rx(string s) => new(s, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>How many of the words a receipt or invoice has are on this line.</summary>
    internal static int Labels(string fold) => (TaxRx.IsMatch(fold) ? 1 : 0) + (TotalRx.IsMatch(fold) || VatRx.IsMatch(fold) || PaidRx.IsMatch(fold) || NetRx.IsMatch(fold) ? 1 : 0) + (NumberLabel.IsMatch(fold) || BuyerRx.IsMatch(fold) || SellerRx.IsMatch(fold) ? 1 : 0);

    // "HK$", "A$" and the like are not the sign alone
    static readonly (string Code, Regex Is)[] Money =
    [
        ("AZN", Rx(@"₼|\bazn\b|\bmanat")), ("RUB", Rx(@"₽|\brub\b|\bруб\b|\bруб(\.|лей|ля)")), ("TRY", Rx(@"₺|(?-i:\bTRY\b)|(?<=\d\s?)tl\b")), ("EUR", Rx(@"€|\beur\b")), ("GBP", Rx(@"£|\bgbp\b")),
        ("AUD", Rx(@"(?-i:\bAUD\b)|\bau?\$")), ("CAD", Rx(@"(?-i:\bCAD\b)|\bca?\$")), ("HKD", Rx(@"(?-i:\bHKD\b)|\bhk\$")), ("NZD", Rx(@"(?-i:\bNZD\b)|\bnz\$")), ("SGD", Rx(@"(?-i:\bSGD\b)|\bsg?\$")), ("MXN", Rx(@"(?-i:\bMXN\b)|\bmx\$")), ("BRL", Rx(@"(?-i:\bBRL\b)|\br\$")), ("TWD", Rx(@"(?-i:\bTWD\b)|\bnt\$")),
        ("UAH", Rx(@"₴|\buah\b|\bгрн")), ("KZT", Rx(@"₸|\bkzt\b|\bтенге")), ("GEL", Rx(@"₾|\bgel\b")), ("BYN", Rx(@"\bbyn\b")), ("PLN", Rx(@"\bpln\b|\bzł")), ("CHF", Rx(@"\bchf\b")), ("INR", Rx(@"₹|\binr\b")), ("AED", Rx(@"\baed\b")), ("SEK", Rx(@"(?-i:\bSEK\b)")), ("NOK", Rx(@"(?-i:\bNOK\b)")), ("DKK", Rx(@"(?-i:\bDKK\b)")), ("CNY", Rx(@"(?-i:\b(CNY|RMB)\b)")), ("JPY", Rx(@"(?-i:\bJPY\b)")), ("ILS", Rx(@"₪|(?-i:\bILS\b)")),
        ("USD", Rx(@"(?<!\p{L})\$|\bus\s?\$|\busd\b")),
    ];

    static readonly string[] Months =
    [
        "jan|янв|yanv|oca|ene|gen", "feb|фев|f[eé]v|sub", "mar|мар|mart|merz", "apr|апр|nis|avr|abr", "may|ма[йя]|mai|mag", "jun|июн|iyun|haz|juin|giu", "jul|июл|iyul|tem|juil|lug", "aug|авг|avq|agu|ao[uû]|ago", "sep|сен|sent|eyl|set", "oct|окт|okt|eki|ott", "nov|ноя|noy|kas", "dec|дек|dek|ara|dez|d[eé]c|dic",
    ];

    // ---------- the rules ----------

    /// <summary>Several invoices in one PDF, each with a number of its own, are several papers; what can't be told apart is said.</summary>
    internal static List<Paper> Papers(string file, PaperText source)
    {
        var pages = source.Lines.GroupBy(l => l.Page).OrderBy(g => g.Key).Select(g =>
        {
            var probe = new Paper { File = file, Source = source.Of(g.Key, g.Key) };
            var fold = probe.Source.Lines.Select(l => Fold(l.Text)).ToList();
            Number(probe, probe.Source.Lines, fold, true);
            return (Page: g.Key, probe.Number, Title: fold.Take(8).Any(f => TitleRx.IsMatch(f)), Total: fold.Any(f => TotalRx.IsMatch(f) && !Counted.IsMatch(f)));
        }).ToList();
        var starts = new List<int>();
        string at = "";
        bool perhaps = false;
        foreach (var (page, number, title, _) in pages)
        {
            if (starts.Count == 0 || number.Length > 0 && at.Length > 0 && !number.Equals(at, StringComparison.OrdinalIgnoreCase)) { starts.Add(page); at = number; }
            else if (number.Length > 0) at = number;
        }
        if (starts.Count == 1) perhaps = pages.Count(x => x.Title && x.Total) > 1;
        var papers = new List<Paper>();
        for (int i = 0; i < starts.Count; i++)
        {
            int last = i + 1 < starts.Count ? starts[i + 1] - 1 : pages.Count > 0 ? pages[^1].Page : 1;
            var p = Look(file, starts.Count > 1 ? source.Of(starts[i], last) : source);
            if (starts.Count > 1) p.Part = last > starts[i] ? L.T("pages {0}–{1}", starts[i], last) : L.T("page {0}", starts[i]);
            if (perhaps) p.Doubt("papers", L.T("There may be more than one paper in this file: only one is filled in here"));
            papers.Add(p);
        }
        if (papers.Count == 0) papers.Add(Look(file, source));
        if (source.PagesRead < source.Pages) papers[^1].Doubt("papers", L.T("Only the first {0} of {1} pages were read", source.PagesRead, source.Pages));
        return papers;
    }

    internal static Paper Look(string file, PaperText source)
    {
        var p = new Paper { File = file, Source = source };
        var lines = source.Lines;
        var fold = lines.Select(l => Fold(l.Text)).ToList();
        bool comma = Comma(source.Text);

        TaxNumber(p, fold);
        Number(p, lines, fold);
        Dates(p, source.Text);
        Currency(p, lines, fold);
        p.Items = Table(lines, fold, comma) ?? Till(lines, fold, comma);
        Sums(p, lines, fold, comma);
        Total(p);
        Seller(p, lines, fold);
        // a number on the line of another company
        if (p.Tax.Length > 0 && lines.FirstOrDefault(l => l.Text.Contains(p.Tax, StringComparison.OrdinalIgnoreCase)) is { } own && LegalRx.IsMatch(Fold(TaxRx.Replace(Fold(own.Text), ""))) && !own.Text.Contains(p.Seller, StringComparison.OrdinalIgnoreCase)) p.Doubt("tax", L.T("There are several tax numbers: this may be another's"));
        Check(p);
        Doubts(p);
        return p;
    }

    /// <summary>Whose number is whose: the buyer's stand on or under the buyer's line.</summary>
    static void TaxNumber(Paper p, List<string> fold)
    {
        var found = new List<(string By, string V, bool Sure, string More)>();
        bool buyer = false, seller = false;
        for (int i = 0; i < fold.Count; i++)
        {
            var b = BuyerRx.Match(fold[i]);
            bool sold = SellerRx.IsMatch(fold[i]) || Regex.IsMatch(fold[i], @"\b(sat[il1]c[il1]|поставщик|продавец|seller|supplier|vendor)\b");
            if (sold) (buyer, seller) = (false, true);
            foreach (Match m in TaxRx.Matches(fold[i]))
            {
                var v = m.Groups["v"].Value.Trim();
                if (v.Count(char.IsAsciiDigit) is < 7 or > 15) continue;
                if (b.Success && b.Index < m.Index || buyer && !b.Success) continue;
                // a letter at the end belongs to it in some countries; anything else there is named, not taken
                var after = fold[i][(m.Index + m.Length)..];
                var more = Regex.Match(after, @"^-?\p{L}\w*|^\s?-?\s?[a-z](?=\s*$|\s{2})").Value.Trim(' ', '-');
                if (more.Length is 1 or 2 && !char.IsWhiteSpace(after[0]) && Lettered.IsMatch(Regex.Replace(v, "[ -]", "") + more)) (v, more) = (v + more, "");
                found.Add((m.Groups[1].Value, v, seller || i > 0 && sold, more));
            }
            if (b.Success) (buyer, seller) = (true, false);
        }
        if (found.Count == 0) return;
        var (by, tax, sure, rest) = found.FirstOrDefault(f => f.Sure) is { V: not null } s ? s : found[0];
        p.Tax = tax.ToUpperInvariant();
        int digits = tax.Count(char.IsAsciiDigit);
        // a digit lost in reading shows in the length, one misread in the check digit
        if (Regex.IsMatch(by, "^(инн|инк)$") && digits is not (10 or 12) || by.StartsWith('v') && by.EndsWith("en") && digits != 10 || by == "vkn" && digits is not (10 or 11)) p.Doubt("tax", L.T("{0} digits: some may be missing", digits));
        else if (Checks(by, tax) == false) p.Doubt("tax", L.T("Its check digit doesn't fit: a digit may be misread"));
        if (rest.Length > 0) p.Doubt("tax", L.T("There is more on this line: {0}", rest.ToUpperInvariant()));
        if (!sure && found.Select(f => f.V).Distinct().Count() > 1) p.Doubt("tax", L.T("There are several tax numbers: this may be another's"));
    }

    // what stands between "Invoice" and the number when it is somebody's or something else's
    static readonly Regex Others = Rx(@"\b(vat|tax|v[o0]en|инн|кпп|бик|vkn|tckn|tel|phone|тел\w*|account|acc|iban|счет\s*получ\w*|customer|client|buyer|bill\s*to|to|покупател\w*|musteri\w*|alici\w*|order|заказ\w*|договор\w*|contract|page|стр\w*|касс\w*|terminal|kassa)\b");

    static void Number(Paper p, IReadOnlyList<PaperText.Line> lines, List<string> fold, bool plain = false)
    {
        // the text itself, with its case, at the place found in the folded one (folding keeps every letter's place)
        string At(int i, Group g) => lines[i].Text.Length == fold[i].Length ? lines[i].Text.Substring(g.Index, g.Length) : g.Value.ToUpperInvariant();
        var taxes = fold.SelectMany(f => TaxRx.Matches(f)).Select(m => Digits(m.Groups["v"].Value)).ToHashSet();
        var found = new List<(string V, bool Loose)>();
        foreach (var rx in plain ? new[] { NumberLabel } : [NumberLabel, NumberLoose])
        {
            for (int i = 0; i < lines.Count; i++)
            {
                if (TaxRx.IsMatch(fold[i]) && rx == NumberLoose) continue;
                foreach (Match m in rx.Matches(fold[i]))
                {
                    var g = m.Groups["v"];
                    if (!g.Value.Any(char.IsAsciiDigit) || Regex.IsMatch(g.Value, @"^\d{1,2}[./]\d") || fold[i].Length > g.Index + g.Length && fold[i][g.Index + g.Length] is '.' or ',' && Regex.IsMatch(fold[i][(g.Index + g.Length)..], @"^[.,]\d")) continue;
                    if (Others.IsMatch(fold[i][m.Index..g.Index]) || taxes.Contains(Digits(g.Value)) || BuyerRx.Match(fold[i]) is { Success: true } b && b.Index < g.Index) continue;
                    // "2025 -3129", "2025- 3129": the year is only where it starts
                    var no = lines[i].Text.Length == fold[i].Length && Regex.Match(lines[i].Text[g.Index..], @"^((?:19|20)\d\d)\s?([-–—‑/])\s?(\d{2,8})(?![\d/]|[.,-]\d)") is { Success: true } y ? y.Groups[1].Value + y.Groups[2].Value + y.Groups[3].Value : At(i, g);
                    found.Add((no.Trim('-', '/', '–', '—', '‑'), rx == NumberLoose));
                }
            }
            if (found.Count > 0) break;
        }
        if (found.Count == 0) return;
        p.Number = found[0].V;
        if (found.Select(f => f.V.ToUpperInvariant()).Distinct().Skip(1).FirstOrDefault() is { } other) p.Doubt("number", L.T("The paper also says {0}", other));
        else if (p.Source.Read && p.Number.Length < 3 || Regex.IsMatch(p.Number, @"^20[12]\d$")) p.Doubt("number", L.T("Short for a number: some of it may be missing"));
        else if (found[0].Loose) p.Doubt("number", L.T("This may be the number of something else"));
    }

    /// <summary>What a date on a paper is called, in the languages papers come in: <c>o</c> the day to pay by, of delivery, of the order; <c>i</c> the day it was issued; <c>g</c> just a date. The nearest name counts.</summary>
    static readonly Regex DayOf = Rx(@"(?<!\p{L})(?:(?<o>"
            + @"(?<!(total|amount|balance)\s*)(over)?due(\s*(date|by|on))?|payment\s*(due|date|by|on)(\s*(date|by|on))?|pay(able)?\s*(by|until|before|on)|payable|valid(\s*(until|to|thru|through|from|till))?|until|expir\w*(\s*(date|on))?|(deliver(y|ed)|ship(ping|ped|ment)?|dispatch(ed)?|order(ed)?|suppl(y|ied)|service|return(ed)?|start|end|birth|contract|agreement|po)\s*(date|on|by)|delivered|shipped|ordered|date\s*(of\s*)?(the\s*)?(order|delivery|supply|service|payment|dispatch|shipment|shipping|birth|expiry|due|contract)|(contract|agreement|order|po)" + Gap + @"dated"
            + @"|срок\w*(\s+(оплаты|поставки|действия|сдачи|годности))?(\s*до)?|(оплатить|оплата|действител\w+|год(ен|на|но))\s*(до|по)|до|дата\s+(оплаты|платежа|поставки|доставки|отгрузки|заказа|договора|рождения|печати|получения)|(договор|заказ|контракт|доверенност|заявк)\w*" + Gap + @"от"
            + @"|son\s+(odenis|odeme)\w*(\s+tari[xh]\w*)?|(odenis|odenilme|catdirilma|tehvil|teslim|sifaris|muqavile|bitme|etibarl|vade|odeme|sevk|siparis|sozlesme|gecerli|irsaliye)\w*\s+tari[xh]\w*|vade(si)?"
            + @"|f[ea]llig\w*(\s*(am|bis|zum))?|zahlbar(\s*(bis|am|zum))?|(zahlungs|liefer|leistungs|bestell|auftrags|versand|druck)(ziel|datum|termin|frist|tag|zeitraum|ung)\w*|gultig\w*(\s*bis)?|bis(\s*zum)?"
            + @"|[eé]ch[eé]ance|(payable|valable)\w*|avant\s+le|livr[eé]e?s?\s+le|date\s+(limite|de\s+(la\s+)?(livraison|commande|paiement|r[eè]glement|prestation)|d\W{0,2}([eé]ch[eé]ance|exp[eé]dition))"
            + @"|vencimiento|vence\w*|fecha\s+(l[ií]mite|(de\s+)?(la\s+)?(entrega|pedido|pago|env[ií]o|vencimiento|servicio|operaci[oó]n))|hasta(\s+el)?|antes\s+del?|scad\w+|data\s+(di\s+|della?\s+)?(consegna|ordine|pagamento|scadenza|spedizione)|entro(\s+il)?"
            + @")|(?<i>(invoice|receipt|bill|issue|document|transaction|sale)\s*date|date\s*(of\s*)?(the\s*)?(issued?|invoice|receipt|sale)|issued(\s*on)?|(invoice|receipt|bill)" + Gap + @"dated"
            + @"|дата\s+(счет\w*|накладной|чека|документа|выдачи|выписки|составления|выставления|продажи|упд|акта)|выставлен\w*|(счет|накладн|фактур|упд|акт|чек)[\w-]*" + Gap + @"от"
            + @"|(faktura|qebz|qaime|hesab|cek|sened|satis|tertib|veril|fatura|fis|duzenle|belge|makbuz|tanzim|islem)\w*\s+tari[xh]\w*|duzenle\w+"
            + @"|(rechnungs|ausstellungs|beleg)\s*-?dat\w*|ausgestellt(\s*am)?|rechnung" + Gap + @"vom|date\s+((de\s+(la\s+)?)?(facture|facturation)|d\W{0,2}[eé]mission)|[eé]mise?\s+le|facture" + Gap + @"du"
            + @"|fecha\s+(de\s+)?(la\s+)?(factura\w*|emisi[oó]n|expedici[oó]n)|emitid[oa](\s+el)?|data\s+(di\s+|della?\s+)?(fattura|emissione|documento)|emess[oa]\s+il|fattura" + Gap + @"del"
            + @")|(?<g>dated?|дата|от|tari[xh]\w*|datum|vom|fecha|data))(?!\p{L})");
    const string Gap = @"\b(?:(?!contract|agreement|order|договор|заказ|контракт)[^\n]){0,25}?\b";

    static void Dates(Paper p, string all)
    {
        var f = Fold(all);
        List<(int At, DateTime Day, string Raw, bool Either)> found = [];
        // 05.03.2026 is the fifth of March wherever dates are written with points; an English paper may mean May
        bool English = !f.Any(c => c is >= 'а' and <= 'я') && !Regex.IsMatch(f, @"\b(v[o0]en|e?dv|kdv|vkn|tarix|tarih|yekun|toplam|cemi|mebleg|tutar|fatura|qebz|faktura|mmc)\b");
        void Add(Match m, string y, int mo, string d, bool either = false)
        {
            int year = int.Parse(y), day = int.Parse(d);
            if (year < 100) year += 2000;
            if (year is >= 1990 and < 2100 && mo is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, mo)) found.Add((m.Index, new(year, mo, day), m.Value, either));
        }
        foreach (Match m in Regex.Matches(f, @"(?<![\d.,/-])(\d{1,2})\s?([./-])\s?(\d{1,2})\s?\2\s?(\d{4}|\d{2})(?![\d/]|[.,-]\d)"))
        {
            int a = int.Parse(m.Groups[1].Value), b = int.Parse(m.Groups[3].Value);
            bool us = b > 12 || a <= 12 && English && American.IsMatch(all) || a <= 12 && m.Groups[2].Value == "/" && English && Money[^1].Is.IsMatch(all);
            bool point = m.Groups[2].Value == "." && !English, year = m.Groups[4].Length == 2;
            Add(m, m.Groups[4].Value, us ? a : b, us ? m.Groups[3].Value : m.Groups[1].Value, !point && (a <= 12 && b <= 12 && a != b || year && a is > 12 and < 32 && b <= 12 && int.Parse(m.Groups[4].Value) <= 31 && m.Groups[2].Value == "-"));
        }
        foreach (Match m in Regex.Matches(f, @"(?<!\d)(\d{4})[-./](\d{1,2})[-./](\d{1,2})(?!\d)")) Add(m, m.Groups[1].Value, int.Parse(m.Groups[2].Value), m.Groups[3].Value);
        for (int i = 0; i < 12; i++)
        {
            foreach (Match m in Regex.Matches(f, $@"(?<!\d)(\d{{1,2}})(?:st|nd|rd|th)?[\s.\-]*(?:de\s+)?(?:{Months[i]})\p{{L}}*[\s.,\-]*(?:de\s+)?(\d{{4}})(?!\d)")) Add(m, m.Groups[2].Value, i + 1, m.Groups[1].Value);
            foreach (Match m in Regex.Matches(f, $@"\b(?:{Months[i]})\p{{L}}*[\s.]*(\d{{1,2}})(?:st|nd|rd|th)?,?\s+(\d{{4}})(?!\d)")) Add(m, m.Groups[2].Value, i + 1, m.Groups[1].Value);
        }
        if (found.Count == 0) return;
        // the date of the paper, not the one to pay by or the day it was delivered: 0 the day of issue, 1 "date", 2 without a name, 3 the day of something else
        found = [.. found.OrderBy(d => d.At)];
        static int Rank(Match m) => m.Groups["o"].Success ? 3 : m.Groups["i"].Success ? 0 : 1;
        int Kind(int k)
        {
            int at = found[k].At, line = f.LastIndexOf('\n', Math.Max(0, at - 1)) + 1, after = f.IndexOf('\n', at) is var e and >= 0 ? e : f.Length;
            if (at == 0) line = 0;
            var row = found.Select((d, i) => (d.At, End: d.At + d.Raw.Length, I: i)).Where(d => d.At >= line && d.At < after).ToList();
            int from = row.Where(d => d.End <= at).Select(d => d.End).DefaultIfEmpty(line).Max();
            if (DayOf.Matches(f[from..at]) is { Count: > 0 } own) return Rank(own[^1]);
            if (line == 0 || f[line..row[0].At].Any(char.IsLetter)) return 2;
            // the names may stand over the dates, one for each; when they don't come out even, any may be meant
            int above = line < 2 ? 0 : f.LastIndexOf('\n', line - 2) + 1;
            if (found.Any(d => d.At >= above && d.At < line)) return 2;
            var heads = DayOf.Matches(f[above..(line - 1)]);
            return heads.Count == row.Count ? Rank(heads[row.FindIndex(d => d.I == k)]) : heads.Any(h => h.Groups["o"].Success) ? 3 : 2;
        }
        var kinds = found.Select((d, k) => (d, Kind: Kind(k))).ToList();
        var (best, kind) = kinds.OrderBy(x => x.Kind).First();
        (p.Date, p.DateRaw) = (best.Day, best.Raw);
        if (best.Either) p.Doubt("date", L.T("Day and month could be the other way round: {0}", best.Raw));
        // "1 1.07.2026": the 11th, read with a gap
        if (best.At > 1 && Regex.IsMatch(f[..best.At], @"(?<![\d.,])\d[ \u00A0]{1,2}$")) p.Doubt("date", L.T("There may be a digit more in front of it"));
        // a day no paper can have yet, or one of many
        if (best.Day > DateTime.Today.AddDays(1) || best.Day < DateTime.Today.AddYears(-15)) p.Doubt("date", L.T("An unlikely date"));
        if (kind == 3) p.Doubt("date", L.T("This may be another date of the paper: the one to pay by, of the delivery or of the order"));
        if (kinds.FirstOrDefault(x => x.d.Day != best.Day && (kind > 1 || x.Kind == kind)) is { d.Raw: not null } other) p.Doubt("date", L.T("The paper also says {0}", other.d.Raw));
    }

    static void Seller(Paper p, IReadOnlyList<PaperText.Line> lines, List<string> fold)
    {
        static string Tidy(string s)
        {
            s = Regex.Replace(s, @"^\s*(000|OOO)(?=\s*[«""“”„\p{L}])", "ООО");
            s = Regex.Replace(s, @"[,;]?\s*\b(ИНН|V[ÖO0]EN|КПП|VKN|TCKN|V\.?D|VAT|Tax|EIN|GSTIN)\b.*$", "", RegexOptions.IgnoreCase);
            return Regex.Replace(s, @"\s+", " ").Trim(' ', ',', ':', ';', '-', '|', '_', '.', '~').Trim() is var t && Regex.IsMatch(s, @"\.\s*$") && t.Length > 0 && LegalRx.IsMatch(Fold(t + ".")) ? t + "." : t;
        }
        for (int i = 0; i < lines.Count; i++)
            if (SellerRx.Match(fold[i]) is { Success: true } m && lines[i].Text.Length == fold[i].Length && lines[i].Text.Substring(m.Groups["v"].Index, m.Groups["v"].Length) is var said && Tidy(said.Split("  ")[0]) is { Length: > 2 } v)
            {
                p.Seller = v;
                // tilted, the end of the name may have got onto another line
                if (new[] { i - 1, i + 1 }.Any(k => k >= 0 && k < lines.Count && LegalRx.Replace(fold[k], "").All(c => !char.IsLetterOrDigit(c)) && LegalRx.IsMatch(fold[k]))) p.Doubt("seller", L.T("There is more on this line: {0}", lines[Math.Max(0, i - 1)].Text));
                // "Seller: A   Buyer: B" stand side by side; anything else there may be the rest of the name
                if (said.Split("  ", 2) is [_, { } rest] && !BuyerRx.IsMatch(Fold(rest)) && !TaxRx.IsMatch(Fold(rest))) p.Doubt("seller", L.T("There is more on this line: {0}", rest.Trim()));
                return;
            }
        bool Fits(int i) => lines[i].Cells.Count < 3 && lines[i].Text.Count(char.IsLetter) >= 3 && !BuyerRx.IsMatch(fold[i]) && !TitleRx.IsMatch(fold[i]) && !TaxRx.IsMatch(fold[i]) && !NumberLabel.IsMatch(fold[i]);
        int top = Math.Min(lines.Count, 14);
        string? named = null;
        bool buyer = false, several = false;
        for (int i = 0; i < top; i++)
        {
            if (BuyerRx.IsMatch(fold[i])) { buyer = true; continue; }
            if (buyer || !Fits(i) || !LegalRx.IsMatch(fold[i]) || Regex.IsMatch(fold[i], @"\b(bank\w*|банк\w*)\b")) continue;
            if (named == null) named = Tidy(Regex.Replace(lines[i].Text, @"^\s*\p{L}[\p{L} ]{2,20}:\s*", "")); else several = true;
        }
        if (named != null) { p.Seller = named; if (several || lines.Any(l => l.Cells.Count > 1 && Tidy(l.Text) == named)) p.Doubt("seller", L.T("It isn't labelled: taken from the top of the paper")); return; }
        for (int i = 0; i < Math.Min(top, 5); i++) if (Fits(i) && lines[i].Text.Count(char.IsAsciiDigit) < 4) { p.Seller = Tidy(Regex.Replace(lines[i].Text, @"^\s*\p{L}[\p{L} ]{2,20}:\s*", "")); p.Doubt("seller", L.T("It isn't labelled: taken from the top of the paper")); return; }
    }

    // ---------- the lines of the paper ----------

    enum Col { None, Index, Code, Name, Qty, Unit, Price, Sum, Other }

    static readonly (Col Col, Regex Is)[] Heads =
    [
        (Col.Index, Rx(@"^(#|n|no|nr|№|n[ogeº]|п/?п|s/?s|sira|pos|мо|ns)\W*(п/?п)?$")), (Col.Code, Rx(@"^(код|артикул|code|sku|item\s*(no|#|code)|kod|barkod|art)\W*$")),
        (Col.Unit, Rx(@"^(ед|eд|ед\.?\s*изм\w*|unit|uom|olcu.*|vahid\w*|birim)\W*$")), (Col.Qty, Rx(@"^(кол\W*в[оo0].*|количество.*|qty|quantity|how\s*many|miqdar\w*|say[iı]?|miktar\w*|adet|hours|units)\W*$")),
        (Col.Price, Rx(@"^(цена.*|тариф|unit\s*price|price.*|each|rate|unit\s*cost|qiymet\w*|vahidin\s*qiymeti|birim\s*fiyat\w*|fiyat\w*)\W*$")), (Col.Sum, Rx(@"^(сумма.*|стоимость.*|всего|amount.*|total.*|sum|comes\s*to|line\s*total|mebl\w*|c[ae]mi|tutar\w*|toplam)\W*$")),
        (Col.Name, Rx(@"^(товар.*|наименование.*|описание|услуг\w*.*|номенклатура|description.*|item.*|product.*|piece|service.*|details|particulars|mal\w*.*|mehsul\w*.*|ad[iı]?|xidmet\w*.*|urun\w*.*|hizmet\w*.*|aciklama|cinsi)\W*$")),
        (Col.Other, Rx(@"^(скидка.*|discount.*|vat.*|ндс.*|edv.*|kdv.*|tax.*|ставка.*)$")),
    ];

    /// <summary>A line with the amount of tax, and not with somebody's tax number.</summary>
    static bool Vat(string fold) => VatRx.Match(fold) is { Success: true } m && !TaxShape.IsMatch(fold[(m.Index + m.Length)..]);

    static bool Ends(string fold) => Off(fold) || Balance.IsMatch(fold) || TotalRx.IsMatch(fold) || NetRx.IsMatch(fold) || Vat(fold) || PaidRx.IsMatch(fold);

    /// <summary>A table under a line of headings; null when there is none.</summary>
    static List<Item>? Table(IReadOnlyList<PaperText.Line> lines, List<string> fold, bool comma)
    {
        for (int h = 0; h < lines.Count; h++)
        {
            var cells = lines[h].Cells;
            if (cells.Count < 3) continue;
            var cols = new List<(Col Col, double X1, double X2)>();
            for (int c = 0; c < cells.Count; c++)
            {
                var name = Fold(PaperText.Line.Say(cells[c])).Trim(' ', ':', '.', '|');
                name = Regex.Replace(name, @"[,\s]*[(]?\b(azn|man\w*|tl|try|eur|usd|gbp|rub|руб\w*|р)\.?[)]?$|[,\s]*[(]?[$€£₼₺₽][)]?$", ""); // "Amount, EUR"
                cols.Add((Heads.FirstOrDefault(x => x.Is.IsMatch(name)).Col, lines[h].X1(c), lines[h].X2(c)));
            }
            var kinds = cols.Select(c => c.Col).Where(c => c != Col.None).Distinct().ToList();
            if (!kinds.Contains(Col.Sum) && !(kinds.Contains(Col.Price) && kinds.Contains(Col.Qty)) || kinds.Count < 3 && !(kinds.Count == 2 && kinds.Contains(Col.Name))) continue;
            // twice "sum" ("without VAT", "with VAT"): the last is what the line comes to
            var items = new List<Item>();
            int miss = 0;
            for (int i = h + 1; i < lines.Count && miss < 3; i++)
            {
                if (Ends(fold[i]))
                {
                    if (items.Count == 0 && VatRx.IsMatch(fold[i])) continue; // above the lines it closes nothing
                    // a discount or a subtotal in the middle: the table goes on if whole lines follow
                    if (!lines.Skip(i + 1).Any(l => Full(Row(l, cols, comma)))) break;
                    continue;
                }
                if (Row(lines[i], cols, comma) is { } item) { items.Add(item); miss = 0; }
                else if (items.Count > 0 && lines[i].Cells.Count == 1 && lines[i].Text.Any(char.IsLetter) && items[^1].Name.Length > 0 && miss == 0 && lines[i].Page == lines[i - 1].Page && !TitleRx.IsMatch(fold[i]) && !SellerRx.IsMatch(fold[i]) && !BuyerRx.IsMatch(fold[i]) && !TaxRx.IsMatch(fold[i]) && !NumberLabel.IsMatch(fold[i])) items[^1] = items[^1] with { Name = items[^1].Name + " " + lines[i].Text }; // a name that runs on
                else if (!Regex.IsMatch(fold[i], @"^[\d\s.]+$")) miss++; // a row of column numbers is no miss
            }
            // "1 Copy paper", "2 Pens": the numbers of the lines, under a heading that wasn't read
            if (items.Count > 1 && items.Select((x, i) => Regex.IsMatch(x.Name, $@"^{i + 1}[.)]?\s+\p{{L}}")).All(x => x)) items = [.. items.Select(x => x with { Name = Regex.Replace(x.Name, @"^\d+[.)]?\s+", "") })];
            if (items.Count > 0) return items;
        }
        return null;
    }

    static bool Full(Item? x) => x is { Qty: { } q, Price: { } p, Sum: { } s, Name.Length: > 0 } && Near(q.Value * p.Value, s.Value, .02 + Math.Abs(s.Value) * .002);

    static Item? Row(PaperText.Line line, List<(Col Col, double X1, double X2)> cols, bool comma)
    {
        var at = new Dictionary<Col, string>();
        for (int c = 0; c < line.Cells.Count; c++)
        {
            double x1 = line.X1(c), x2 = line.X2(c);
            // the heading it stands under: the most overlap, else the nearest edge (numbers stand to the right, names to the left)
            var best = cols.OrderByDescending(k => Math.Min(x2, k.X2) - Math.Max(x1, k.X1) is var o && o > 0 ? o : -Math.Min(Math.Abs(x1 - k.X1), Math.Abs(x2 - k.X2))).First();
            var text = PaperText.Line.Say(line.Cells[c]);
            // a number and a unit read as one cell: "4 шт"
            if (best.Col is Col.Qty or Col.Unit && Regex.Match(text, @"^([\d.,]+)\s*(\p{L}[\p{L}.]{0,5})$") is { Success: true } q) { at.TryAdd(Col.Qty, q.Groups[1].Value); at.TryAdd(Col.Unit, q.Groups[2].Value); continue; }
            at[best.Col] = best.Col == Col.Name && at.TryGetValue(best.Col, out var had) ? had + " " + text : text;
        }
        Num? N(Col c) => at.TryGetValue(c, out var s) && Numbers(s, comma) is { Count: 1 } n ? n[0] : null;
        var (qty, price, sum) = (N(Col.Qty), N(Col.Price), N(Col.Sum));
        if (sum == null && (qty == null || price == null)) return null;
        var name = at.GetValueOrDefault(Col.Name, at.GetValueOrDefault(Col.None, ""));
        var code = at.GetValueOrDefault(Col.Code, "");
        if (name.Length == 0 && code.Length == 0 && !(qty != null && price != null)) return null;
        // "1 Copy paper": the line's number, when it has slipped into the name
        if (cols.Any(c => c.Col == Col.Index) && !at.ContainsKey(Col.Index)) name = Regex.Replace(name, @"^\d{1,3}[.)]?\s+", "");
        // "24" under "Unit" is a quantity that slipped over, or nothing one can use
        var unit = at.GetValueOrDefault(Col.Unit, "");
        if (!unit.Any(char.IsLetter)) unit = "";
        return new(code, name.Trim(), qty, unit, price, sum);
    }

    [GeneratedRegex(@"(?<q>\d+(?:[.,]\d{1,3})?)\s*(?:\p{L}{1,4}\.?)?\s*[xх×XХ@]\s*(?<p>\d[\d  ]*(?:[.,]\d{1,2})?)", RegexOptions.CultureInvariant)]
    private static partial Regex Times();

    [GeneratedRegex(@"^\W*(?:(?<q>\d{1,3})\s*[xх×XХ*]\s+(?<n>\p{L}.*?)|(?<n>\p{L}.*?)\s[xх×XХ*]\s?(?<q>\d{1,3}))\s{2,}(?<s>\W{0,3}\d[\d ]*[.,]\d\d)\D{0,6}$", RegexOptions.CultureInvariant)]
    private static partial Regex Counts();

    /// <summary>"1  144,52": thousands that stand apart may also be a quantity and an amount.</summary>
    static Num? Apart(string text, bool comma) => Regex.Match(text, @"(?<![\d.,\p{L}])(\d{1,3})\s{2,}(\d{3}[.,]\d\d)\D{0,6}$") is { Success: true } m && Numbers($"{m.Groups[1].Value} {m.Groups[2].Value}", comma) is { Count: 1 } one ? one[0] : null;

    static readonly Regex Dated = Rx(@"\d{1,2}[./-]\d{1,2}[./-]\d{2,4}|\b\d{1,2}:\d\d\b");

    /// <summary>A till's lines: "name  2 x 1.50   3.00", the amount at the right or on the next line, or only a name and an amount.</summary>
    static List<Item> Till(IReadOnlyList<PaperText.Line> lines, List<string> fold, bool comma)
    {
        var items = new List<Item>();
        // a line about VAT above the first amount closes nothing: it is a tax number, however it was read
        int first = Enumerable.Range(0, lines.Count).FirstOrDefault(i => !VatRx.IsMatch(fold[i]) && !TaxRx.IsMatch(fold[i]) && !Dated.IsMatch(fold[i]) && (Times().IsMatch(lines[i].Text) || Numbers(lines[i].Text, comma).Any(n => n.Decimals == 2)), lines.Count);
        int end = Enumerable.Range(0, lines.Count).FirstOrDefault(i => Ends(fold[i]) && !TaxRx.IsMatch(fold[i]) && !(i < first && VatRx.IsMatch(fold[i])), lines.Count);
        // they come after the heading: the numbers, the date, the address
        int from = 0;
        for (int i = 0; i < end; i++)
            if (TaxRx.IsMatch(fold[i]) || NumberLabel.IsMatch(fold[i]) || Dated.IsMatch(fold[i]) || i < first && VatRx.IsMatch(fold[i])) from = i + 1;
        string pending = "";
        for (int i = from; i < end; i++)
        {
            var line = lines[i];
            var text = line.Text;
            var times = Times().Matches(text).LastOrDefault() ?? Match.Empty; // "Milk 3,2% x 1 l  2 x 1.50"
            // "2 x Honey   12.00", "Coffee 1 kg x3   12.00": a count and no price
            if (Counts().Match(text) is { Success: true } of && Numbers(of.Groups["s"].Value, comma) is { Count: 1 } came && came[0].Decimals == 2
                && !(times.Success && Numbers(times.Groups["q"].Value, comma) is { Count: 1 } a && Numbers(times.Groups["p"].Value, comma) is { Count: 1 } b && Near(a[0].Value * b[0].Value, came[0].Value, .02)))
            {
                items.Add(new("", of.Groups["n"].Value.Trim(' ', '.', '-'), Numbers(of.Groups["q"].Value, comma)[0], "", null, came[0]));
                pending = "";
                continue;
            }
            // "Nails 3x70" and the count on the next line: the size is a part of the name
            if (times.Success && i + 1 < end && times.Index > 0 && !times.Groups["p"].Value.AsSpan().ContainsAny('.', ',') && Numbers(text[(times.Index + times.Length)..], comma).Count == 0 && Times().IsMatch(lines[i + 1].Text)) { pending = text; continue; }
            if (times.Success)
            {
                var name = text[..times.Index].Trim(' ', '-', '.', '|');
                if (name.Count(char.IsLetter) < 2) name = pending.Length > 0 ? pending : name;
                var rest = Numbers(text[(times.Index + times.Length)..], comma);
                var sum = rest.Count > 0 ? rest[^1] : (Num?)null;
                // the amount on the line of the name, this one tells how it came about
                if (sum == null && name.Count(char.IsLetter) < 2 && items.Count > 0 && items[^1] is { Qty: null, Price: null, Sum: { } above } had && One(times.Groups["q"].Value) is { } hq && One(times.Groups["p"].Value) is { } hp && Near(hq.Value * hp.Value, above.Value, .02)) { items[^1] = had with { Qty = hq, Price = hp }; continue; }
                // "1  144,52" with a gap after the thousands
                if (rest.Count == 2 && Apart(text[(times.Index + times.Length)..], comma) is { } whole && One(times.Groups["q"].Value) is { } wq && One(times.Groups["p"].Value) is { } wp && Near(wq.Value * wp.Value, whole.Value, .02)) sum = whole;
                if (sum == null && i + 1 < end && !lines[i + 1].Text.Any(char.IsLetter) && Numbers(lines[i + 1].Text, comma) is { Count: 1 } next) { sum = next[0]; i++; }
                Num? One(string s) => Numbers(s, comma) is { Count: 1 } n ? n[0] : null;
                items.Add(new("", name, One(times.Groups["q"].Value), "", One(times.Groups["p"].Value), sum));
                pending = "";
                continue;
            }
            var last = line.Cells[^1];
            var amount = Numbers(PaperText.Line.Say(last), comma);
            if (line.Cells.Count > 1 && amount.Count == 1 && amount[0].Decimals == 2 && text.Count(char.IsLetter) >= 2)
            {
                items.Add(new("", string.Join(' ', line.Cells.SkipLast(1).Select(PaperText.Line.Say)).Trim(), null, "", null, amount[0]));
                pending = "";
            }
            else pending = text.Count(char.IsLetter) >= 2 ? text : "";
        }
        return items;
    }

    /// <summary>This reading gives a paper whose sums all agree: digits read wrong wouldn't, so there is nothing left to try.</summary>
    internal static bool Sure(IReadOnlyList<PaperText.Line> lines) => Look("", new() { Lines = lines }) is var p && Sound(p) && p.Items.Count(i => i is { Qty: not null, Price: not null }) * 2 >= p.Items.Count && p.Date != null;

    /// <summary>The checks all held, and there was something to check.</summary>
    static bool Sound(Paper p) => p.Total != null && p.Items.Count > 0 && !p.Notes.ContainsKey("items") && p.Items.All(i => (i.Marks & Cell.Numbers) == 0);
}
