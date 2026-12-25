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

    internal sealed record Item(string Code, string Name, Num? Qty, string Unit, Num? Price, Num? Sum) { public string Note { get; set; } = ""; }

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
            if (Value(m.Value, comma) is { } v && !Regex.IsMatch(s[(m.Index + m.Length)..], @"^\s?%") && !Regex.IsMatch(s[..m.Index], @"%\s?$")) list.Add(new(v, m.Value.Trim()));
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

    const string Hash = @"(?:(?:n[2q9ogesa]|м[ое])(?=[\s.:;])|no|nr|num|number|nomre\w*|номер|№|nº|n|#|м)";
    static readonly Regex TaxRx = Rx(@"\b(v[o0]en|инн|инк|vat\s*(reg\w*)?\s*(no|number|id|#)|tax\s*(id|no|number|reg\w*)|tin|ein|vkn|tckn|gst(in)?(\s*(no|reg\w*|#))?|abn|унп|иин|бин|edrpou|едрпоу|vergi\s*(no|numarasi|kimlik\s*no))\s*[:.;#•·*'\s]*(?<v>\d(?:[\d \-]{5,17})\d)(?!\d|[.,/]\d)"),
        BuyerRx = Rx(@"^\W*(alici|sifarisci|musteri|покупатель|заказчик|плательщик|грузополучатель|получатель|bill(ed)?\s*to|ship\s*to|sold\s*to|customer|buyer|client|to\s*:|sayin|a[li1]{2}c[il1])\b|\b(alici|a[li1]{2}c[il1]|покупатель|грузополучатель|bill\s*to|customer|buyer)\s*:"),
        SellerRx = Rx(@"^\W*(sat[il1]c[il1]{1,2}|icraci|tedarukcu|поставщик|продавец|исполнитель|грузоотправитель|отправитель|seller|vendor|supplier|from|sold\s*by|issued\s*by)\s*[:.\-]\s*(?<v>.+)$"),
        TotalRx = Rx(@"^\W*(?<a>total\s*due|amount\s*due|grand\s*total|balance\s*due|total\s*to\s*pay|(please\s*)?pay\b|total\s*payable|(всего\s*)?к\s*оплате|итого\s*к\s*оплате|всего\s*с\s*ндс|итого\s*с\s*ндс|yekun\s*mebl\w*|odenilecek|umumi\s*mebl\w*|genel\s*toplam|odenecek)|^\W*(?<b>total|итого?|итог0|всего|yekun|c[aeo0]m[il1]|top\s?lam|сумма\s*по\s*чеку|сумма\s*итого)\b"),
        NetRx = Rx(@"^\W*(sub\s*-?\s*total|before\s*tax|net(\s*(total|amount))?|total\s*(excl|before|net|ex)\w*|без\s*ндс\s*\D*\d|итого\s*без\s*ндс|сумма\s*без\s*ндс|ara\s*toplam|matrah|e?dv-?siz|edvsiz)\b"),
        VatRx = Rx(@"^\W*((в\s*т\W*ч\W*|в\s*том\s*числе|incl\w*|including)\s*)?(сумма\s*)?(vat|ндс|hдc|[e3оo0з]dv|kdv|topkdv|top\.?\s*kdv|gst|sales\s*tax|tax|mwst|tva)\b"),
        PaidRx = Rx(@"^\W*(cash|card|visa|mastercard|change|paid|tendered|налич\w*|безнал\w*|сдача|картой|карта|получено|оплачено|электронными|nagd|nagdsiz|qaytar\w*|odenilib|kart\w*|kredi\s*kart\w*|nakit|para\s*ustu|bonus|discount|скидка|endirim|indirim|rounding|округл\w*|savings|points)\b"),
        TitleRx = Rx(@"^\W*(tax\s*)?(invoice|receipt|cash\s*receipt|bill|счет|накладная|товарная|кассовый|чек|товарный|hesab|faktura|qaime|elektron|qebz|cek|fis|fatura|copy|duplicate|копия|welcome|добро|спасибо|thank)\b"),
        NumberLabel = Rx($@"\b(?<k>invoice|receipt|bill|document|doc|чек|чека|счет|счет-фактура|фактура|накладная|квитанция|упд|hesab-faktura|faktura|qaime|cek|qebz|fis|fatura|sened|q[eo]bz|f[il1t]s)\b[^\d\n]{{0,28}}?(?:\b|(?<=\W)){Hash}\s*[:.;]*\s*(?<v>[\p{{L}}\d][\p{{L}}\d/\-]*)(?![^\s.,;:)])"),
        NumberLoose = Rx(@"\b(?:ref(?:erence)?|receipt|invoice|чек|cek|q[eo]bz|fis|order|заказ)\b\s*[:.#]*\s*(?<v>[\p{L}\d]*\d[\p{L}\d/\-]*)(?![^\s.,;:)])"),
        LegalRx = Rx(@"(?<!\p{L})(ооо|000|зао|оао|пао|ао|ип|тоо|чп|mmc|asc|qsc|ltd|llc|inc|corp|plc|gmbh|a\.\s*s|ltd\.?\s*sti|co\.|s\.a|sp\.\s*z)(?!\p{L})");
    static Regex Rx(string s) => new(s, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>How many of the words a receipt or invoice has are on this line.</summary>
    internal static int Labels(string fold) => (TaxRx.IsMatch(fold) ? 1 : 0) + (TotalRx.IsMatch(fold) || VatRx.IsMatch(fold) || PaidRx.IsMatch(fold) || NetRx.IsMatch(fold) ? 1 : 0) + (NumberLabel.IsMatch(fold) || BuyerRx.IsMatch(fold) || SellerRx.IsMatch(fold) ? 1 : 0);

    static readonly (string Code, Regex Is)[] Money =
    [
        ("AZN", Rx(@"₼|\bazn\b|\bmanat")), ("RUB", Rx(@"₽|\brub\b|\bруб\b|\bруб(\.|лей|ля)")), ("TRY", Rx(@"₺|(?-i:\bTRY\b)|(?<=\d\s?)tl\b")), ("EUR", Rx(@"€|\beur\b")), ("GBP", Rx(@"£|\bgbp\b")), ("AUD", Rx(@"(?-i:\bAUD\b)|\ba\$")), ("CAD", Rx(@"(?-i:\bCAD\b)")),
        ("UAH", Rx(@"₴|\buah\b|\bгрн")), ("KZT", Rx(@"₸|\bkzt\b|\bтенге")), ("GEL", Rx(@"₾|\bgel\b")), ("BYN", Rx(@"\bbyn\b")), ("PLN", Rx(@"\bpln\b|\bzł")), ("CHF", Rx(@"\bchf\b")), ("USD", Rx(@"\$|\busd\b")),
    ];

    static readonly string[] Months =
    [
        "jan|янв|yanv|oca", "feb|фев|fev|sub", "mar|мар|mart", "apr|апр|nis", "may|ма[йя]", "jun|июн|iyun|haz", "jul|июл|iyul|tem", "aug|авг|avq|agu", "sep|сен|sent|eyl", "oct|окт|okt|eki", "nov|ноя|noy|kas", "dec|дек|dek|ara",
    ];

    // ---------- the rules ----------

    internal static Paper Look(string file, PaperText source)
    {
        var p = new Paper { File = file, Source = source };
        var lines = source.Lines;
        var fold = lines.Select(l => Fold(l.Text)).ToList();
        string all = source.Text;
        bool comma = Comma(all);

        // whose number is whose: the buyer's stand on or under the buyer's line
        for (int i = 0; i < lines.Count && p.Tax.Length == 0; i++)
            foreach (Match m in TaxRx.Matches(fold[i]))
            {
                var buyer = BuyerRx.Match(fold[i]);
                if (buyer.Success && buyer.Index < m.Index || i > 0 && BuyerRx.IsMatch(fold[i - 1]) && !SellerRx.IsMatch(fold[i - 1])) continue;
                var v = m.Groups["v"].Value.Trim();
                int digits = v.Count(char.IsAsciiDigit);
                if (digits is < 7 or > 15) continue;
                p.Tax = v;
                // a digit lost in reading shows in the length
                var by = m.Groups[1].Value;
                if (Regex.IsMatch(by, "^(инн|инк)$") && digits is not (10 or 12) || by.StartsWith('v') && by.EndsWith("en") && digits != 10 || by == "vkn" && digits is not (10 or 11)) p.Notes["tax"] = L.T("{0} digits: some may be missing", digits);
                break;
            }

        Number(p, lines, fold);
        Dates(p, all);

        foreach (var (code, rx) in Money) if (rx.IsMatch(all)) { p.Currency = code; break; }
        if (p.Currency.Length == 0)
        {
            var (code, by) = fold.Any(f => Regex.IsMatch(f, @"\bv[o0]en\b")) ? ("AZN", "VÖEN") : fold.Any(f => Regex.IsMatch(f, @"\bинн\b")) ? ("RUB", "ИНН") : fold.Any(f => Regex.IsMatch(f, @"\b(vkn|topkdv|kdv)\b")) ? ("TRY", "KDV") : ("", "");
            if (code.Length > 0) { p.Currency = code; p.Notes["currency"] = L.T("Not printed: taken from the kind of tax number ({0})", by); }
        }

        Sums(p, lines, fold, comma);
        Seller(p, lines, fold);
        p.Items = Table(lines, fold, comma) ?? Till(lines, fold, comma);
        Check(p);
        return p;
    }

    static void Number(Paper p, IReadOnlyList<PaperText.Line> lines, List<string> fold)
    {
        // the text itself, with its case, at the place found in the folded one (folding keeps every letter's place)
        string At(int i, Group g) => lines[i].Text.Length == fold[i].Length ? lines[i].Text.Substring(g.Index, g.Length) : g.Value.ToUpperInvariant();
        foreach (var rx in new[] { NumberLabel, NumberLoose })
            for (int i = 0; i < lines.Count; i++)
            {
                if (TaxRx.IsMatch(fold[i]) && rx == NumberLoose) continue;
                foreach (Match m in rx.Matches(fold[i]))
                {
                    var g = m.Groups["v"];
                    if (!g.Value.Any(char.IsAsciiDigit) || Regex.IsMatch(g.Value, @"^\d{1,2}[./]\d") || fold[i].Length > g.Index + g.Length && fold[i][g.Index + g.Length] is '.' or ',' && Regex.IsMatch(fold[i][(g.Index + g.Length)..], @"^[.,]\d")) continue;
                    p.Number = At(i, g).Trim('-', '/');
                    return;
                }
            }
    }

    static void Dates(Paper p, string all)
    {
        var f = Fold(all);
        var found = new List<(int At, DateTime Day, string Raw, bool Either)>();
        void Add(Match m, string y, int mo, string d, bool either = false)
        {
            int year = int.Parse(y), day = int.Parse(d);
            if (year < 100) year += 2000;
            if (year is >= 1990 and < 2100 && mo is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, mo)) found.Add((m.Index, new(year, mo, day), m.Value, either));
        }
        foreach (Match m in Regex.Matches(f, @"(?<![\d.,/-])(\d{1,2})\s?([./-])\s?(\d{1,2})\s?\2\s?(\d{4}|\d{2})(?![\d/]|[.,-]\d)"))
        {
            int a = int.Parse(m.Groups[1].Value), b = int.Parse(m.Groups[3].Value);
            bool us = m.Groups[2].Value == "/" && (b > 12 || a <= 12 && Money[^1].Is.IsMatch(all));
            Add(m, m.Groups[4].Value, us ? a : b, us ? m.Groups[3].Value : m.Groups[1].Value, m.Groups[2].Value == "/" && a <= 12 && b <= 12 && a != b);
        }
        foreach (Match m in Regex.Matches(f, @"(?<!\d)(\d{4})[-./](\d{1,2})[-./](\d{1,2})(?!\d)")) Add(m, m.Groups[1].Value, int.Parse(m.Groups[2].Value), m.Groups[3].Value);
        for (int i = 0; i < 12; i++)
        {
            foreach (Match m in Regex.Matches(f, $@"(?<!\d)(\d{{1,2}})(?:st|nd|rd|th)?[\s.\-]*(?:{Months[i]})\p{{L}}*[\s.,\-]*(\d{{4}})(?!\d)")) Add(m, m.Groups[2].Value, i + 1, m.Groups[1].Value);
            foreach (Match m in Regex.Matches(f, $@"\b(?:{Months[i]})\p{{L}}*[\s.]*(\d{{1,2}})(?:st|nd|rd|th)?,?\s+(\d{{4}})(?!\d)")) Add(m, m.Groups[2].Value, i + 1, m.Groups[1].Value);
        }
        if (found.Count == 0) return;
        // the date of the paper, not the one to pay by or the day it was delivered
        var best = found.OrderBy(d => Regex.IsMatch(f[Math.Max(0, d.At - 24)..d.At], @"(due|pay\s*by|until|valid|срок|до|действ|son|odeme|delivery|достав)\w*\W*$") ? 1 : 0).ThenBy(d => d.At).First();
        (p.Date, p.DateRaw) = (best.Day, best.Raw);
        if (best.Either) p.Notes["date"] = L.T("Day and month could be the other way round: {0}", best.Raw);
    }

    static void Sums(Paper p, IReadOnlyList<PaperText.Line> lines, List<string> fold, bool comma)
    {
        // the amount stands at the end of the line, or alone on the next one
        Num? Last(int i)
        {
            if (Numbers(lines[i].Text, comma).Cast<Num?>().LastOrDefault() is { } n) return n;
            return i + 1 < lines.Count && !lines[i + 1].Text.Any(char.IsLetter) && Numbers(lines[i + 1].Text, comma) is { Count: 1 } one ? one[0] : null;
        }
        Num? strong = null, plain = null;
        for (int i = 0; i < lines.Count; i++)
        {
            if (TaxRx.IsMatch(fold[i])) continue;
            if (NetRx.IsMatch(fold[i])) { p.Net ??= Last(i); continue; }
            if (VatRx.IsMatch(fold[i]))
            {
                if (Regex.Match(fold[i], @"(\d{1,2}(?:[.,]\d)?)\s?%|%\s?(\d{1,2})") is { Success: true } r) p.Rate ??= double.Parse((r.Groups[1].Success ? r.Groups[1] : r.Groups[2]).Value.Replace(',', '.'), CultureInfo.InvariantCulture);
                if (Numbers(lines[i].Text, comma).Cast<Num?>().LastOrDefault() is { } v) p.Vat ??= v;
                continue;
            }
            var m = TotalRx.Match(fold[i]);
            if (!m.Success || PaidRx.IsMatch(fold[i])) continue;
            // the last of its kind: invoices repeat the sum of the lines before the one to pay
            if (Last(i) is { } t) { if (m.Groups["a"].Success) strong = t; else if (plain is not { } was || t.Value >= was.Value || Regex.IsMatch(fold[i], "^\\W*(yekun|всего)")) plain = t; }
        }
        p.Total = strong ?? plain;
        // "Cəmi 4 776,00 / Yekun 5 635,68": the first is the sum before tax
        if (strong is { } s && plain is { } b && b.Value < s.Value - .005) p.Net ??= b;
    }

    static void Seller(Paper p, IReadOnlyList<PaperText.Line> lines, List<string> fold)
    {
        static string Tidy(string s)
        {
            s = Regex.Replace(s, @"^\s*(000|OOO)(?=\s*[«""“„\p{L}])", "ООО");
            s = Regex.Replace(s, @"[,;]?\s*\b(ИНН|VÖEN|VOEN|КПП|VAT|Tax)\b.*$", "", RegexOptions.IgnoreCase);
            return Regex.Replace(s, @"\s+", " ").Trim(' ', ',', ':', ';', '-', '|', '_', '.', '~').Trim() is var t && Regex.IsMatch(s, @"\.\s*$") && t.Length > 0 && LegalRx.IsMatch(Fold(t + ".")) ? t + "." : t;
        }
        for (int i = 0; i < lines.Count; i++)
            if (SellerRx.Match(fold[i]) is { Success: true } m && lines[i].Text.Length == fold[i].Length && Tidy(lines[i].Text.Substring(m.Groups["v"].Index, m.Groups["v"].Length)) is { Length: > 2 } v) { p.Seller = v; return; }
        bool Fits(int i) => lines[i].Text.Count(char.IsLetter) >= 3 && !BuyerRx.IsMatch(fold[i]) && !TitleRx.IsMatch(fold[i]) && !TaxRx.IsMatch(fold[i]) && !NumberLabel.IsMatch(fold[i]);
        int top = Math.Min(lines.Count, 14);
        for (int i = 0; i < top; i++) if (Fits(i) && LegalRx.IsMatch(fold[i])) { p.Seller = Tidy(lines[i].Text); return; }
        for (int i = 0; i < Math.Min(top, 5); i++) if (Fits(i) && lines[i].Text.Count(char.IsAsciiDigit) < 4) { p.Seller = Tidy(lines[i].Text); return; }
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

    static bool Ends(string fold) => TotalRx.IsMatch(fold) || NetRx.IsMatch(fold) || VatRx.IsMatch(fold) || PaidRx.IsMatch(fold);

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
                cols.Add((Heads.FirstOrDefault(x => x.Is.IsMatch(name)).Col, lines[h].X1(c), lines[h].X2(c)));
            }
            var kinds = cols.Select(c => c.Col).Where(c => c != Col.None).Distinct().ToList();
            if (!kinds.Contains(Col.Sum) && !(kinds.Contains(Col.Price) && kinds.Contains(Col.Qty)) || kinds.Count < 3 && !(kinds.Count == 2 && kinds.Contains(Col.Name))) continue;
            // twice "sum" ("without VAT", "with VAT"): the last is what the line comes to
            var items = new List<Item>();
            int miss = 0;
            for (int i = h + 1; i < lines.Count && miss < 3; i++)
            {
                if (Ends(fold[i])) break;
                if (Row(lines[i], cols, comma) is { } item) { items.Add(item); miss = 0; }
                else if (items.Count > 0 && lines[i].Cells.Count == 1 && lines[i].Text.Any(char.IsLetter) && items[^1].Name.Length > 0 && miss == 0) items[^1] = items[^1] with { Name = items[^1].Name + " " + lines[i].Text }; // a name that runs on
                else if (!Regex.IsMatch(fold[i], @"^[\d\s.]+$")) miss++; // a row of column numbers is no miss
            }
            if (items.Count > 0) return items;
        }
        return null;
    }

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
        return new(code, name.Trim(), qty, at.GetValueOrDefault(Col.Unit, ""), price, sum);
    }

    [GeneratedRegex(@"(?<q>\d+(?:[.,]\d{1,3})?)\s*(?:шт|кг|л|kq|ed|ad|adet|kg|pcs|ea)?\.?\s*[xх×XХ@]\s*(?<p>\d[\d  ]*(?:[.,]\d{1,2})?)", RegexOptions.CultureInvariant)]
    private static partial Regex Times();

    /// <summary>A till's lines: "name  2 x 1.50   3.00", the amount at the right or on the next line, or only a name and an amount.</summary>
    static List<Item> Till(IReadOnlyList<PaperText.Line> lines, List<string> fold, bool comma)
    {
        var items = new List<Item>();
        int end = Enumerable.Range(0, lines.Count).FirstOrDefault(i => Ends(fold[i]) && !TaxRx.IsMatch(fold[i]), lines.Count);
        // they come after the heading: the numbers, the date, the address
        int from = 0;
        for (int i = 0; i < end; i++)
            if (TaxRx.IsMatch(fold[i]) || NumberLabel.IsMatch(fold[i]) || Regex.IsMatch(fold[i], @"\d{1,2}[./-]\d{1,2}[./-]\d{2,4}|\b\d{1,2}:\d\d\b")) from = i + 1;
        string pending = "";
        for (int i = from; i < end; i++)
        {
            var line = lines[i];
            var text = line.Text;
            var times = Times().Match(text);
            if (times.Success)
            {
                var name = text[..times.Index].Trim(' ', '-', '.', '|');
                if (name.Count(char.IsLetter) < 2) name = pending.Length > 0 ? pending : name;
                var rest = Numbers(text[(times.Index + times.Length)..], comma);
                var sum = rest.Count > 0 ? rest[^1] : (Num?)null;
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

    // ---------- does it add up? ----------

    static bool Near(double a, double b, double slack = .011) => Math.Abs(a - b) <= slack;

    internal static void Check(Paper p)
    {
        foreach (var k in new[] { "items", "total", "vat" }) p.Notes.Remove(k);
        foreach (var i in p.Items)
        {
            i.Note = "";
            if (i is { Qty: { } q, Price: { } pr, Sum: { } s })
            {
                double want = q.Value * pr.Value;
                // a price is rounded to a cent, so many pieces may be off by some
                if (!Near(want, s.Value, .011 + Math.Min(Math.Abs(q.Value) * .005, Math.Abs(s.Value) * .002))) i.Note = L.T("{0} × {1} is {2}, not {3}", q.Raw, pr.Raw, want.ToString("0.00", CultureInfo.InvariantCulture), s.Raw);
            }
            else if (i.Sum == null) i.Note = L.T("The amount wasn't found");
        }
        if (p.Total == null && !p.Empty) p.Notes["total"] = L.T("The total wasn't found");
        double lines = p.Items.Sum(i => i.Sum?.Value ?? 0);
        if (p.Items.Count > 0 && p.Total is { } t && p.Items.All(i => i.Sum != null))
        {
            bool ok = Near(lines, t.Value, .02) || p.Net is { } n && Near(lines, n.Value, .02) || p.Vat is { } v && Near(lines + v.Value, t.Value, .02);
            if (!ok) p.Notes["items"] = L.T("The lines add up to {0}, the total says {1}", lines.ToString("0.00", CultureInfo.InvariantCulture), t.Raw);
        }
        if (p is { Total: { } total, Vat: { } vat })
        {
            if (vat.Value > total.Value / 2) p.Notes["vat"] = L.T("More tax than the total allows");
            else if (p.Net is { } net && !Near(net.Value + vat.Value, total.Value, .02) && !Near(net.Value, total.Value, .02)) p.Notes["vat"] = L.T("{0} and the tax {1} don't make {2}", net.Raw, vat.Raw, total.Raw);
            // either in the total or on top of what the lines come to; on some papers not every line is taxed, so less is fine
            else if (p.Rate is > 0 and var r && vat.Value > total.Value * r / 100 + .02) p.Notes["vat"] = L.T("More than {0}% of the total", r.ToString("0.#", CultureInfo.InvariantCulture));
        }
    }

    /// <summary>This reading gives a paper whose sums all agree: digits read wrong wouldn't, so there is nothing left to try.</summary>
    internal static bool Sure(IReadOnlyList<PaperText.Line> lines) => Look("", new() { Lines = lines }) is var p && Sound(p) && p.Items.Count(i => i is { Qty: not null, Price: not null }) * 2 >= p.Items.Count && p.Date != null;

    /// <summary>The checks all held, and there was something to check.</summary>
    static bool Sound(Paper p) => p.Total != null && p.Items.Count > 0 && !p.Notes.ContainsKey("items") && p.Items.All(i => i.Note.Length == 0);
}
