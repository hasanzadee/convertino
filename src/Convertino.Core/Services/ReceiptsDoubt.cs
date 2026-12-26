using System.Globalization;
using System.Text.RegularExpressions;

namespace Convertino.Services;

// which amount is which, and how sure of it one can be: a value stands unmarked only when something else on the paper bears it out
public static partial class Receipts
{
    // ---------- the sums ----------

    static readonly Regex Balance = Rx(@"^\W*(balance|amount\s*due|остаток|к\s*доплате|остал\w*|qaliq|kalan)\b"),
        // "Total points 1350", "Всего наименований 3": a total, but not of money
        Counted = Rx(@"\b(points?|items?|articles?|qty|quantity|units|pcs|pieces|hours|weight|sav\w*|discount\w*|bonus\w*|баллов|балл\w*|бонус\w*|наименован\w*|позици\w*|количеств\w*|мест|вес|скид\w*|экономи\w*|bal|ballar|puan\w*|endirim\w*|indirim\w*|eded|adet|adedi|sayi|ceki|miqdar\w*|miktar\w*|urun\w*|mehsul\w*|gun|gece|дней|days|nights)\b"),
        OfTax = Rx(@"^\W*(total|итого|всего|cemi|yekun|toplam|summe|gesamt|totale)\s+(vat|tax|gst|ндс|e?dv|kdv|mwst|ust|tva|iva)\b"),
        Less = Rx(@"^\W*(discount|coupon|voucher|promo\w*|savings?|you\s*saved?|скидка|скидки|endirim\w*|indirim\w*|iskonto)\b"),
        More = Rx(@"^\W*(shipping|delivery(?!\s*(note|date|order))|postage|freight|handling|service\s*(charge|fee)|tip|gratuity|доставка|обслуживание|catdirilma|kargo|nakliye|servis\s*(ucreti|haqqi)|xidmet\s*haqqi)\b"),
        Rates = Rx(@"\b(rate|rates|exchange|equivalent|курс\w*|эквивалент\w*|mezenne\w*|kurs\w*|kur|ekvivalent\w*|karsiligi)\b");

    /// <summary>A line about a discount, "Di scount" too: engines put spaces where the letters stand apart.</summary>
    static bool Off(string fold) => Less.IsMatch(fold) || Less.IsMatch(Regex.Replace(fold, @"(?<=\p{L}) (?=\p{L})", ""));

    /// <summary>What the paper says it comes to, by how plainly it says so.</summary>
    readonly record struct Said(Num Value, int Rank, int Line, bool Several);

    static void Sums(Paper p, IReadOnlyList<PaperText.Line> lines, List<string> fold, bool comma)
    {
        // the amount stands at the end of the line, or alone on the next one
        (Num?, bool) Last(int i)
        {
            var here = Numbers(lines[i].Text, comma);
            // "Total USD 100.00 (AZN 170.00)": two amounts, and not net + tax = total
            if (here.Count > 0) return (here[^1], here.Count(n => n.Decimals == 2) > 1 && !(here.Count > 2 && Near(here[^3].Value + here[^2].Value, here[^1].Value, .02)));
            return i + 1 < lines.Count && !lines[i + 1].Text.Any(char.IsLetter) && Numbers(lines[i + 1].Text, comma) is { Count: 1 } one ? (one[0], false) : (null, false);
        }
        var said = new List<Said>();
        for (int i = 0; i < lines.Count; i++)
        {
            var f = fold[i];
            if (TaxRx.IsMatch(f)) continue;
            if (Off(f)) { if (Last(i).Item1 is { } d) p.Less += Math.Abs(d.Value); continue; }
            if (More.IsMatch(f)) { if (!Fuller(i) && Last(i).Item1 is { } d) p.More += d.Value; continue; }
            if (NetRx.IsMatch(f)) { if (Last(i) is ({ } net, var two)) { if (p.Net == null) { p.Net = net; if (two) p.Doubt("net", L.T("More than one amount on this line")); } else if (p.Net.Value.Value != net.Value) p.Doubt("net", L.T("The paper also says {0}", net.Raw)); } continue; }
            if (Vat(f) || OfTax.IsMatch(f))
            {
                if (Regex.Match(f, @"(\d{1,2}(?:[.,]\d{1,2})?)\s?%|%\s?(\d{1,2})") is { Success: true } r)
                {
                    var rate = double.Parse((r.Groups[1].Success ? r.Groups[1] : r.Groups[2]).Value.Replace(',', '.'), CultureInfo.InvariantCulture);
                    if (p.Rate is { } had && had != rate) p.Doubt("vat", L.T("More than one rate of tax: {0}% and {1}%", had, rate));
                    p.Rate ??= rate;
                }
                if (Last(i) is ({ } v, _) && Numbers(lines[i].Text, comma).Count > 0) { if (p.Vat == null || OfTax.IsMatch(f)) p.Vat = v; else if (p.Vat.Value.Value != v.Value) p.Doubt("vat", L.T("The paper also says {0}", v.Raw)); }
                else if (p.Vat == null) p.Doubt("vat", L.T("The amount of tax wasn't found"));
                continue;
            }
            if (Balance.IsMatch(f)) { if (Last(i) is ({ } due, var two)) said.Add(new(due, 2, i, two)); continue; }
            var m = TotalRx.Match(f);
            if (!m.Success || PaidRx.IsMatch(f)) continue;
            if (Last(i) is not ({ } t, var several)) continue;
            // "Всего наименований 3, на сумму 1 500,00" says both
            bool counted = Counted.IsMatch(f) && !(Regex.IsMatch(f, @"\b(на\s*сумму|amount|mebleg\w*|tutar\w*)\b") && t.Decimals == 2);
            if (counted) continue;
            // the sum of the paid tax of the paper ("Total 100.00 20.00 120.00") is worked out in Check
            said.Add(new(t, m.Groups["a"].Success ? 0 : 1, i, several));
            if (Apart(lines[i].Text, comma) is { } whole) said.Add(new(whole, m.Groups["a"].Success ? 0 : 1, i, false));
        }
        // "Cəmi 195.72" and further down, under a label that wasn't read, 219.40
        if (said.Count > 0) p.Below = lines.Skip(said.Max(x => x.Line) + 1).Where((l, i) => l.Text.Any(char.IsLetter) && !PaidRx.IsMatch(Fold(l.Text)) && !Counted.IsMatch(Fold(l.Text)) && !TaxRx.IsMatch(Fold(l.Text)) && !VatRx.IsMatch(Fold(l.Text)) && !Rates.IsMatch(Fold(l.Text)))
            .SelectMany(l => Numbers(l.Text, comma)).Where(n => n.Decimals == 2).ToList();
        p.Said = [.. said.Select(x => (x.Value, x.Rank, x.Several))];

        // "Shipping crate  2  15.00  30.00" is goods
        bool Fuller(int i) => Numbers(lines[i].Text, comma).Count > 1;
    }

    /// <summary>Which of the totals it is; needs the lines of the paper.</summary>
    static void Total(Paper p)
    {
        if (p.Said.Count == 0) return;
        var distinct = p.Said.DistinctBy(x => x.Value.Value).ToList();
        var best = p.Said.Where(x => x.Rank == 0).Select(x => (Num?)x.Value).LastOrDefault();
        var plain = p.Said.Where(x => x.Rank == 1).ToList();
        // the last of its kind: invoices repeat the sum of the lines before the one to pay
        if (best == null && plain.Count > 0) best = plain.MaxBy(x => x.Value.Value).Value;
        best ??= p.Said[^1].Value;
        // what the lines and the tax come to settles it, the greater when both the sum before tax and the one after are there
        var borne = distinct.Where(x => Borne(p, x.Value.Value)).ToList();
        if (borne.Count > 0 && borne.All(x => x.Value.Value != best.Value.Value)) best = borne.MaxBy(x => x.Value.Value).Value;
        else if (borne.Count > 1 && p.Vat is { } v && borne.Any(x => Near(x.Value.Value, best.Value.Value + v.Value, .02))) best = borne.First(x => Near(x.Value.Value, best.Value.Value + v.Value, .02)).Value;
        p.Total = best;
        // "Cəmi 4 776,00 / Yekun 5 635,68": the first is the sum before tax
        if (p.Net == null && p.Vat is { } tax) p.Net = distinct.Where(x => Near(x.Value.Value + tax.Value, best.Value.Value, .02)).Select(x => (Num?)x.Value).FirstOrDefault();
        if (p.Said.Any(x => x.Several && x.Value.Value == best.Value.Value) && !Borne(p, best.Value.Value)) p.Doubt("total", L.T("More than one amount on this line"));
        if (p.Below.FirstOrDefault(n => n.Value > best.Value.Value + .02 && n.Value < best.Value.Value * 2) is { Raw: not null } more) p.Doubt("total", L.T("A larger amount stands below it: {0}", more.Raw));
        // another total the sums don't account for: a balance, a second paper, a digit misread
        var other = distinct.Where(x => x.Value.Value != best.Value.Value && x.Value.Value != p.Net?.Value && !(x.Rank == 2 && Borne(p, best.Value.Value)) && !Near(x.Value.Value - p.Less + p.More, best.Value.Value, .02) && !(Borne(p, best.Value.Value) && Near(x.Value.Value, Sum(p), .02))).ToList();
        if (other.Count > 0) p.Doubt("total", L.T("The paper also says {0}", other[0].Value.Raw));
    }

    static double Sum(Paper p) => p.Items.Sum(i => i.Sum?.Value ?? 0);

    /// <summary>The lines, with discount, delivery and tax, or the sum before tax and the tax, make this amount.</summary>
    static bool Borne(Paper p, double total)
    {
        double vat = p.Vat?.Value ?? 0;
        bool Makes(double sum) => new[] { sum, sum - p.Less, sum + p.More, sum - p.Less + p.More }.Any(s => Near(s, total, .02) || vat != 0 && Near(s + vat, total, .02));
        if (p.Items.Count > 0 && p.Items.All(i => i.Sum != null) && Sum(p) != 0 && Makes(Sum(p))) return true;
        return p.Net is { } net && vat != 0 && new[] { net.Value, net.Value - p.Less, net.Value + p.More, net.Value - p.Less + p.More }.Any(s => Near(s + vat, total, .02));
    }

    // ---------- the currency ----------

    /// <summary>A sign that isn't one country's own: a guess, and shown as one.</summary>
    static readonly Regex Dollar = Rx(@"(?<![\p{L}])\$"), American = new(@"\bUSD\b|\bUS\s?\$|\b[A-Z]{2}\s+\d{5}(-\d{4})?\b|\bEIN\b", RegexOptions.CultureInvariant);

    static void Currency(Paper p, IReadOnlyList<PaperText.Line> lines, List<string> fold)
    {
        List<string> In(string s) => [.. Money.Where(m => m.Is.IsMatch(s)).Select(m => m.Code)];
        // a line about the rate of another currency says nothing about this paper's
        var by = lines.Select((l, i) => (Codes: Rates.IsMatch(fold[i]) ? [] : In(l.Text), Sum: (TotalRx.IsMatch(fold[i]) || Balance.IsMatch(fold[i]) || NetRx.IsMatch(fold[i])) && !Rates.IsMatch(fold[i]))).ToList();
        var totals = by.Where(x => x.Sum).SelectMany(x => x.Codes).Distinct().ToList();
        var all = by.SelectMany(x => x.Codes).GroupBy(c => c).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
        if (totals.Count > 0) p.Currency = totals[0]; else if (all.Count > 0) p.Currency = all[0];
        if (p.Currency.Length > 0)
        {
            var others = (totals.Count > 0 ? totals : all).Where(c => c != p.Currency).ToList();
            if (others.Count > 0) p.Doubt("currency", L.T("The paper also names {0}", string.Join(", ", others)));
            else if (p.Currency == "USD" && !American.IsMatch(p.Source.Text)) p.Doubt("currency", L.T("Only the sign $ is printed, which other dollars use too"));
            // engines take one sign for another, the same way every time
            else if (p.Source.Read && p.Currency is "USD" or "EUR" or "GBP" && !Regex.IsMatch(p.Source.Text, $@"\b{p.Currency}\b", RegexOptions.IgnoreCase)) p.Doubt("currency", L.T("Read from a sign alone, and signs are easily misread"));
            else if (totals.Count == 0 && all.Count == 1 && lines.Any(l => Rates.IsMatch(Fold(l.Text)) && In(l.Text).Count > 0)) p.Doubt("currency", L.T("The paper also names {0}", string.Join(", ", lines.Where(l => Rates.IsMatch(Fold(l.Text))).SelectMany(l => In(l.Text)).Distinct())));
            return;
        }
        var (code, from) = fold.Any(f => Regex.IsMatch(f, @"\bv[o0]en\b")) ? ("AZN", "VÖEN") : fold.Any(f => Regex.IsMatch(f, @"\bинн\b")) ? ("RUB", "ИНН") : fold.Any(f => Regex.IsMatch(f, @"\b(vkn|topkdv|kdv)\b")) ? ("TRY", "KDV") : ("", "");
        if (code.Length > 0) { p.Currency = code; p.Doubt("currency", L.T("Not printed: taken from the kind of tax number ({0})", from)); }
    }

    // ---------- does it add up? ----------

    static readonly Regex NoName = new(@"\d\s*\p{L}{0,5}\.?\s*[xхXХ×*]\s*\d[\d  ]*[.,]\d|^\W*\w{0,3}\s*[xхXХ×*]\s|\s[xхXХ×*]\s?\w{0,3}$|\d[.,]\d\d$|^\W*(шт|ед|pcs?|ədəd|eded|adet|ad|кг|kg|kq|l|л)\W*$|^[\d\s.,]*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Units as they are written; anything else on a picture is likely one of them misread.</summary>
    static readonly Regex Units = new(@"^(шт|штук[аи]?|ед|кг|г|гр|т|л|мл|м|см|мм|м2|м3|м²|м³|п\.?м|уп|упак|пач|кор|компл|набор|рул|бут|час|ч|усл|мес|pcs?|piece|pieces|ea|each|unit|units|kg|g|gr|t|l|ml|m|cm|mm|m2|m3|m²|m³|box|boxes|pack|packs|pkg|set|sets|roll|bottle|hour|hours|h|hrs?|day|days|month|ədəd|əd|kq|qr|q|litr|metr|qutu|bağlama|dəst|saat|ay|adet|ad|kutu|paket|takım|lt|metre|koli|şişe)\.?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The sum before tax, and not just the sum before a discount: with the tax it makes the total.</summary>
    static bool Untaxed(Paper p) => p is { Net: { } n, Vat: { } v, Total: { } t } && new[] { n.Value, n.Value - p.Less, n.Value + p.More, n.Value - p.Less + p.More }.Any(x => Near(x + v.Value, t.Value, .02));

    static bool Near(double a, double b, double slack = .011) => Math.Abs(a - b) <= slack;
    static string Two(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    internal static void Check(Paper p)
    {
        foreach (var k in new[] { "items", "sums" }) p.Notes.Remove(k);
        foreach (var i in p.Items)
        {
            (i.Note, i.Marks) = ("", Cell.None);
            if (i is { Qty: { } q, Price: { } pr, Sum: { } s })
            {
                double want = q.Value * pr.Value;
                // a price is rounded to a cent, so many pieces may be off by some
                if (!Near(want, s.Value, .011 + Math.Min(Math.Abs(q.Value) * .005, Math.Abs(s.Value) * .002))) i.Doubt(Cell.Numbers | Cell.Name, L.T("{0} × {1} is {2}, not {3}", q.Raw, pr.Raw, Two(want), s.Raw));
            }
            else if (i.Sum == null) i.Doubt(Cell.Sum, L.T("The amount wasn't found"));
            else if (i.Qty != null && i.Price == null) i.Doubt(Cell.Price, L.T("The price wasn't found"));
            else if (i.Price != null && i.Qty == null) i.Doubt(Cell.Qty, L.T("The quantity wasn't found"));
            if (i is { Qty: null, Price: null, Sum: not null } && p.Items.Count(x => x.Price != null) * 2 > p.Items.Count) i.Doubt(Cell.Qty | Cell.Price, L.T("The quantity and the price weren't found"));
            if (i.Name.Length == 0 && i.Code.Length == 0) i.Doubt(Cell.Name, L.T("No name was found"));
            // "3 pcs x 41.15", "pcs", "Tape 12 11.99": something of the line, but not what was bought
            else if (NoName.IsMatch(i.Name)) i.Doubt(Cell.Name, L.T("This may not be the name"));
        }
        // the same word for goods at different prices is a unit or a scrap: "pes" on every line
        foreach (var g in p.Items.Where(i => i.Name.Length > 0).GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 2 && g.Select(i => i.Price?.Value ?? i.Sum?.Value).Distinct().Count() > 2)) foreach (var i in g) i.Doubt(Cell.Name, L.T("This may not be the name"));
        if (p.Empty) return;
        if (p.Total == null) p.Doubt("total", L.T("The total wasn't found"));
        bool borne = p.Total is { } sum && Borne(p, sum.Value), lines = false;
        if (p.Items.Count == 0) p.Notes["items"] = L.T("The lines of the paper weren't found");
        else if (p.Items.Any(i => i.Sum == null)) p.Notes["items"] = L.T("A line without an amount: the lines can't be added up");
        else if (p.Total is { } t)
        {
            var all = Sum(p);
            lines = new[] { all, all - p.Less, all + p.More, all - p.Less + p.More }.Any(x => Near(x, t.Value, .02) || p.Vat is { } v && Near(x + v.Value, t.Value, .02)) || p.Net is { } n && Near(all, n.Value, .02);
            if (!lines) p.Notes["items"] = L.T("The lines add up to {0}, the total says {1}: a line may be missing or misread", Two(all), t.Raw);
        }
        else p.Notes["items"] = L.T("No total to check the lines against: some lines may be missing");
        // an amount nothing bears out, in a table that doesn't add up, may be the one that is wrong
        if (!lines) foreach (var i in p.Items) if (i.Sum != null && (i.Qty == null || i.Price == null)) i.Doubt(Cell.Sum, L.T("Nothing on the paper confirms it"));
        if (p.Total == null) foreach (var (key, n) in new[] { ("vat", p.Vat), ("net", p.Net) }) { if (n != null) p.Doubt(key, L.T("Nothing on the paper confirms it")); }
        if (p.Total is { } total)
        {
            if (!borne && p.Notes.ContainsKey("items")) p.Doubt("total", L.T("Nothing on the paper confirms it"));
            if (p.Vat is { } vat) Tax(p, total, vat);
            if (p.Net is { } net && !(p.Vat is { } w && Near(net.Value - p.Less + p.More + w.Value, total.Value, .02) || p.Vat is { } u && Near(net.Value + u.Value, total.Value, .02) || p.Items.Count > 0 && Near(net.Value, Sum(p), .02))) p.Doubt("net", L.T("Nothing on the paper confirms it"));
        }
    }

    /// <summary>The tax has to go with the total: its rate, or the sum before it.</summary>
    static void Tax(Paper p, Num total, Num vat)
    {
        double t = total.Value, v = vat.Value;
        // an account or tax number standing after the word
        if (vat.Decimals == 0 && v > t && Digits(vat.Raw).Length > 7) { p.Vat = null; p.Rate = null; p.Notes.Remove("vat"); p.Doubt("vat", L.T("The amount of tax wasn't found")); return; }
        bool adds = p.Net is { } n && (Near(n.Value + v, t, .02) || Near(n.Value - p.Less + p.More + v, t, .02)) || p.Items.Count > 0 && Near(Sum(p) - p.Less + p.More + v, t, .02);
        // what a rate makes, in the total or on top of it
        double[] Of(double r) => p.Net is { } b ? [t * r / (100 + r), b.Value * r / 100] : [t * r / (100 + r), (t - v) * r / 100];
        bool Goes(double r) => Of(r).Any(x => Near(x, v, .02 + .01 * p.Items.Count));
        if (Math.Abs(v) > Math.Abs(t) / 2) p.Doubt("vat", L.T("More tax than the total allows"));
        else if (p.Rate is { } r && r > 0 && !Goes(r)) p.Doubt("vat", L.T("{0}% of tax would be {1}", r.ToString("0.##", CultureInfo.InvariantCulture), Two(Of(r)[0])));
        else if (p.Rate == null && !adds && !new double[] { 5, 7, 7.5, 8, 9, 10, 12, 15, 16, 18, 19, 20, 21, 22, 23, 25 }.Any(Goes)) p.Doubt("vat", L.T("Nothing on the paper confirms it"));
        else if (p.Net is { } net && !adds && !Near(net.Value, t, .02)) p.Doubt("vat", L.T("{0} and the tax {1} don't make {2}", net.Raw, vat.Raw, total.Raw));
    }

    // ---------- was it read right? ----------

    static readonly Regex Broken = new(@"[|~{}\[\]\\<>^_¢©®¬¦§]|\p{IsCyrillic}[A-Za-zƏəıİ]|[A-Za-zƏəıİ]\p{IsCyrillic}|\p{L}[01](?=\p{Ll})|\p{Ll}\p{Lu}{1}\p{Ll}*(?!\p{L})(?<=\p{Ll}\p{Lu}\p{Ll}*)|[?!]\p{L}|[0oOоО]/[0oOоО]|(?<!\p{L})l[bcdfghjkmnpqrstvwxz]|\d\s*[1lIn]t?(?![\p{L}\d])(?<=\d\s*[lIn]t?|\d\s+1|\p{L}\s+11)|(?<!\p{L})\p{Lu}{2}\p{Ll}{2}|(?<=\p{Ll}\s+)I+$|\p{Ll}\d+(?!\p{L}|\d)|^\d{4,}\s|\s\d+t?$", RegexOptions.CultureInvariant);

    /// <summary>
    /// A picture can be misread without anything looking wrong. What the sums bear out stands; the rest has to come out the same when
    /// the picture is read a second time, and is marked otherwise.
    /// </summary>
    static void Doubts(Paper p)
    {
        if (!p.Source.Read) return;
        var words = p.Source.Again.Select(a => Bare(a.Text)).ToList();
        var numbers = p.Source.Again.Select(a => Regex.Replace(a.Text, "[  \u202F]", " ")).ToList();
        var lines = p.Source.Lines;
        static string Bare(string s) => string.Concat(s.ToLowerInvariant().Where(char.IsLetterOrDigit));
        // the least sure the engine was of the line's words this value is made of
        double Sure(string v) { var w = Bare(v); return w.Length == 0 ? 100 : lines.Where(l => Bare(l.Text).Contains(w, StringComparison.Ordinal)).Select(l => l.Cells.SelectMany(c => c).Where(x => Bare(x.Text) is { Length: > 0 } b && w.Contains(b, StringComparison.Ordinal)).Select(x => x.Sure).DefaultIfEmpty(0).Min()).DefaultIfEmpty(0).Max(); }
        bool Same(string v) => Bare(v) is { Length: > 0 } w && words.Any(a => a.Contains(w, StringComparison.Ordinal)) && Sure(v) >= 55;
        bool Text(string v) => Same(v) && !Broken.IsMatch(v);
        bool Digits(Num n) => numbers.Any(a => Regex.IsMatch(a, $@"(?<![\d.,]){Regex.Escape(Regex.Replace(n.Raw.TrimStart('-', '−', '–'), "[  \u202F]", " "))}(?!\d|[.,]\d)")) && Sure(n.Raw) >= 55;
        var twice = L.T("Read differently the second time");

        // a language whose letters the engine doesn't have: "Çörək" comes out as "Corek", the same every time
        var fold = lines.Select(l => Fold(l.Text)).ToList();
        string all = p.Source.Text;
        bool strange = !Regex.IsMatch(all, "[əƏ]") && fold.Any(f => Regex.IsMatch(f, @"\b(v[o0]en|e?dv|yekun|mebl\w*|cemi|manat|qaime|qebz)\b")) || !Regex.IsMatch(all, "[ışğİŞĞ]") && fold.Any(f => Regex.IsMatch(f, @"\b(vkn|kdv|topkdv|toplam|tutar|fatura)\b"));
        var letters = L.T("Read without some of the letters of its language");

        foreach (var i in p.Items) if (i.Name.Length > 0 && !i.Name.Any(char.IsLetter)) i.Doubt(Cell.Name, L.T("No name was found"));
        if (p.Seller.Length > 0) { if (!Text(p.Seller)) p.Doubt("seller", twice); else if (strange || Regex.IsMatch(p.Seller, @"\b(Sti|STI|A\.S)\b")) p.Doubt("seller", letters); }
        if (p.Tax.Length > 0 && !Same(p.Tax)) p.Doubt("tax", twice);
        if (p.Number.Length > 0 && !(Same(p.Number) && p.Source.Again.Any(a => a.Text.Contains(p.Number, StringComparison.Ordinal)))) p.Doubt("number", twice);
        if (p.Date != null && !Same(p.DateRaw)) p.Doubt("date", twice);
        // "Сахар-песок" read with Latin letters that look the same
        bool latin = all.Count(c => c is >= 'Ѐ' and <= 'ӿ') < all.Count(char.IsLetter) / 10;
        // a word more in the second reading, on the same line, next to what the first took for the whole name
        bool Longer(string name) => p.Source.Again.Any(a => Regex.IsMatch(a.Text, $@"(?<!\p{{L}})(\p{{L}}{{2,}}[ \t]{{1,2}}{Regex.Escape(name)}(?!\p{{L}})|{Regex.Escape(name)}[ \t]{{1,2}}(?!(шт|уп|ед|компл|pcs?|box|unit|[əae]d[əaeo]d|adet|qutu|kutu|кг|kg|kq)(?!\p{{L}}))\p{{L}}{{2,}})", RegexOptions.IgnoreCase));
        bool cyrillic = all.Count(c => c is >= 'Ѐ' and <= 'ӿ') > all.Count(char.IsLetter) / 2;
        // "391.44" cut to "391": the paper writes its amounts with cents
        bool cents = p.Items.SelectMany(i => new[] { i.Price, i.Sum }).Count(n => n is { Decimals: 2 }) * 2 > p.Items.Count;
        bool borne = p.Total is { } t && Borne(p, t.Value);
        foreach (var (key, n) in new[] { ("total", p.Total), ("net", p.Net), ("vat", p.Vat) }) if (n is { } x && !borne && !Digits(x)) p.Doubt(key, twice);
        foreach (var i in p.Items)
        {
            if (i.Name.Length > 0) { if (!Text(i.Name)) i.Doubt(Cell.Name, twice); else if (strange) i.Doubt(Cell.Name, letters); }
            if (i.Name.Length > 0 && (Longer(i.Name) || Regex.IsMatch(i.Name, @"^\d{1,3}[.)]?\s+\p{Lu}"))) i.Doubt(Cell.Name, twice);
            // "Ад kağıt"
            if (i.Name.Any(c => c is >= 'Ѐ' and <= 'ӿ') && Regex.IsMatch(i.Name, @"(?<!\p{L})(?=\p{L}*\p{Ll})[a-zA-ZğışçöüəİĞŞÇÖÜƏ]{3,}")) i.Doubt(Cell.Name, L.T("Read with the letters of another alphabet"));
            // "АА" on a battery may be either
            if (latin && i.Name.Any(c => c is >= 'Ѐ' and <= 'ӿ') || cyrillic && Regex.IsMatch(i.Name, @"(?<!\p{L})[АВСЕНКМОРТХУ]{2,3}(?!\p{L})")) i.Doubt(Cell.Name, L.T("Read with the letters of another alphabet"));
            if (cyrillic && i.Name.Any(char.IsLetter) && !i.Name.Any(c => c is >= 'Ѐ' and <= 'ӿ')) i.Doubt(Cell.Name, L.T("Read with the letters of another alphabet"));
            if (i.Code.Length > 0 && (!Same(i.Code) || !char.IsLetterOrDigit(i.Code[0]) || !char.IsLetterOrDigit(i.Code[^1]))) i.Doubt(Cell.Code, twice);
            if (i.Unit.Length > 0 && !Units.IsMatch(i.Unit)) i.Doubt(Cell.Unit, L.T("This may not be the unit"));
            if (cents) foreach (var (cell, n) in new[] { (Cell.Price, i.Price), (Cell.Sum, i.Sum) }) if (n is { Decimals: 0 }) i.Doubt(cell, L.T("Read without cents, unlike the rest"));
            // a lone amount may have landed in the wrong column
            if (i is { Qty: not null, Price: null }) i.Doubt(Cell.Qty, L.T("Nothing on the paper confirms it"));
            if (i is { Qty: not null, Price: not null, Sum: not null } && (i.Marks & Cell.Numbers) == 0) continue;
            foreach (var (cell, n) in new[] { (Cell.Qty, i.Qty), (Cell.Price, i.Price), (Cell.Sum, i.Sum) }) if (n is { } x && !(cell == Cell.Sum && borne) && !Digits(x)) i.Doubt(cell, twice);
        }
    }

    /// <summary>The check digits of a Russian INN, and the check letters of Irish and Spanish numbers: one digit read wrong shows. Null: this kind has none known here.</summary>
    static bool? Checks(string by, string number)
    {
        var d = number.Where(char.IsAsciiDigit).Select(c => c - '0').ToArray();
        int Of(int[] w) => w.Select((x, i) => x * d[i]).Sum() % 11 % 10;
        if (by == "инн") return d.Length == 10 ? Of([2, 4, 10, 3, 5, 9, 4, 6, 8]) == d[9] : d.Length == 12 ? Of([7, 2, 4, 10, 3, 5, 9, 4, 6, 8]) == d[10] && Of([3, 7, 2, 4, 10, 3, 5, 9, 4, 6, 8]) == d[11] : false;
        var plain = Regex.Replace(number, "[ -]", "").ToLowerInvariant();
        if (Regex.Match(plain, @"^(?:es)?([xyz]?)(\d{7,8})([a-z])$") is { Success: true } es && es.Groups[1].Length + es.Groups[2].Length == 8)
            return "trwagmyfpdxbnjzsqvhlcke"[int.Parse((es.Groups[1].Length > 0 ? (es.Groups[1].Value[0] - 'x').ToString(CultureInfo.InvariantCulture) : "") + es.Groups[2].Value, CultureInfo.InvariantCulture) % 23] == es.Groups[3].Value[0];
        if (Regex.Match(plain, @"^(?:ie)?\d{7}([a-w])([a-iw]?)$") is { Success: true } ie)
            return "wabcdefghijklmnopqrstuv"[(d.Select((x, i) => x * (8 - i)).Sum() + (ie.Groups[2].Value is [not 'w' and var c] ? 9 * (c - 'a' + 1) : 0)) % 23] == ie.Groups[1].Value[0];
        return null;
    }
}
