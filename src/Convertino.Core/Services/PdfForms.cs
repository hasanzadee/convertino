using System.Globalization;
using System.Text;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;

namespace Convertino.Services;

/// <summary>
/// AcroForm fields: read them, write the values back with a drawn appearance for each (so they show in every viewer, not only
/// in those that draw form fields themselves), or turn the whole form into plain page content.
/// </summary>
public static class PdfForms
{
    public enum FieldKind { Text, Check, Radio, Choice }

    /// <param name="View">Where it is on the page as shown: fractions from the top left.</param>
    /// <param name="State">Check boxes and radio buttons: the value this one stands for.</param>
    public sealed record Place(int Page, RectD View, string State);

    public sealed class Field
    {
        public required string Name { get; init; }
        public required string Label { get; init; }
        public required FieldKind Kind { get; init; }
        /// <summary>The text, the chosen option's value, or the "on" state; several choices are separated by new lines. Empty: nothing.</summary>
        public string Value { get; set; } = "";
        public List<(string Value, string Label)> Options { get; init; } = [];
        public bool Multiline { get; init; }
        public bool Password { get; init; }
        /// <summary>A choice that also takes other text.</summary>
        public bool Editable { get; init; }
        public bool Multi { get; init; }
        public bool List { get; init; }
        public bool ReadOnly { get; init; }
        public bool Required { get; init; }
        public int MaxLength { get; init; }
        public bool Comb { get; init; }
        public List<Place> Places { get; } = [];

        /// <summary>What a value looks like in the field: an option by its label, a password as dots.</summary>
        public string Shown(string value) => Password ? new string('*', value.Length)
            : Kind == FieldKind.Choice ? string.Join("\n", value.Split('\n').Select(v => Options.FirstOrDefault(o => o.Value == v).Label ?? v)) : value;

        internal PdfDictionary Dict { get; init; } = null!;
        internal List<PdfDictionary> Widgets { get; } = [];
        internal string Look { get; init; } = "";
        internal int Align { get; init; }
    }

    static PdfItem? See(PdfItem? i) => i is PdfReference r ? r.Value : i;
    static PdfDictionary? Dict(PdfDictionary? d, string key) => See(d?.Elements[key]) as PdfDictionary;
    static PdfArray? Array(PdfDictionary? d, string key) => See(d?.Elements[key]) as PdfArray;
    static string Str(PdfItem? i) => See(i) switch { PdfString s => s.Value, PdfName n => Name(n.Value), PdfStringObject s => s.Value, PdfNameObject n => Name(n.Value), _ => "" };
    static string Name(string n) => n.TrimStart('/');
    static double Num(PdfItem? i) => See(i) switch { PdfInteger n => n.Value, PdfReal r => r.Value, PdfLongInteger l => l.Value, PdfNumberObject => double.TryParse(See(i)!.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0, _ => 0 };
    /// <summary>The four numbers of a box: PDFsharp turns those it knows into its own type.</summary>
    static double[] Box(PdfDictionary d, string key) => See(d.Elements[key]) is PdfRectangle r ? [r.X1, r.Y1, r.X2, r.Y2] : [.. Items(Array(d, key)).Select(Num)];
    static List<PdfItem> Items(PdfArray? a) => a == null ? [] : [.. Enumerable.Range(0, a.Elements.Count).Select(i => See(a.Elements[i])).OfType<PdfItem>()];

    /// <summary>The form's fields that a person can fill in, in reading order.</summary>
    public static List<Field> Read(string path)
    {
        using var doc = PdfInk.Open(path);
        return Fields(doc);
    }

    static PdfDictionary? Form(PdfDocument doc) => Dict(doc.Internals.Catalog, "/AcroForm");

    static List<Field> Fields(PdfDocument doc)
    {
        var form = Form(doc);
        var page = new Dictionary<PdfDictionary, int>(ReferenceEqualityComparer.Instance);
        var frames = new List<PdfInk.Frame>();
        for (int p = 0; p < doc.PageCount; p++)
        {
            frames.Add(PdfInk.FrameOf(doc.Pages[p]));
            foreach (var a in Items(Array(doc.Pages[p], "/Annots")).OfType<PdfDictionary>()) page.TryAdd(a, p);
        }
        var list = new List<Field>();
        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        // what a field doesn't say itself it has from its parents
        void Walk(PdfDictionary f, string name, Dictionary<string, PdfItem> from, int depth)
        {
            if (depth > 30 || list.Count >= 5000 || !seen.Add(f)) return;
            var has = new Dictionary<string, PdfItem>(from);
            foreach (var k in new[] { "/FT", "/Ff", "/V", "/DA", "/Q", "/MaxLen", "/Opt", "/TU" }) if (See(f.Elements[k]) is { } v) has[k] = v;
            var part = Str(f.Elements["/T"]);
            if (part.Length > 0) name = name.Length > 0 ? name + "." + part : part;
            var kids = Items(Array(f, "/Kids")).OfType<PdfDictionary>().ToList();
            var fields = kids.Where(k => k.Elements.ContainsKey("/T") || k.Elements.ContainsKey("/Kids")).ToList();
            foreach (var k in fields) Walk(k, name, has, depth + 1);
            if (fields.Count > 0) return;
            string type = Str(has.GetValueOrDefault("/FT"));
            int flags = (int)Num(has.GetValueOrDefault("/Ff"));
            bool Flag(int bit) => (flags & 1 << bit - 1) != 0;
            if (type is not ("Tx" or "Btn" or "Ch") || type == "Btn" && Flag(17)) return; // signatures and push buttons
            var widgets = kids.Count > 0 ? kids : [f];
            var states = widgets.Select(OnState).ToList();
            var options = new List<(string, string)>();
            foreach (var o in Items(has.GetValueOrDefault("/Opt") as PdfArray).Take(2000))
                options.Add(o is PdfArray { Elements.Count: >= 2 } pair ? (Str(pair.Elements[0]), Str(pair.Elements[1])) : (Str(o), Str(o)));
            var kind = type == "Tx" ? FieldKind.Text : type == "Ch" ? FieldKind.Choice : Flag(16) || states.Distinct().Count() > 1 ? FieldKind.Radio : FieldKind.Check;
            if (kind == FieldKind.Radio) options = [.. states.Select((s, i) => (s, i < options.Count ? options[i].Item2 : s)).DistinctBy(s => s.Item1)];
            var value = has.GetValueOrDefault("/V") is PdfArray many ? string.Join('\n', Items(many).Select(Str)) : Str(has.GetValueOrDefault("/V"));
            if (type == "Btn" && (value == "Off" || !states.Contains(value))) value = states.Zip(widgets).FirstOrDefault(w => Str(w.Second.Elements["/AS"]) == w.First).First ?? "";
            var tip = Str(has.GetValueOrDefault("/TU"));
            var field = new Field
            {
                Name = name, Kind = kind, Value = value, Options = options, Dict = f,
                Label = tip.Length > 0 ? tip : System.Text.RegularExpressions.Regex.Replace(name.Split('.')[^1], @"\[\d+\]$", ""),
                ReadOnly = Flag(1), Required = Flag(2), Multiline = type == "Tx" && Flag(13), Password = type == "Tx" && Flag(14), Comb = type == "Tx" && Flag(25),
                List = type == "Ch" && !Flag(18), Editable = type == "Ch" && Flag(18) && Flag(19), Multi = type == "Ch" && !Flag(18) && Flag(22),
                MaxLength = type == "Tx" ? Math.Clamp((int)Num(has.GetValueOrDefault("/MaxLen")), 0, 100000) : 0,
                Look = Str(has.GetValueOrDefault("/DA")) is { Length: > 0 } da ? da : Str(form?.Elements["/DA"]), Align = (int)Num(has.GetValueOrDefault("/Q") ?? form?.Elements["/Q"]),
            };
            for (int i = 0; i < widgets.Count; i++)
            {
                field.Widgets.Add(widgets[i]);
                if (!page.TryGetValue(widgets[i], out int p) || Rect(widgets[i]) is not { } r || ((int)Num(widgets[i].Elements["/F"]) & 2) != 0) continue;
                field.Places.Add(new(p, frames[p].ToView(r.X, r.Y, r.X + r.Width, r.Y + r.Height), states[i]));
            }
            if (field.Places.Count > 0) list.Add(field);
        }
        foreach (var f in Items(Array(form, "/Fields")).OfType<PdfDictionary>()) Walk(f, "", [], 0);
        return [.. list.OrderBy(f => f.Places[0].Page).ThenBy(f => Math.Round(f.Places[0].View.Y * 60)).ThenBy(f => f.Places[0].View.X)];
    }

    static RectD? Rect(PdfDictionary w)
    {
        if (Box(w, "/Rect") is not [var x1, var y1, var x2, var y2]) return null;
        return new(Math.Min(x1, x2), Math.Min(y1, y2), Math.Abs(x2 - x1), Math.Abs(y2 - y1));
    }

    static string OnState(PdfDictionary w) =>
        Dict(Dict(w, "/AP"), "/N")?.Elements.Keys.Select(Name).FirstOrDefault(k => k != "Off") is { } k && Dict(Dict(w, "/AP"), "/N")!.Stream == null ? k : "Yes";

    /// <summary>
    /// Write a copy with these values (by the field's place in <see cref="Read"/>; the others keep theirs).
    /// Returns whether a digital signature in the file stopped being valid by that.
    /// </summary>
    public static bool Fill(string src, string dst, IReadOnlyDictionary<int, string> values, bool flatten, CancellationToken ct = default)
    {
        using var doc = PdfInk.Open(src);
        var form = Form(doc) ?? throw new IOException(L.En("This PDF has no form to fill in"));
        var fields = Fields(doc);
        bool complete = true;
        foreach (var (i, value) in values)
        {
            ct.ThrowIfCancellationRequested();
            if (i >= 0 && i < fields.Count) complete &= Set(doc, fields[i], value);
        }
        bool signed = Items(Array(form, "/Fields")).OfType<PdfDictionary>().Any(f => Str(f.Elements["/FT"]) == "Sig" && f.Elements.ContainsKey("/V"));
        if (flatten) Flatten(doc);
        else
        {
            // the values are drawn; a leftover XFA copy of the form would show Acrobat the old ones
            form.Elements.Remove("/XFA");
            if (complete) form.Elements.Remove("/NeedAppearances"); else form.Elements.SetBoolean("/NeedAppearances", true);
        }
        doc.Save(dst);
        return signed;
    }

    static bool Set(PdfDocument doc, Field f, string value)
    {
        if (f.Kind is FieldKind.Check or FieldKind.Radio)
        {
            var on = f.Kind == FieldKind.Radio ? f.Widgets.Select(OnState).FirstOrDefault(s => s == value) : value is "" or "Off" ? null : OnState(f.Widgets[0]);
            f.Dict.Elements["/V"] = new PdfName("/" + (on ?? "Off"));
            foreach (var w in f.Widgets)
            {
                var state = OnState(w);
                if (Rect(w) is { } r && Dict(Dict(w, "/AP"), "/N") is not { Stream: null }) Mark(doc, w, r, state, f.Kind == FieldKind.Radio);
                w.Elements["/AS"] = new PdfName("/" + (state == on ? state : "Off"));
            }
            return true;
        }
        value = value.Replace("\r\n", "\n").Replace('\r', '\n');
        if (f.Kind == FieldKind.Text && f.MaxLength > 0 && value.Length > f.MaxLength) value = value[..f.MaxLength];
        var picked = f.Multi ? value.Split('\n', StringSplitOptions.RemoveEmptyEntries) : [value];
        PdfString S(string s) => new(s, PdfStringEncoding.Unicode);
        if (f.Multi && picked.Length > 1) f.Dict.Elements["/V"] = new PdfArray(doc, [.. picked.Select(S)]); else f.Dict.Elements["/V"] = S(picked.FirstOrDefault() ?? "");
        f.Dict.Elements.Remove("/RV");
        if (f.Kind == FieldKind.Choice)
        {
            var at = picked.Select(v => f.Options.FindIndex(o => o.Value == v)).Where(i => i >= 0).Order().ToList();
            if (at.Count > 0) f.Dict.Elements["/I"] = new PdfArray(doc, [.. at.Select(i => new PdfInteger(i))]); else f.Dict.Elements.Remove("/I");
        }
        bool complete = true;
        foreach (var w in f.Widgets)
            if (Rect(w) is { Width: > 0, Height: > 0 } r)
            {
                var ap = new PdfDictionary(doc);
                ap.Elements["/N"] = Draw(doc, f, w, r, value, picked, ref complete).Reference;
                w.Elements["/AP"] = ap;
            }
        return complete;
    }

    static string Colour(PdfArray? a, string gray, string rgb, string cmyk) => a?.Elements.Count switch
    {
        1 => $"{string.Join(' ', Items(a).Select(x => PdfInk.F(Num(x))))} {gray}\n", 3 => $"{string.Join(' ', Items(a).Select(x => PdfInk.F(Num(x))))} {rgb}\n",
        4 => $"{string.Join(' ', Items(a).Select(x => PdfInk.F(Num(x))))} {cmyk}\n", _ => "",
    };

    /// <summary>The field's own background and border, w × h.</summary>
    static string Box(PdfDictionary widget, double w, double h, out double line, bool round = false)
    {
        var mk = Dict(widget, "/MK");
        string bg = Colour(Array(mk, "/BG"), "g", "rg", "k"), bc = Colour(Array(mk, "/BC"), "G", "RG", "K");
        line = bc.Length == 0 ? 0 : See(Dict(widget, "/BS")?.Elements["/W"]) is { } bw ? Math.Clamp(Num(bw), 0, 12) : 1;
        string Shape(double inset) => round ? Circle(w / 2, h / 2, Math.Min(w, h) / 2 - inset) : $"{PdfInk.F(inset)} {PdfInk.F(inset)} {PdfInk.F(w - inset * 2)} {PdfInk.F(h - inset * 2)} re\n";
        return "q\n" + (bg.Length > 0 ? bg + Shape(0) + "f\n" : "") + (line > 0 ? $"{bc}{PdfInk.F(line)} w\n{Shape(line / 2)}S\n" : "") + "Q\n";
    }

    static string Circle(double x, double y, double r)
    {
        double k = r * .5523;
        string P(params double[] v) => string.Join(' ', v.Select(PdfInk.F));
        return $"{P(x + r, y)} m {P(x + r, y + k, x + k, y + r, x, y + r)} c {P(x - k, y + r, x - r, y + k, x - r, y)} c {P(x - r, y - k, x - k, y - r, x, y - r)} c {P(x + k, y - r, x + r, y - k, x + r, y)} c h\n";
    }

    /// <summary>A tick or a dot for a button that came without a picture of its own.</summary>
    static void Mark(PdfDocument doc, PdfDictionary widget, RectD r, string state, bool radio)
    {
        double w = r.Width, h = r.Height, s = Math.Min(w, h), x = (w - s) / 2, y = (h - s) / 2;
        string P(double a, double b) => $"{PdfInk.F(x + a * s)} {PdfInk.F(y + b * s)}";
        var box = Box(widget, w, h, out _, radio);
        PdfDictionary Make(string ops)
        {
            var d = new PdfDictionary(doc);
            d.Elements.SetName("/Type", "/XObject");
            d.Elements.SetName("/Subtype", "/Form");
            d.Elements["/BBox"] = PdfInk.Box(doc, w, h);
            PdfInk.Fill(d, Encoding.ASCII.GetBytes(ops));
            doc.Internals.AddObject(d);
            return d;
        }
        var n = new PdfDictionary(doc);
        n.Elements["/" + state] = Make(box + (radio ? "q 0 g\n" + Circle(w / 2, h / 2, s * .25) + "f Q\n" : $"q 0 G {PdfInk.F(s * .12)} w 1 J 1 j {P(.22, .52)} m {P(.42, .28)} l {P(.78, .74)} l S Q\n")).Reference;
        n.Elements["/Off"] = Make(box).Reference;
        var ap = new PdfDictionary(doc);
        ap.Elements["/N"] = n;
        widget.Elements["/AP"] = ap;
    }

    static PdfDictionary Draw(PdfDocument doc, Field f, PdfDictionary widget, RectD r, string value, string[] picked, ref bool complete)
    {
        int turn = ((int)Num(Dict(widget, "/MK")?.Elements["/R"]) % 360 + 360) % 360;
        double w = turn is 90 or 270 ? r.Height : r.Width, h = turn is 90 or 270 ? r.Width : r.Height;
        var box = Box(widget, w, h, out var line);
        // "0 0 1 rg /Helv 12 Tf": colour and size, 0 = whatever fits
        double size = 0;
        XColor colour = XColors.Black;
        var look = f.Look.Split([' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries);
        double At(int i) => i >= 0 && double.TryParse(look[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
        int C(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);
        for (int i = 0; i < look.Length; i++)
            switch (look[i])
            {
                case "Tf": size = Math.Clamp(Math.Abs(At(i - 1)), 0, 300); break;
                case "g": colour = XColor.FromArgb(C(At(i - 1)), C(At(i - 1)), C(At(i - 1))); break;
                case "rg": colour = XColor.FromArgb(C(At(i - 3)), C(At(i - 2)), C(At(i - 1))); break;
                case "k": { double k = 1 - At(i - 1); colour = XColor.FromArgb(C((1 - At(i - 4)) * k), C((1 - At(i - 3)) * k), C((1 - At(i - 2)) * k)); break; }
            }
        double pad = Math.Min(Math.Max(line * 2, 2), Math.Min(w, h) / 4), room = Math.Max(1, w - pad * 2);
        string shown = f.Kind == FieldKind.Choice && !f.List ? f.Options.FirstOrDefault(o => o.Value == value).Label ?? value : f.Password ? new string('*', value.Length) : value;
        if (!f.Multiline) shown = shown.Replace('\n', ' ');
        shown = shown.Replace("\t", "    ");
        var all = f.List ? string.Concat(f.Options.Select(o => o.Label)) : shown;
        var brush = new XSolidBrush(colour);
        bool full = true;
        XFont Font(double s) => PdfInk.Font(all, s, out full);
        var form = PdfInk.Form(doc, w, h, g =>
        {
            g.IntersectClip(new XRect(Math.Min(line, w / 4), Math.Min(line, h / 4), Math.Max(.1, w - Math.Min(line, w / 4) * 2), Math.Max(.1, h - Math.Min(line, h / 4) * 2)));
            double Wide(string s, XFont font) => s.Length == 0 ? 0 : g.MeasureString(s, font).Width;
            double Left(double wide) => f.Align switch { 1 => (w - wide) / 2, 2 => w - pad - wide, _ => pad };
            if (f.List)
            {
                double s = size > 0 ? size : 10, step = s * 1.2;
                int fit = Math.Max(1, (int)((h - pad * 2) / step)), sel = f.Options.FindIndex(o => picked.Contains(o.Value));
                int top = sel < fit ? 0 : sel - fit + 1;
                var font = Font(s);
                for (int i = top; i < f.Options.Count && i < top + fit + 1; i++)
                {
                    double y = pad + (i - top) * step;
                    if (picked.Contains(f.Options[i].Value)) g.DrawRectangle(new XSolidBrush(XColor.FromArgb(153, 193, 218)), new XRect(line, y, w - line * 2, step));
                    if (f.Options[i].Label.Length > 0) g.DrawString(f.Options[i].Label, font, brush, new XPoint(pad, y + s * .95));
                }
                return;
            }
            if (shown.Trim().Length == 0) return;
            if (f.Comb && f.MaxLength > 0 && !f.Multiline)
            {
                double s = size > 0 ? size : Math.Clamp(h * .7, 4, 18), cell = w / f.MaxLength;
                var font = Font(s);
                int from = f.Align == 2 ? f.MaxLength - shown.Length : f.Align == 1 ? (f.MaxLength - shown.Length) / 2 : 0;
                for (int i = 0; i < shown.Length; i++)
                    if (shown[i] != ' ') { var c = shown[i].ToString(); g.DrawString(c, font, brush, new XPoint((from + i + .5) * cell - Wide(c, font) / 2, h / 2 + s * .36)); }
                return;
            }
            if (!f.Multiline)
            {
                double s = size > 0 ? size : Math.Clamp(h * .7, 4, 18), wide = Wide(shown, Font(s));
                // longer than the field: smaller rather than cut off
                if (wide > room) { s = Math.Max(3, s * room / wide); wide = Wide(shown, Font(s)); }
                g.DrawString(shown, Font(s), brush, new XPoint(Left(wide), h / 2 + s * .36));
                return;
            }
            for (double s = size > 0 ? size : 12; ; s *= .92)
            {
                var font = Font(s);
                var lines = Wrap(shown, room, t => Wide(t, font));
                if (lines.Count * s * 1.17 > h - pad * 2 && s > 3) continue;
                for (int i = 0; i < lines.Count; i++)
                    if (lines[i].Length > 0) g.DrawString(lines[i], font, brush, new XPoint(Left(Wide(lines[i], font)), pad + s * .92 + i * s * 1.17));
                return;
            }
        }, box, "/Tx BMC\nq\n", "Q\nEMC\n");
        if (turn != 0) form.Elements["/Matrix"] = new PdfArray(doc, [.. (turn switch { 90 => new[] { 0, 1, -1, 0, r.Width, 0 }, 180 => [-1, 0, 0, -1, r.Width, r.Height], _ => [0, -1, 1, 0, 0, r.Height] }).Select(v => new PdfReal(v))]);
        complete &= full;
        return form;
    }

    static List<string> Wrap(string text, double room, Func<string, double> wide)
    {
        var lines = new List<string>();
        foreach (var para in text.Split('\n'))
        {
            var line = "";
            foreach (var word in para.Split(' '))
            {
                var with = line.Length == 0 ? word : line + " " + word;
                if (line.Length == 0 || wide(with) <= room) line = with; else { lines.Add(line); line = word; }
                // a word wider than the field is broken
                while (line.Length > 1 && wide(line) > room)
                {
                    int cut = line.Length - 1;
                    while (cut > 1 && wide(line[..cut]) > room) cut = cut > 40 ? cut * 3 / 4 : cut - 1;
                    lines.Add(line[..cut]);
                    line = line[cut..];
                }
            }
            lines.Add(line);
        }
        return lines;
    }

    /// <summary>Every field's picture becomes part of its page, and the form is gone.</summary>
    static void Flatten(PdfDocument doc)
    {
        foreach (PdfPage page in doc.Pages)
        {
            var annots = Array(page, "/Annots");
            if (annots == null) continue;
            var ops = new StringBuilder();
            for (int i = annots.Elements.Count - 1; i >= 0; i--)
            {
                if (See(annots.Elements[i]) is not PdfDictionary a || Str(a.Elements["/Subtype"]) != "Widget") continue;
                annots.Elements.RemoveAt(i);
                if (((int)Num(a.Elements["/F"]) & 0x22) != 0 || Rect(a) is not { } r) continue; // hidden, or not for the screen
                var n = Dict(Dict(a, "/AP"), "/N");
                if (n is { Stream: null }) n = Dict(n, "/" + Str(a.Elements["/AS"]));
                if (n?.Stream == null) continue;
                // the form's box, through its matrix, onto the field's rectangle
                var b = Box(n, "/BBox");
                if (b.Length != 4) continue;
                var m = Items(Array(n, "/Matrix")).Select(Num).ToArray();
                if (m.Length != 6) m = [1, 0, 0, 1, 0, 0];
                var xs = new[] { (b[0], b[1]), (b[2], b[1]), (b[0], b[3]), (b[2], b[3]) }.Select(p => (X: p.Item1 * m[0] + p.Item2 * m[2] + m[4], Y: p.Item1 * m[1] + p.Item2 * m[3] + m[5])).ToList();
                double x0 = xs.Min(p => p.X), y0 = xs.Min(p => p.Y), bw = xs.Max(p => p.X) - x0, bh = xs.Max(p => p.Y) - y0;
                if (bw <= 0 || bh <= 0) continue;
                double sx = r.Width / bw, sy = r.Height / bh;
                n.Elements.SetName("/Subtype", "/Form");
                ops.Insert(0, $"q {PdfInk.F(sx)} 0 0 {PdfInk.F(sy)} {PdfInk.F(r.X - x0 * sx)} {PdfInk.F(r.Y - y0 * sy)} cm {PdfInk.Use(page, "/XObject", n)} Do Q\n");
            }
            if (ops.Length > 0) PdfInk.Append(page, ops.ToString(), raw: true);
        }
        doc.Internals.Catalog.Elements.Remove("/AcroForm");
    }

    public static async Task Run(Job job, IReadOnlyDictionary<int, string> values, bool flatten)
    {
        var src = job.Inputs[0];
        var dst = Paths.Beside(src, "pdf", "(filled)");
        bool signed = await Task.Run(() => Fill(src, dst, values, flatten, job.Token), job.Token);
        job.Outputs.Add(dst);
        job.Summary = L.N(values.Count, "{0} field filled in", "{0} fields filled in") + (signed ? " · " + L.T("its digital signature is no longer valid") : "");
        job.Saved = 0;
    }
}
