using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Convertino.Services;

/// <summary>
/// DOCX, XLSX and PPTX → HTML that prints like the original, with no office suite: styles and their inheritance, numbering,
/// tables, pictures, headers, sheets with formats and merged cells, slides with their master, theme colours and shapes.
/// Charts are drawn by <see cref="Charts"/> for a page that prints, and listed as a table for text. Not drawn: equations, WordArt, animations, tracked changes (shown as accepted).
/// </summary>
public static class Ooxml
{
    static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    static double D(string? s, double or = 0) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : or;

    static Dictionary<string, (string Target, string Type, bool External)> Rels(ZipArchive z, string part)
    {
        int cut = part.LastIndexOf('/');
        var root = Docs.Xml(Docs.Entry(z, part[..(cut + 1)] + "_rels/" + part[(cut + 1)..] + ".rels"));
        var map = new Dictionary<string, (string, string, bool)>();
        foreach (var r in root.K("Relationship"))
        {
            bool ext = r.A("TargetMode") == "External";
            map[r.A("Id")] = (ext ? r.A("Target") : Docs.Resolve(part, r.A("Target")), r.A("Type").Split('/')[^1], ext);
        }
        return map;
    }

    static string MainPart(ZipArchive z, string or) =>
        Docs.Xml(Docs.Entry(z, "_rels/.rels")).K("Relationship").FirstOrDefault(r => r.A("Type").EndsWith("/officeDocument", StringComparison.Ordinal)) is { } r ? r.A("Target").TrimStart('/') : or;

    static bool On(XElement? e) => e != null && e.A("val") is not ("0" or "false" or "none" or "off");

    static string Font(string f) => f.Length == 0 ? "" : $"font-family:'{Regex.Replace(f, "[^\\w \\-.]", "")}',Calibri,Carlito,'Segoe UI',Arial,'Liberation Sans',sans-serif;";
    static string Hex(string c) => Regex.IsMatch(c, "^[0-9A-Fa-f]{6}$") ? "#" + c : "";

    // ================= Word =================

    /// <summary>Paragraph and run properties merged from defaults, style chain and the element itself.</summary>
    sealed class Props : Dictionary<string, XElement>
    {
        public void Add(XElement? pr) { foreach (var e in pr?.Elements() ?? []) if (e.Name.LocalName is not ("rPr" or "sectPr")) { if (e.Name.LocalName is "spacing" or "ind" or "rFonts" && TryGetValue(e.Name.LocalName, out var old)) { var m = new XElement(old); foreach (var a in e.Attributes()) m.SetAttributeValue(a.Name, a.Value); this[e.Name.LocalName] = m; } else this[e.Name.LocalName] = e; } }
        public XElement? Get(string k) => TryGetValue(k, out var v) ? v : null;
        public Props Copy() { var p = new Props(); foreach (var (k, v) in this) p[k] = v; return p; }
    }

    public static string Word(string src, bool draw = false)
    {
        using var z = ZipFile.OpenRead(src);
        var part = MainPart(z, "word/document.xml");
        var doc = Docs.Xml(Docs.Entry(z, part)) ?? throw new IOException(L.En("This document is damaged"));
        var mainRels = Rels(z, part);
        string? Rel(string type) => mainRels.Values.FirstOrDefault(r => r.Type == type).Target;
        XElement? Part(string type) => Rel(type) is { } t ? Docs.Xml(Docs.Entry(z, t)) : null;
        var styles = Part("styles");
        var byId = styles.K("style").GroupBy(s => s.A("styleId")).ToDictionary(g => g.Key, g => g.First());
        var normal = styles.K("style").FirstOrDefault(s => s.A("type") == "paragraph" && s.A("default") is "1" or "true").A("styleId");
        var theme = Part("theme");
        var colors = new Theme(theme, Part("settings").One("clrSchemeMapping") is { } map ? new XElement("m", map.Attributes().Select(a => new XAttribute(a.Name.LocalName, a.Value switch { "dark1" => "dk1", "light1" => "lt1", "dark2" => "dk2", "light2" => "lt2", var o => o }))) : null);
        string major = theme.One("themeElements", "fontScheme", "majorFont", "latin").A("typeface"), minor = theme.One("themeElements", "fontScheme", "minorFont", "latin").A("typeface");
        var numbering = Part("numbering");
        var nums = numbering.K("num").GroupBy(n => n.A("numId")).ToDictionary(g => g.Key, g => g.First());
        var abstracts = numbering.K("abstractNum").GroupBy(n => n.A("abstractNumId")).ToDictionary(g => g.Key, g => g.First());
        var counters = new Dictionary<string, int[]>();
        var notes = new List<string>();
        var noteParts = new Dictionary<string, XElement?> { ["footnote"] = Part("footnotes"), ["endnote"] = Part("endnotes") };

        IEnumerable<XElement> Chain(string id)
        {
            var list = new List<XElement>();
            for (int i = 0; i < 20 && byId.TryGetValue(id, out var s) && !list.Contains(s); i++) { list.Add(s); id = s.One("basedOn").A("val"); }
            list.Reverse();
            return list;
        }

        string RunCss(Props p)
        {
            var sb = new StringBuilder();
            var fonts = p.Get("rFonts");
            var f = fonts.A("asciiTheme") is { Length: > 0 } th ? th.StartsWith("major", StringComparison.Ordinal) ? major : minor : fonts.A("ascii") is { Length: > 0 } a ? a : fonts.A("hAnsi");
            sb.Append(Font(f));
            if (D(p.Get("sz").A("val")) is > 0 and var sz) sb.Append($"font-size:{F(sz / 2)}pt;");
            if (p.Get("b") is { } b) sb.Append(On(b) ? "font-weight:bold;" : "font-weight:normal;");
            if (p.Get("i") is { } i) sb.Append(On(i) ? "font-style:italic;" : "font-style:normal;");
            var line = (On(p.Get("u")) ? "underline " : "") + (On(p.Get("strike")) || On(p.Get("dstrike")) ? "line-through" : "");
            if (line.Length > 0) sb.Append($"text-decoration:{line.Trim()};");
            if (Hex(p.Get("color").A("val")) is { Length: > 0 } c) sb.Append($"color:{c};");
            if (On(p.Get("caps"))) sb.Append("text-transform:uppercase;");
            if (On(p.Get("smallCaps"))) sb.Append("font-variant:small-caps;");
            if (p.Get("vertAlign").A("val") is ("superscript" or "subscript") and var va) sb.Append($"vertical-align:{(va == "superscript" ? "super" : "sub")};font-size:smaller;");
            var hl = p.Get("highlight").A("val") switch { "yellow" => "#ff0", "green" => "#0f0", "cyan" => "#0ff", "magenta" => "#f0f", "blue" => "#00f", "red" => "#f00", "darkYellow" => "#808000", "lightGray" => "#d3d3d3", "darkGray" => "#a9a9a9", "black" => "#000", _ => Hex(p.Get("shd").A("fill")) };
            if (hl.Length > 0) sb.Append($"background:{hl};");
            if (D(p.Get("spacing").A("val")) is var ls && ls != 0) sb.Append($"letter-spacing:{F(ls / 20)}pt;");
            return sb.ToString();
        }

        static string Side(XElement? b) => b == null || b.A("val") is "nil" or "none" or "" ? "none" : $"{F(Math.Max(.5, D(b.A("sz"), 4) / 8))}pt {(b.A("val") switch { "dashed" => "dashed", "dotted" => "dotted", "double" => "double", _ => "solid" })} {(Hex(b.A("color")) is { Length: > 0 } c ? c : "#000")}";

        string Number(string numId, int lvl, out string indent)
        {
            indent = "";
            if (!nums.TryGetValue(numId, out var num) || !abstracts.TryGetValue(num.One("abstractNumId").A("val"), out var abs)) return "";
            if (abs.One("numStyleLink").A("val") is { Length: > 0 } link && byId.TryGetValue(link, out var ls) && ls.One("pPr", "numPr", "numId").A("val") is { Length: > 0 } other && other != numId && nums.TryGetValue(other, out var on) && abstracts.TryGetValue(on.One("abstractNumId").A("val"), out var oa)) abs = oa;
            XElement? Level(int l) => num.K("lvlOverride").FirstOrDefault(o => o.A("ilvl") == l.ToString()).One("lvl") ?? abs.K("lvl").FirstOrDefault(x => x.A("ilvl") == l.ToString());
            int Start(int l) => (int)D(num.K("lvlOverride").FirstOrDefault(o => o.A("ilvl") == l.ToString()).One("startOverride").A("val") is { Length: > 0 } so ? so : Level(l).One("start").A("val"), 1);
            if (Level(lvl) is not { } lv) return "";
            var key = num.K("lvlOverride").Any(o => o.One("startOverride") != null) ? "n" + numId : "a" + abs.A("abstractNumId");
            if (!counters.TryGetValue(key, out var c)) counters[key] = c = [.. Enumerable.Repeat(int.MinValue, 10)];
            c[lvl] = c[lvl] == int.MinValue ? Start(lvl) : c[lvl] + 1;
            for (int i = lvl + 1; i < 10; i++) c[i] = int.MinValue;
            var ind = lv.One("pPr", "ind");
            double left = D(ind.A("left") is { Length: > 0 } x ? x : ind.A("start")) / 20, hang = D(ind.A("hanging")) / 20;
            indent = $"margin-left:{F(left)}pt;text-indent:-{F(hang)}pt;";
            var fmt = lv.One("numFmt").A("val");
            var text = lv.One("lvlText").A("val");
            if (fmt == "none") return "";
            // Symbol / Wingdings bullets live in the private area
            if (fmt == "bullet") return text.Length == 0 ? "" : text[0] switch { >= '\uF000' and var pc => ((int)pc & 0xFF) switch { 0xB7 => "•", 0xA7 => "▪", 0xFC => "✓", 0xD8 => "➢", 0x76 => "❖", 0x71 => "❑", 0x6F => "□", _ => "•" }, 'o' => "◦", _ => text };
            return Regex.Replace(text, "%([1-9])", m =>
            {
                int l = m.Groups[1].Value[0] - '1', v = c[l] == int.MinValue ? Start(l) : c[l];
                return Counter(v, On(lv.One("isLgl")) ? "decimal" : Level(l).One("numFmt").A("val"));
            });
        }

        string Picture(XElement holder, Dictionary<string, (string Target, string Type, bool External)> rels)
        {
            var sb = new StringBuilder();
            // (a picture inside a text box is drawn with the box)
            foreach (var blip in holder.Descendants().Where(e => e.Name.LocalName is "blip" or "imagedata" && !e.Ancestors().TakeWhile(a => a != holder).Any(a => a.Name.LocalName == "txbxContent")))
            {
                var id = blip.Name.LocalName == "blip" ? blip.A("embed") : blip.A("id");
                var u = rels.TryGetValue(id, out var r) && !r.External ? Docs.Inline(r.Target, Docs.Entry(z, r.Target)) : null;
                if (u == null && !Docs.KeepLost) continue;
                var ext = holder.Descendants().FirstOrDefault(e => e.Name.LocalName == "extent");
                var style = holder.Descendants().FirstOrDefault(e => e.Name.LocalName == "shape").A("style");
                double w = D(ext.A("cx")) / 12700, h = D(ext.A("cy")) / 12700;
                if (ext == null && Regex.Match(style, @"width:([\d.]+)pt.*?height:([\d.]+)pt") is { Success: true } m) { w = D(m.Groups[1].Value); h = D(m.Groups[2].Value); }
                var pos = holder.Descendants().FirstOrDefault(e => e.Name.LocalName == "anchor");
                bool wrap = pos != null && pos.Elements().Any(e => e.Name.LocalName is "wrapSquare" or "wrapTight" or "wrapThrough");
                var side = pos.One("positionH", "align")?.Value ?? "";
                var css = wrap ? $"float:{(side == "right" || D(pos.One("positionH", "posOffset")?.Value) > 2500000 ? "right" : "left")};margin:4pt 8pt;" : "";
                if (u == null) { sb.Append(Docs.Lost(r.Target ?? id, w > 0 ? $"width:{F(w)}pt;height:{F(h)}pt" : "")); continue; }
                sb.Append($"<img src=\"{u}\" style=\"{(w > 0 ? $"width:{F(w)}pt;" : "")}{(h > 0 ? $"aspect-ratio:{F(w)}/{F(h)};" : "")}{css}\">");
            }
            return sb.ToString();
        }

        string Runs(XElement p, Props basis, Dictionary<string, (string Target, string Type, bool External)> rels, int depth)
        {
            var sb = new StringBuilder();
            bool instr = false;
            foreach (var e in p.Elements())
                switch (e.Name.LocalName)
                {
                    case "r":
                    {
                        var rp = basis.Copy();
                        if (e.One("rPr", "rStyle").A("val") is { Length: > 0 } rs) foreach (var s in Chain(rs)) rp.Add(s.One("rPr"));
                        rp.Add(e.One("rPr"));
                        if (On(rp.Get("vanish"))) continue;
                        var t = new StringBuilder();
                        foreach (var c in e.Elements())
                            switch (c.Name.LocalName)
                            {
                                case "t" when !instr: t.Append(Html.Esc(c.Value)); break;
                                case "tab": t.Append("<span class=\"tab\"></span>"); break;
                                case "br": t.Append(c.A("type") == "page" ? "<span class=\"pb\"></span>" : "<br>"); break;
                                case "cr": t.Append("<br>"); break;
                                case "noBreakHyphen": t.Append('‑'); break;
                                case "sym": t.Append(((int)(uint.TryParse(c.A("char"), NumberStyles.HexNumber, null, out var ch) ? ch : 0) & 0xFF) switch { 0xFC => "✓", 0xFE => "☑", 0xA8 => "☐", 0xE0 => "→", _ => "•" }); break;
                                case "fldChar": instr = c.A("fldCharType") == "begin" || instr && c.A("fldCharType") != "separate" && c.A("fldCharType") != "end"; break;
                                case "drawing" or "pict" or "object": t.Append(Drawing(c, rels, depth)); break;
                                case "AlternateContent": t.Append(Drawing(c.One("Choice") ?? c, rels, depth)); break;
                                case "footnoteReference" or "endnoteReference":
                                {
                                    var kind = c.Name.LocalName[..^9];
                                    var note = noteParts[kind].K(kind).FirstOrDefault(n => n.A("id") == c.A("id"));
                                    if (note == null || depth > 3) break;
                                    notes.Add("");
                                    int no = notes.Count;
                                    notes[no - 1] = Blocks(note, Rels(z, Rel(kind + "s") ?? ""), depth + 1);
                                    t.Append($"<sup class=\"fn\">{no}</sup>");
                                    break;
                                }
                            }
                        if (t.Length == 0) continue;
                        var css = RunCss(rp);
                        sb.Append(css.Length > 0 ? $"<span style=\"{css}\">{t}</span>" : t.ToString());
                        break;
                    }
                    case "hyperlink":
                    {
                        var inner = Runs(e, basis, rels, depth);
                        sb.Append(rels.TryGetValue(e.A("id"), out var r) && r.External && Regex.IsMatch(r.Target, "^(https?|mailto):", RegexOptions.IgnoreCase) ? $"<a href=\"{Html.Esc(r.Target)}\" style=\"color:inherit;text-decoration:inherit\">{inner}</a>" : inner);
                        break;
                    }
                    case "ins" or "smartTag" or "fldSimple" or "moveTo" or "customXml": sb.Append(Runs(e, basis, rels, depth)); break;
                    case "sdt": if (e.One("sdtContent") is { } sc) sb.Append(Runs(sc, basis, rels, depth)); break;
                    case "oMath" or "oMathPara": sb.Append("<i>" + Formula(e) + "</i>"); break;
                }
            return sb.ToString();
        }

        // raised, lowered and divided parts stay apart: 10⁶ isn't 106
        static string Formula(XElement e) => e.Name.LocalName switch
        {
            "t" => Html.Esc(e.Value), "sup" when e.Parent!.Name.LocalName is "sSup" or "sSubSup" => "<sup>" + Inner(e) + "</sup>", "sub" when e.Parent!.Name.LocalName is "sSub" or "sSubSup" => "<sub>" + Inner(e) + "</sub>",
            "den" => "/" + Inner(e), _ => Inner(e),
        };
        static string Inner(XElement e) => string.Concat(e.Elements().Select(Formula));

        string Drawing(XElement c, Dictionary<string, (string Target, string Type, bool External)> rels, int depth)
        {
            var pic = Picture(c, rels);
            // text boxes
            if (depth < 4)
                foreach (var box in c.Descendants().Where(e => e.Name.LocalName == "txbxContent" && !e.Ancestors().Any(a => a.Name.LocalName == "Fallback")))
                    pic += $"<span class=\"box\">{Blocks(box, rels, depth + 1)}</span>";
            // SmartArt: its words, in the order they were typed
            if (c.Descendants().FirstOrDefault(e => e.Name.LocalName == "relIds").A("dm") is { Length: > 0 } dm && rels.TryGetValue(dm, out var art) && Docs.Xml(Docs.Entry(z, art.Target)) is { } data)
                pic += "<span class=\"box\">" + string.Concat(data.One("ptLst").K("pt").Where(p => p.A("type") is "" or "node" or "asst").SelectMany(p => p.One("t").K("p")).Select(p => string.Concat(p.Descendants().Where(t => t.Name.LocalName == "t").Select(t => t.Value))).Where(t => t.Trim().Length > 0).Select(t => $"<p>{Html.Esc(t)}</p>")) + "</span>";
            if (c.Descendants().FirstOrDefault(e => e.Name.LocalName == "chart" && e.A("id").Length > 0) is { } ch && rels.TryGetValue(ch.A("id"), out var r))
            {
                var ext = c.Descendants().FirstOrDefault(e => e.Name.LocalName == "extent");
                pic += Chart(ChartPart(z, r.Target), draw ? colors : null, D(ext.A("cx"), 5486400) / 12700, D(ext.A("cy"), 3200400) / 12700);
            }
            return pic;
        }

        string Paragraph(XElement p, Props? table, Dictionary<string, (string Target, string Type, bool External)> rels, int depth)
        {
            var ppr = p.One("pPr");
            var id = ppr.One("pStyle").A("val") is { Length: > 0 } s ? s : normal;
            var pp = new Props();
            var rp = new Props();
            pp.Add(styles.One("docDefaults", "pPrDefault", "pPr"));
            rp.Add(styles.One("docDefaults", "rPrDefault", "rPr"));
            if (table != null) foreach (var (k, v) in table) (k is "spacing" or "jc" or "ind" ? pp : rp)[k] = v;
            string head = "p";
            foreach (var st in Chain(id))
            {
                pp.Add(st.One("pPr"));
                rp.Add(st.One("rPr"));
                if (st.One("pPr", "outlineLvl").A("val") is { Length: 1 } ol && ol[0] < '6') head = "h" + (ol[0] - '0' + 1);
            }
            pp.Add(ppr);
            if (ppr.One("outlineLvl").A("val") is { Length: 1 } own && own[0] < '6') head = "h" + (own[0] - '0' + 1);
            var css = new StringBuilder();
            string bullet = "";
            var np = pp.Get("numPr");
            if (np != null && np.One("numId").A("val") is { Length: > 0 } nid && nid != "0")
            {
                int lvl = Math.Clamp((int)D(np.One("ilvl").A("val")), 0, 8);
                var mark = Number(nid, lvl, out var ind);
                css.Append(ind);
                if (mark.Length > 0) bullet = $"<span class=\"num\" style=\"min-width:{Regex.Match(ind, @"text-indent:-([\d.]+)pt").Groups[1].Value}pt\">{Html.Esc(mark)}</span>";
            }
            var sp = pp.Get("spacing");
            // "don't add space between paragraphs of the same style"
            bool tight = On(pp.Get("contextualSpacing"));
            string StyleOf(XElement? n) => n?.Name.LocalName != "p" ? "" : n.One("pPr", "pStyle").A("val") is { Length: > 0 } v ? v : normal;
            double before = tight && StyleOf(p.ElementsBeforeSelf().LastOrDefault()) == id ? 0 : D(sp.A("before")) / 20, after = tight && StyleOf(p.ElementsAfterSelf().FirstOrDefault()) == id ? 0 : D(sp.A("after")) / 20;
            css.Append($"margin-top:{F(before)}pt;margin-bottom:{F(after)}pt;");
            if (D(sp.A("line")) is > 0 and var line) css.Append(sp.A("lineRule") is "exact" or "atLeast" ? $"line-height:{F(line / 20)}pt;" : $"line-height:{F(line / 240 * 1.17)};");
            // an indent written on the paragraph wins over the list's
            if ((ppr.One("ind") ?? (np == null ? pp.Get("ind") : null)) is { } i)
            {
                double left = D(i.A("left") is { Length: > 0 } l ? l : i.A("start")) / 20, right = D(i.A("right") is { Length: > 0 } rr ? rr : i.A("end")) / 20;
                if (left != 0 || i.A("left").Length > 0) css.Append($"margin-left:{F(left)}pt;");
                if (right != 0) css.Append($"margin-right:{F(right)}pt;");
                if (D(i.A("firstLine")) is > 0 and var fl) css.Append($"text-indent:{F(fl / 20)}pt;");
                else if (D(i.A("hanging")) is > 0 and var ha) css.Append($"text-indent:-{F(ha / 20)}pt;");
            }
            if (pp.Get("jc").A("val") is { Length: > 0 } jc) css.Append(jc switch { "center" => "text-align:center;", "right" or "end" => "text-align:right;", "both" or "distribute" => "text-align:justify;", _ => "" });
            if (Hex(pp.Get("shd").A("fill")) is { Length: > 0 } bg) css.Append($"background:{bg};");
            foreach (var b in pp.Get("pBdr")?.Elements() ?? []) if (b.Name.LocalName is "top" or "left" or "bottom" or "right") css.Append($"border-{b.Name.LocalName}:{Side(b)};padding-{b.Name.LocalName}:{F(D(b.A("space")))}pt;");
            if (On(pp.Get("pageBreakBefore"))) css.Append("break-before:page;");
            if (On(pp.Get("keepNext"))) css.Append("break-after:avoid;");
            var text = Runs(p, rp, rels, depth);
            var rcss = RunCss(rp);
            if (text.Length == 0 && bullet.Length == 0) text = "&nbsp;";
            return $"<{head} style=\"{css}{rcss}\">{bullet}{text}</{head}>";
        }

        string TableOf(XElement t, Dictionary<string, (string Target, string Type, bool External)> rels, int depth)
        {
            var tpr = t.One("tblPr");
            var tstyles = Chain(tpr.One("tblStyle").A("val")).ToList();
            var borders = new Dictionary<string, XElement>();
            foreach (var st in tstyles) foreach (var b in st.One("tblPr", "tblBorders")?.Elements() ?? []) borders[b.Name.LocalName] = b;
            foreach (var b in tpr.One("tblBorders")?.Elements() ?? []) borders[b.Name.LocalName] = b;
            var look = tpr.One("tblLook");
            int bits = int.TryParse(look.A("val"), NumberStyles.HexNumber, null, out var lb) ? lb : 0x4A0;
            bool Flag(string n, int bit) => look.A(n) is { Length: > 0 } v ? v is "1" or "true" : (bits & bit) != 0;
            var rows = t.Elements().SelectMany(e => e.Name.LocalName == "tr" ? [e] : e.Name.LocalName is "sdt" ? e.Descendants().Where(x => x.Name.LocalName == "tr") : []).ToList();
            var grid = t.One("tblGrid").K("gridCol").Select(c => D(c.A("w")) / 20).ToList();
            var mar = tpr.One("tblCellMar") ?? tstyles.Select(s => s.One("tblPr", "tblCellMar")).LastOrDefault(m => m != null);
            double pad = D(mar.One("left").A("w") is { Length: > 0 } ml ? ml : mar.One("start").A("w"), 108) / 20, padV = D(mar.One("top").A("w")) / 20;
            // vertical merges: how many rows each start covers
            var spans = new Dictionary<XElement, int>();
            var open = new Dictionary<int, XElement>();
            foreach (var r in rows)
            {
                int col = (int)D(r.One("trPr", "gridBefore").A("val"));
                foreach (var c in r.K("tc"))
                {
                    int span = Math.Max(1, (int)D(c.One("tcPr", "gridSpan").A("val"), 1));
                    var vm = c.One("tcPr", "vMerge");
                    if (vm != null && vm.A("val") != "restart" && open.TryGetValue(col, out var start)) spans[start]++;
                    else if (vm != null) { open[col] = c; spans[c] = 1; }
                    else open.Remove(col);
                    col += span;
                }
            }
            var sb = new StringBuilder();
            var jc = tpr.One("jc").A("val");
            double wide = grid.Sum();
            bool pct = tpr.One("tblW").A("type") == "pct";
            sb.Append($"<table class=\"w\" style=\"{(pct ? "width:100%;" : wide > 0 ? $"width:{F(wide)}pt;max-width:100%;" : "")}{(jc == "center" ? "margin-left:auto;margin-right:auto;" : jc is "right" or "end" ? "margin-left:auto;" : "")}\">");
            if (grid.Count > 0 && wide > 0) sb.Append("<colgroup>" + string.Concat(grid.Select(g => $"<col style=\"width:{F(g / wide * 100)}%\">")) + "</colgroup>");
            for (int ri = 0; ri < rows.Count; ri++)
            {
                var r = rows[ri];
                double hgt = D(r.One("trPr", "trHeight").A("val")) / 20;
                sb.Append($"<tr{(hgt > 0 ? $" style=\"height:{F(hgt)}pt\"" : "")}>");
                var cells = r.K("tc").ToList();
                int col = 0;
                for (int ci = 0; ci < cells.Count; ci++)
                {
                    var c = cells[ci];
                    var pr = c.One("tcPr");
                    int span = Math.Max(1, (int)D(pr.One("gridSpan").A("val"), 1));
                    col += span;
                    if (pr.One("vMerge") is { } vm && vm.A("val") != "restart" && !spans.ContainsKey(c)) continue;
                    // conditional formatting of the table style, weakest first
                    var props = new Props();
                    string fill = "";
                    var cb = new Dictionary<string, XElement>(borders);
                    void Cond(string type)
                    {
                        foreach (var st in tstyles)
                            foreach (var cnd in type == "" ? [st] : st.K("tblStylePr").Where(x => x.A("type") == type))
                            {
                                props.Add(cnd.One("pPr"));
                                props.Add(cnd.One("rPr"));
                                if (Hex(cnd.One("tcPr", "shd").A("fill")) is { Length: > 0 } f) fill = f;
                                foreach (var b in cnd.One("tcPr", "tcBorders")?.Elements() ?? []) cb[b.Name.LocalName] = b;
                            }
                    }
                    Cond("");
                    bool first = Flag("firstRow", 0x20) && ri == 0;
                    if (!Flag("noHBand", 0x200) && !first) Cond((ri - (Flag("firstRow", 0x20) ? 1 : 0)) % 2 == 0 ? "band1Horz" : "band2Horz");
                    if (Flag("firstColumn", 0x80) && ci == 0) Cond("firstCol");
                    if (Flag("lastColumn", 0x100) && ci == cells.Count - 1) Cond("lastCol");
                    if (first) Cond("firstRow");
                    if (Flag("lastRow", 0x40) && ri == rows.Count - 1) Cond("lastRow");
                    var ownB = pr.One("tcBorders");
                    if (pr.One("shd").A("fill") is { Length: > 0 } sf) fill = Hex(sf);
                    string B(string side, string inner, bool edge) => Side(ownB.One(side) ?? cb.GetValueOrDefault(edge ? side : inner) ?? (edge ? null : cb.GetValueOrDefault(side)));
                    int rs = spans.GetValueOrDefault(c, 1);
                    var css = $"padding:{F(padV)}pt {F(pad)}pt;border-top:{B("top", "insideH", ri == 0)};border-bottom:{B("bottom", "insideH", ri + rs >= rows.Count)};border-left:{B("left", "insideV", ci == 0)};border-right:{B("right", "insideV", ci == cells.Count - 1)};{(fill.Length > 0 ? $"background:{fill};" : "")}"
                        + pr.One("vAlign").A("val") switch { "center" => "vertical-align:middle;", "bottom" => "vertical-align:bottom;", _ => "" };
                    sb.Append($"<td{(span > 1 ? $" colspan=\"{span}\"" : "")}{(rs > 1 ? $" rowspan=\"{rs}\"" : "")} style=\"{css}\">{Blocks(c, rels, depth + 1, props)}</td>");
                }
                sb.Append("</tr>");
            }
            return sb.Append("</table>").ToString();
        }

        string Blocks(XElement parent, Dictionary<string, (string Target, string Type, bool External)> rels, int depth, Props? table = null)
        {
            if (depth > 12) return "";
            var sb = new StringBuilder();
            foreach (var e in parent.Elements())
                switch (e.Name.LocalName)
                {
                    case "p":
                        sb.Append(Paragraph(e, table, rels, depth));
                        if (e.One("pPr", "sectPr") is { } sp && sp.One("type").A("val") != "continuous" && depth == 0) sb.Append("<div class=\"pb\"></div>");
                        break;
                    case "tbl": sb.Append(TableOf(e, rels, depth)); break;
                    case "sdt": if (e.One("sdtContent") is { } sc) sb.Append(Blocks(sc, rels, depth, table)); break;
                    case "ins" or "customXml" or "moveTo": sb.Append(Blocks(e, rels, depth, table)); break;
                }
            return sb.ToString();
        }

        var body = doc.One("body") ?? throw new IOException(L.En("This document is damaged"));
        var html = Blocks(body, mainRels, 0);
        if (notes.Count > 0) html += "<div class=\"notes\">" + string.Concat(notes.Select((n, i) => $"<div><sup>{i + 1}</sup>{n}</div>")) + "</div>";

        var sect = body.One("sectPr");
        var size = sect.One("pgSz");
        var m = sect.One("pgMar");
        double pw = D(size.A("w"), 11906) / 20, ph = D(size.A("h"), 16838) / 20;
        double top = Math.Abs(D(m.A("top"), 1134)) / 20, bottom = Math.Abs(D(m.A("bottom"), 1134)) / 20, left = D(m.A("left"), 1134) / 20, right = D(m.A("right"), 1134) / 20;
        // running header and footer: their text, with live page numbers
        string Running(string kind, string box)
        {
            var refs = sect.K(kind + "Reference").ToList();
            var rf = refs.FirstOrDefault(r => r.A("type") is "default" or "") ?? refs.FirstOrDefault();
            if (rf == null || !mainRels.TryGetValue(rf.A("id"), out var rel) || Docs.Xml(Docs.Entry(z, rel.Target)) is not { } hf) return "";
            var bits = new StringBuilder();
            string align = "left", field = "";
            bool inField = false;
            void Say(string s) { if (s.Length > 0) bits.Append(" \"").Append(string.Concat(s.Select(ch => ch is '"' or '\\' or '<' || ch < ' ' ? $"\\{(int)ch:x} " : ch.ToString()))).Append('"'); }
            void Page(string f) { if (f.Contains("NUMPAGES", StringComparison.Ordinal)) bits.Append(" counter(pages)"); else if (f.Contains("PAGE", StringComparison.Ordinal)) bits.Append(" counter(page)"); }
            foreach (var p in hf.Descendants().Where(e => e.Name.LocalName == "p" && !e.Ancestors().Any(a => a.Name.LocalName is "Fallback")))
            {
                int was = bits.Length;
                if (was > 0) bits.Append(" \"\\a \"");
                int start = bits.Length;
                foreach (var e in p.Descendants())
                    switch (e.Name.LocalName)
                    {
                        case "fldChar": inField = e.A("fldCharType") == "begin" || inField && e.A("fldCharType") != "end"; if (e.A("fldCharType") == "end") { Page(field); field = ""; } break;
                        case "instrText": field += e.Value; break;
                        case "fldSimple": Page(e.A("instr")); break;
                        case "t" when (!inField || !field.Contains("PAGE", StringComparison.Ordinal)) && e.Parent?.Parent?.Name.LocalName != "fldSimple": Say(e.Value); break;
                        case "tab" when e.Parent?.Name.LocalName == "r": Say("     "); break;
                    }
                if (bits.Length == start) bits.Length = was;
                else if ((p.One("pPr", "framePr").A("xAlign") is { Length: > 0 } fx ? fx : p.One("pPr", "jc").A("val")) is { Length: > 0 } jc) align = jc switch { "center" => "center", "right" or "end" => "right", _ => "left" };
            }
            return bits.Length == 0 ? "" : $"@{box}-{align}{{content:{bits};white-space:pre;font:9pt Calibri,'Segoe UI',Arial,sans-serif;color:#444}}";
        }
        var css = ".tab{display:inline-block;min-width:24pt}.num{display:inline-block;text-indent:0;padding-right:3pt}.pb{display:block;break-after:page;height:0}span.pb{display:block}p,h1,h2,h3,h4,h5,h6{margin:0;font-weight:normal;overflow-wrap:break-word}"
            + "table.w{border-collapse:collapse}table.w tr{break-inside:avoid}.box{display:inline-block;max-width:100%;vertical-align:top}sup.fn{font-size:7pt;line-height:0}span:has(>sup.fn){font-size:inherit!important;vertical-align:baseline!important}.notes{border-top:1px solid #999;margin-top:14pt;font-size:9pt}.notes>div{display:flex;gap:4pt}img{height:auto;vertical-align:baseline}body{font-family:Calibri,Carlito,'Segoe UI',Arial,sans-serif;line-height:1.17;font-size:10pt}";
        return Docs.Shell(Path.GetFileNameWithoutExtension(src), html, css,
            $"size:{F(pw)}pt {F(ph)}pt;margin:{F(top)}pt {F(right)}pt {F(bottom)}pt {F(left)}pt;{Running("header", "top")}{Running("footer", "bottom")}");
    }

    static string Counter(int v, string fmt)
    {
        switch (fmt)
        {
            case "lowerLetter" or "upperLetter":
            {
                if (v < 1) return v.ToString();
                var s = new string((char)('a' + (v - 1) % 26), Math.Min((v - 1) / 26 + 1, 20));
                return fmt[0] == 'u' ? s.ToUpperInvariant() : s;
            }
            case "lowerRoman" or "upperRoman":
            {
                if (v is < 1 or > 3999) return v.ToString();
                var sb = new StringBuilder();
                foreach (var (n, r) in new[] { (1000, "m"), (900, "cm"), (500, "d"), (400, "cd"), (100, "c"), (90, "xc"), (50, "l"), (40, "xl"), (10, "x"), (9, "ix"), (5, "v"), (4, "iv"), (1, "i") })
                    for (; v >= n; v -= n) sb.Append(r);
                return fmt[0] == 'u' ? sb.ToString().ToUpperInvariant() : sb.ToString();
            }
            case "decimalZero": return v.ToString("00");
            default: return v.ToString();
        }
    }

    /// <summary>One damaged chart doesn't cost the document.</summary>
    static XElement? ChartPart(ZipArchive z, string part) { try { return Docs.Xml(Docs.Entry(z, part)); } catch (System.Xml.XmlException) { return null; } }

    /// <summary>Drawn when there is a theme to draw with and the kind is known; else its cached numbers as a table.</summary>
    static string Chart(XElement? c, Theme? theme, double w, double h, Func<string, bool, (List<string> V, string Format)?>? cells = null)
    {
        if (c == null) return "";
        if (theme != null && Charts.Svg(c, w, h, new(x => theme.Fill(x), i => theme.Named($"accent{i + 1}"), cells)) is { } svg) { Docs.Spend(svg.Length); return svg; }
        var title = string.Concat(c.Descendants().FirstOrDefault(e => e.Name.LocalName == "title")?.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value) ?? []);
        var series = c.Descendants().Where(e => e.Name.LocalName == "ser").Take(12).ToList();
        List<string> Pts(XElement? e)
        {
            var list = e?.Descendants().Where(p => p.Name.LocalName == "pt").Take(200).Select(p => p.One("v")?.Value ?? "").ToList() ?? [];
            return list.Count == 0 && cells != null && e?.Descendants().FirstOrDefault(f => f.Name.LocalName == "f")?.Value is { } from && cells(from, true) is { } read ? [.. read.V.Take(200)] : list;
        }
        var cats = Pts(series.FirstOrDefault().One("cat"));
        var vals = series.Select(s => Pts(s.One("val") ?? s.One("yVal"))).ToList();
        if (vals.Count == 0) return "";
        var rows = new List<IReadOnlyList<string>> { new List<string> { title }.Concat(series.Select(s => Pts(s.One("tx")).FirstOrDefault() ?? "")).ToList() };
        for (int i = 0; i < vals.Max(v => v.Count); i++) rows.Add([i < cats.Count ? cats[i] : "", .. vals.Select(v => i < v.Count ? v[i] : "")]);
        return $"<style>{Docs.Table.Replace("table", "table.ch").Replace("td,th", "table.ch td,table.ch th").Replace("}th{", "}table.ch th{")}</style>" + Docs.Grid(rows).Replace("<table>", "<table class=\"ch\">");
    }

    // ================= colours =================

    sealed class Theme(XElement? theme, XElement? map)
    {
        readonly Dictionary<string, string> _c = (theme.One("themeElements", "clrScheme")?.Elements() ?? []).ToDictionary(e => e.Name.LocalName, e => e.Elements().FirstOrDefault() is { } x ? x.A("lastClr") is { Length: > 0 } l ? l : x.A("val") : "000000");
        public readonly string Major = theme.One("themeElements", "fontScheme", "majorFont", "latin").A("typeface"), Minor = theme.One("themeElements", "fontScheme", "minorFont", "latin").A("typeface");

        public string Named(string n)
        {
            if (map.A(n) is { Length: > 0 } m) n = m;
            n = n switch { "bg1" => "lt1", "tx1" => "dk1", "bg2" => "lt2", "tx2" => "dk2", _ => n };
            return _c.GetValueOrDefault(n, "000000");
        }

        public string Indexed(int i) => Named(new[] { "lt1", "dk1", "lt2", "dk2", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6", "hlink", "folHlink" }.ElementAtOrDefault(i) ?? "dk1");

        /// <summary>The colour inside a fill, with its lum / tint / alpha adjustments, as rgba().</summary>
        public string? Of(XElement? holder, string? ph = null)
        {
            var c = holder?.Elements().FirstOrDefault(e => e.Name.LocalName is "srgbClr" or "schemeClr" or "sysClr" or "prstClr" or "scrgbClr" or "hslClr");
            if (c == null) return null;
            var hex = c.Name.LocalName switch
            {
                "srgbClr" => c.A("val"), "sysClr" => c.A("lastClr"), "schemeClr" => c.A("val") == "phClr" ? ph ?? "000000" : Named(c.A("val")),
                "prstClr" => c.A("val") switch { "white" => "FFFFFF", "red" => "FF0000", "green" => "008000", "blue" => "0000FF", "yellow" => "FFFF00", "gray" => "808080", _ => "000000" }, _ => "808080",
            };
            if (!Regex.IsMatch(hex, "^[0-9A-Fa-f]{6}$")) hex = "000000";
            double r = System.Convert.ToInt32(hex[..2], 16) / 255.0, g = System.Convert.ToInt32(hex[2..4], 16) / 255.0, b = System.Convert.ToInt32(hex[4..], 16) / 255.0, a = 1;
            foreach (var m in c.Elements())
            {
                double v = D(m.A("val")) / 100000;
                switch (m.Name.LocalName)
                {
                    case "alpha": a = v; break;
                    case "shade": r *= v; g *= v; b *= v; break;
                    case "tint": r = 1 - (1 - r) * v; g = 1 - (1 - g) * v; b = 1 - (1 - b) * v; break;
                    case "lumMod" or "lumOff" or "satMod":
                    {
                        var (h, s, l) = Hsl(r, g, b);
                        if (m.Name.LocalName == "lumMod") l *= v; else if (m.Name.LocalName == "lumOff") l += v; else s = Math.Min(1, s * v);
                        (r, g, b) = Rgb(h, s, Math.Clamp(l, 0, 1));
                        break;
                    }
                }
            }
            static int B(double x) => (int)Math.Round(Math.Clamp(x, 0, 1) * 255);
            return $"rgba({B(r)},{B(g)},{B(b)},{F(a)})";
        }

        public string? Fill(XElement? sp, string? ph = null)
        {
            var f = sp?.Elements().FirstOrDefault(e => e.Name.LocalName is "solidFill" or "gradFill" or "noFill" or "pattFill");
            return f?.Name.LocalName switch
            {
                "solidFill" => Of(f, ph),
                "noFill" => "none",
                "pattFill" => Of(f.One("fgClr"), ph),
                "gradFill" when f.One("gsLst").K("gs").ToList() is { Count: > 0 } gs => $"linear-gradient({F(D(f.One("lin").A("ang")) / 60000 + 90)}deg,{string.Join(',', gs.OrderBy(x => D(x.A("pos"))).Select(x => $"{Of(x, ph)} {F(D(x.A("pos")) / 1000)}%"))})",
                _ => null,
            };
        }

        static (double, double, double) Hsl(double r, double g, double b)
        {
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), l = (max + min) / 2, d = max - min;
            if (d < 1e-9) return (0, 0, l);
            double h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            return (h / 6, l > .5 ? d / (2 - max - min) : d / (max + min), l);
        }

        static (double, double, double) Rgb(double h, double s, double l)
        {
            if (s <= 0) return (l, l, l);
            double q = l < .5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
            double T(double t) { t = (t + 1) % 1; return t < 1 / 6.0 ? p + (q - p) * 6 * t : t < .5 ? q : t < 2 / 3.0 ? p + (q - p) * (2 / 3.0 - t) * 6 : p; }
            return (T(h + 1 / 3.0), T(h), T(h - 1 / 3.0));
        }
    }

    // ================= Excel =================

    public static string Excel(string src, bool draw = false)
    {
        using var z = ZipFile.OpenRead(src);
        var part = MainPart(z, "xl/workbook.xml");
        var wb = Docs.Xml(Docs.Entry(z, part)) ?? throw new IOException(L.En("This document is damaged"));
        var rels = Rels(z, part);
        XElement? Part(string type) => rels.Values.FirstOrDefault(r => r.Type == type).Target is { } t ? Docs.Xml(Docs.Entry(z, t)) : null;
        var shared = Part("sharedStrings").K("si").Select(si => string.Concat(si.Descendants().Where(e => e.Name.LocalName == "t" && e.Parent?.Name.LocalName != "rPh").Select(e => e.Value))).ToList();
        var st = Part("styles");
        var theme = new Theme(Part("theme"), null);
        var fonts = st.One("fonts").K("font").ToList();
        var fills = st.One("fills").K("fill").ToList();
        var borders = st.One("borders").K("border").ToList();
        var xfs = st.One("cellXfs").K("xf").ToList();
        var formats = st.One("numFmts").K("numFmt").GroupBy(n => n.A("numFmtId")).ToDictionary(g => g.Key, g => g.First().A("formatCode"));
        bool d1904 = wb.One("workbookPr").A("date1904") is "1" or "true";

        string Color(XElement? c)
        {
            if (c == null) return "";
            if (c.A("rgb") is { Length: 8 } rgb) return Hex(rgb[2..]);
            if (c.A("theme") is { Length: > 0 } th)
            {
                double tint = D(c.A("tint"));
                var hex = theme.Indexed((int)D(th));
                if (hex.Length != 6) return "";
                int V(int o) { int v = System.Convert.ToInt32(hex.Substring(o, 2), 16); return (int)Math.Clamp(tint < 0 ? v * (1 + tint) : v + (255 - v) * tint, 0, 255); }
                return $"#{V(0):X2}{V(2):X2}{V(4):X2}";
            }
            return "";
        }
        var cache = new Dictionary<int, (string Css, string Fmt)>();
        (string Css, string Fmt) Style(int s)
        {
            if (cache.TryGetValue(s, out var hit)) return hit;
            if (s < 0 || s >= xfs.Count) return ("", "General");
            var xf = xfs[s];
            var sb = new StringBuilder();
            if (fonts.ElementAtOrDefault((int)D(xf.A("fontId"))) is { } f)
            {
                if (On(f.One("b")) && f.One("b") != null) sb.Append("font-weight:bold;");
                if (f.One("i") is { } i && On(i)) sb.Append("font-style:italic;");
                if (f.One("u") is { } u && On(u)) sb.Append("text-decoration:underline;");
                if (f.One("strike") is { } k && On(k)) sb.Append("text-decoration:line-through;");
                if (D(f.One("sz").A("val")) is > 0 and var sz && sz != 11) sb.Append($"font-size:{F(sz)}pt;");
                if (Color(f.One("color")) is { Length: > 0 } c && c != "#000000") sb.Append($"color:{c};");
            }
            if (fills.ElementAtOrDefault((int)D(xf.A("fillId"))).One("patternFill") is { } pf && pf.A("patternType") == "solid" && Color(pf.One("fgColor")) is { Length: > 0 } bg) sb.Append($"background:{bg};");
            if (borders.ElementAtOrDefault((int)D(xf.A("borderId"))) is { } bo)
                foreach (var side in new[] { "left", "right", "top", "bottom" })
                    if (bo.One(side) is { } b && b.A("style") is { Length: > 0 } bs && bs != "none")
                        sb.Append($"border-{side}:{(bs is "medium" or "mediumDashed" ? "1.5pt" : bs is "thick" or "double" ? "2pt" : ".75pt")} {(bs.Contains("ash") ? "dashed" : bs == "dotted" ? "dotted" : bs == "double" ? "double" : "solid")} {(Color(b.One("color")) is { Length: > 0 } bc ? bc : "#000")};");
            var al = xf.One("alignment");
            if (al.A("horizontal") is ("center" or "right" or "left" or "justify") and var h) sb.Append($"text-align:{h};");
            if (al.A("horizontal") == "centerContinuous") sb.Append("text-align:center;");
            sb.Append(al.A("vertical") switch { "center" => "vertical-align:middle;", "top" => "vertical-align:top;", _ => "" });
            if (al.A("wrapText") is "1" or "true") sb.Append("white-space:pre-wrap;");
            if (D(al.A("indent")) is > 0 and var ind) sb.Append($"padding-left:{F(ind * 7)}pt;");
            var id = xf.A("numFmtId");
            var fmt = formats.GetValueOrDefault(id) ?? (int)D(id) switch
            {
                1 => "0", 2 => "0.00", 3 => "#,##0", 4 => "#,##0.00", 9 => "0%", 10 => "0.00%", 11 => "0.00E+00", 12 or 13 => "General", 14 => "dd.mm.yyyy", 15 => "d-mmm-yy", 16 => "d-mmm", 17 => "mmm-yy",
                18 => "h:mm AM/PM", 19 => "h:mm:ss AM/PM", 20 => "h:mm", 21 => "h:mm:ss", 22 => "dd.mm.yyyy h:mm", 37 or 38 => "#,##0", 39 or 40 => "#,##0.00", 45 => "mm:ss", 46 => "[h]:mm:ss", 49 => "@", _ => "General",
            };
            return cache[s] = (sb.ToString(), fmt);
        }

        // charts written by a program often come without a copy of their numbers: those are read from the cells
        var sheets = new Dictionary<string, Dictionary<(int R, int C), (string V, bool Number, int Style)>>();
        (List<string> V, string Format)? Cells(string reference, bool text)
        {
            if (Regex.Match(reference.Trim(), @"^(?:'((?:[^']|'')+)'|([^'!]+))!\$?([A-Za-z]{1,3})\$?(\d{1,7})(?::\$?([A-Za-z]{1,3})\$?(\d{1,7}))?$") is not { Success: true } m) return null;
            var name = m.Groups[1].Success ? m.Groups[1].Value.Replace("''", "'") : m.Groups[2].Value;
            if (!sheets.TryGetValue(name, out var map))
            {
                sheets[name] = map = [];
                var part = wb.One("sheets").K("sheet").FirstOrDefault(s => s.A("name").Equals(name, StringComparison.OrdinalIgnoreCase));
                if (part != null && rels.TryGetValue(part.A("id"), out var r))
                    foreach (var c in Docs.Xml(Docs.Entry(z, r.Target)).One("sheetData").K("row").SelectMany(r => r.K("c")).Take(400_000))
                    {
                        var v = c.One("v")?.Value ?? "";
                        map[(Row(c.A("r")), Col(c.A("r")))] = c.A("t") switch
                        {
                            "s" => (shared.ElementAtOrDefault((int)D(v, -1)) ?? "", false, 0), "inlineStr" => (string.Concat(c.One("is")?.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value) ?? []), false, 0),
                            "str" or "e" or "d" or "b" => (v, false, 0), _ => (v, v.Length > 0, (int)D(c.A("s"))),
                        };
                    }
            }
            int r1 = Row(m.Groups[4].Value), c1 = Col(m.Groups[3].Value), r2 = m.Groups[6].Success ? Row(m.Groups[6].Value) : r1, c2 = m.Groups[5].Success ? Col(m.Groups[5].Value) : c1;
            if (r2 < r1 || c2 < c1 || (long)(r2 - r1 + 1) * (c2 - c1 + 1) > 20_001) return null;
            var list = new List<string>();
            string? format = null;
            for (int r = r1; r <= r2; r++)
                for (int c = c1; c <= c2; c++)
                {
                    if (!map.TryGetValue((r, c), out var x)) { list.Add(""); continue; }
                    if (x.Number) format ??= Style(x.Style).Fmt;
                    list.Add(text && x.Number ? Number(D(x.V), Style(x.Style).Fmt, d1904) : x.V);
                }
            return (list, format ?? "General");
        }

        var pages = new StringBuilder();
        int shown = 0;
        foreach (var sh in wb.One("sheets").K("sheet"))
        {
            if (sh.A("state") is "hidden" or "veryHidden" || !rels.TryGetValue(sh.A("id"), out var rel) || rel.Type is not ("worksheet" or "chartsheet") || Docs.Xml(Docs.Entry(z, rel.Target)) is not { } ws) continue;
            var cells = new Dictionary<(int R, int C), (string Html, string Css)>();
            var heights = new Dictionary<int, double>();
            var digits = new Dictionary<int, int>();
            var hiddenRows = new HashSet<int>();
            int maxR = 0, maxC = 0, minR = int.MaxValue, minC = int.MaxValue, ri = 0;
            foreach (var row in ws.One("sheetData").K("row"))
            {
                ri = (int)D(row.A("r"), ri + 1);
                if (ri is < 1 or > 1_048_576) break;
                if (row.A("hidden") is "1" or "true") hiddenRows.Add(ri);
                if (row.A("customHeight") is "1" or "true") heights[ri] = D(row.A("ht"));
                int ci = 0;
                foreach (var c in row.K("c"))
                {
                    ci = c.A("r") is { Length: > 0 } a ? Col(a) : ci + 1;
                    var (css, fmt) = Style((int)D(c.A("s"), 0));
                    var v = c.One("v")?.Value ?? "";
                    string text = "";
                    switch (c.A("t"))
                    {
                        case "s": text = shared.ElementAtOrDefault((int)D(v, -1)) ?? ""; break;
                        case "inlineStr": text = string.Concat(c.One("is")?.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value) ?? []); break;
                        case "str" or "e" or "d": text = v; break;
                        case "b": text = v == "1" ? "TRUE" : "FALSE"; if (!css.Contains("text-align")) css += "text-align:center;"; break;
                        default:
                            if (v.Length > 0) { text = Number(D(v), fmt, d1904); digits[ci] = Math.Max(digits.GetValueOrDefault(ci), Math.Min(text.Length, 40)); if (!css.Contains("text-align")) css += "text-align:right;"; }
                            break;
                    }
                    if (text.Length == 0 && !css.Contains("background") && !css.Contains("border")) continue;
                    if (ci > 16384 || ci < 1) continue;
                    cells[(ri, ci)] = (Html.Esc(text), css);
                    // a far-away cell that only carries a border isn't worth a hundred empty pages
                    if (text.Length > 0 || css.Contains("background")) { maxR = Math.Max(maxR, ri); maxC = Math.Max(maxC, ci); minR = Math.Min(minR, ri); minC = Math.Min(minC, ci); }
                }
                if (cells.Count > 400_000) throw new IOException(L.En("This sheet is too big to print (400,000 cells at most)"));
            }
            var merges = new Dictionary<(int, int), (int Rows, int Cols)>();
            var covered = new HashSet<(int, int)>();
            foreach (var m in ws.One("mergeCells").K("mergeCell"))
            {
                var p = m.A("ref").Split(':');
                if (p.Length != 2) continue;
                int r1 = Row(p[0]), c1 = Col(p[0]), r2 = Math.Min(Row(p[1]), Math.Max(maxR, r1)), c2 = Math.Min(Col(p[1]), Math.Max(maxC, c1));
                if (r1 < 1 || c1 < 1 || r2 < r1 || c2 < c1 || (long)(r2 - r1 + 1) * (c2 - c1 + 1) > 200_000 || covered.Count > 2_000_000) continue;
                merges[(r1, c1)] = (r2 - r1 + 1, c2 - c1 + 1);
                for (int r = r1; r <= r2; r++) for (int c = c1; c <= c2; c++) if (r != r1 || c != c1) covered.Add((r, c));
            }
            var pics = SheetPictures(z, rel.Target, ws, draw ? theme : null, Cells);
            if (maxR == 0 && pics.Length == 0) continue;
            double def = D(ws.One("sheetFormatPr").A("defaultColWidth"), 9.14);
            var widths = new Dictionary<int, double>();
            var hiddenCols = new HashSet<int>();
            foreach (var c in ws.One("cols").K("col"))
                for (int i = (int)D(c.A("min"), 1); i <= Math.Min((int)D(c.A("max"), 1), Math.Max(maxC, 1)); i++) { widths[i] = D(c.A("width"), def); if (c.A("hidden") is "1" or "true") hiddenCols.Add(i); }
            var sb = new StringBuilder();
            double total = 0;
            if (maxR > 0)
            {
                // a stray value a thousand columns or a million rows away: the emptiness in between is cut short
                var usedC = cells.Keys.Select(k => k.C).Concat(covered.Select(k => k.Item2)).ToHashSet();
                var usedR = new SortedSet<int>(cells.Keys.Select(k => k.R).Concat(covered.Select(k => k.Item1)).Where(r => r >= minR && r <= maxR));
                for (int c = minC, gap = 0; c <= maxC; c++) { gap = usedC.Contains(c) ? 0 : gap + 1; if (gap > 40) hiddenCols.Add(c); }
                var cols = Enumerable.Range(minC, maxC - minC + 1).Where(c => !hiddenCols.Contains(c)).ToList();
                if ((long)usedR.Count * cols.Count > 3_000_000) throw new IOException(L.En("This sheet is too big to print (400,000 cells at most)"));
                IEnumerable<int> Shown() { int last = minR - 1; foreach (var r in usedR) { for (int g = last + 1; g < r && g <= last + 40; g++) yield return g; yield return last = r; } }
                // a number is never cut: half of one reads as another (Excel shows #### there)
                double W(int c) => Math.Max(widths.GetValueOrDefault(c, def), digits.GetValueOrDefault(c) * 1.02 + .6) * 5.25 + 3.75;
                total = cols.Sum(W);
                bool lines = !(ws.One("sheetViews", "sheetView").A("showGridLines") is "0" or "false");
                sb.Append($"<table class=\"x{(lines ? " g" : "")}\" style=\"width:{F(total)}pt\"><colgroup>{string.Concat(cols.Select(c => $"<col style=\"width:{F(W(c))}pt\">"))}</colgroup>");
                foreach (int r in Shown())
                {
                    if (hiddenRows.Contains(r)) continue;
                    sb.Append(heights.TryGetValue(r, out var ht) && ht > 0 ? $"<tr style=\"height:{F(ht)}pt\">" : "<tr>");
                    foreach (var c in cols)
                    {
                        if (covered.Contains((r, c))) continue;
                        cells.TryGetValue((r, c), out var cell);
                        var span = merges.TryGetValue((r, c), out var mg) ? $"{(mg.Cols > 1 ? $" colspan=\"{Math.Max(1, Enumerable.Range(c, mg.Cols).Count(k => !hiddenCols.Contains(k)))}\"" : "")}{(mg.Rows > 1 ? $" rowspan=\"{Math.Max(1, Enumerable.Range(r, mg.Rows).Count(k => !hiddenRows.Contains(k)))}\"" : "")}" : "";
                        // long text runs over its empty neighbours, as in Excel
                        bool over = cell.Html is { Length: > 0 } && span.Length == 0 && !(cell.Css ?? "").Contains("pre-wrap") && !cells.ContainsKey((r, c + 1)) && !(cell.Css ?? "").Contains("text-align:right");
                        sb.Append($"<td{span}{(string.IsNullOrEmpty(cell.Css) && !over ? "" : $" style=\"{cell.Css}{(over ? "overflow:visible" : "")}\"")}>{cell.Html}</td>");
                    }
                    sb.Append("</tr>");
                }
                sb.Append("</table>");
            }
            // wide sheets turn sideways, very wide ones shrink to the page
            bool land = total > 540;
            double fit = land ? 786 : 540, zoom = total > fit ? Math.Max(.3, fit / total) : 1;
            pages.Append($"<section class=\"{(land ? "l" : "p")}\"><h4>{Html.Esc(sh.A("name"))}</h4><div style=\"zoom:{F(zoom)}\">{sb}</div>{pics}</section>");
            shown++;
        }
        if (shown == 0) throw new IOException(L.En("This workbook is empty"));
        return Docs.Shell(Path.GetFileNameWithoutExtension(src), pages.ToString(),
            "body{font-family:Calibri,Carlito,'Segoe UI',Arial,sans-serif;font-size:11pt;line-height:1.2}section{break-before:page}section:first-child{break-before:auto}h4{margin:0 0 6pt;color:#666;font-weight:normal;font-size:9pt}table.x{border-collapse:collapse;table-layout:fixed}table.x td{padding:1pt 3pt;vertical-align:bottom;overflow:hidden;white-space:nowrap}table.g td{border:.5pt solid #d9d9d9}tr{break-inside:avoid}@page l{size:A4 landscape;margin:10mm}@page p{size:A4;margin:10mm}.l{page:l}.p{page:p}", "size:A4;margin:10mm");
    }

    static int Col(string a) { int c = 0; foreach (var ch in a.TakeWhile(char.IsAsciiLetter).Take(3)) c = c * 26 + (char.ToUpperInvariant(ch) - 'A' + 1); return c; }
    static int Row(string a) => int.TryParse(string.Concat(a.SkipWhile(char.IsAsciiLetter)), out var r) ? r : 1;

    static string SheetPictures(ZipArchive z, string sheet, XElement ws, Theme? theme, Func<string, bool, (List<string> V, string Format)?> cells)
    {
        // how big a chart is: from its anchor, in columns and rows
        var widths = ws.One("cols").K("col").SelectMany(c => Enumerable.Range((int)Math.Clamp(D(c.A("min"), 1), 1, 16384), (int)Math.Clamp(D(c.A("max"), 1) - D(c.A("min"), 1) + 1, 0, 300)).Select(i => (I: i, W: c.A("hidden") is "1" or "true" ? 0 : D(c.A("width"), 9.14)))).GroupBy(c => c.I).ToDictionary(g => g.Key, g => g.First().W);
        var heights = ws.One("sheetData").K("row").Where(r => r.A("ht").Length > 0).GroupBy(r => (int)D(r.A("r"))).ToDictionary(g => g.Key, g => D(g.First().A("ht"), 15));
        double colW = D(ws.One("sheetFormatPr").A("defaultColWidth"), 9.14), rowH = D(ws.One("sheetFormatPr").A("defaultRowHeight"), 15);
        (double W, double H) Size(XElement e)
        {
            var an = e.Ancestors().FirstOrDefault(x => x.Name.LocalName.EndsWith("Anchor", StringComparison.Ordinal));
            if (an.One("ext") is { } ext) return (D(ext.A("cx")) / 12700, D(ext.A("cy")) / 12700);
            if (an.One("from") is not { } f || an.One("to") is not { } t) return (480, 288);
            static double V(XElement x, string n) => D(x.One(n)?.Value);
            int c0 = (int)V(f, "col"), c1 = Math.Min((int)V(t, "col"), c0 + 300), r0 = (int)V(f, "row"), r1 = Math.Min((int)V(t, "row"), r0 + 1000);
            return (Enumerable.Range(c0, Math.Max(0, c1 - c0)).Sum(c => widths.GetValueOrDefault(c + 1, colW) * 5.25 + 3) + (V(t, "colOff") - V(f, "colOff")) / 12700,
                Enumerable.Range(r0, Math.Max(0, r1 - r0)).Sum(r => heights.GetValueOrDefault(r + 1, rowH)) + (V(t, "rowOff") - V(f, "rowOff")) / 12700);
        }
        if (ws.One("drawing").A("id") is not { Length: > 0 } id || !Rels(z, sheet).TryGetValue(id, out var d)) return "";
        var rels = Rels(z, d.Target);
        var sb = new StringBuilder();
        foreach (var e in Docs.Xml(Docs.Entry(z, d.Target))?.Descendants() ?? [])
            if (e.Name.LocalName == "blip" && rels.TryGetValue(e.A("embed"), out var r) && !r.External) sb.Append(Docs.Inline(r.Target, Docs.Entry(z, r.Target)) is { } u ? $"<p><img src=\"{u}\" style=\"max-height:170mm\"></p>" : Docs.Lost(r.Target));
            else if (e.Name.LocalName == "chart" && rels.TryGetValue(e.A("id"), out var c))
            {
                var (w, h) = Size(e);
                double k = Math.Min(1, Math.Min(780 / Math.Max(1, w), 500 / Math.Max(1, h)));
                sb.Append($"<div style=\"margin:8pt 0\">{Chart(ChartPart(z, c.Target), theme, w * k, h * k, cells)}</div>");
            }
        return sb.ToString();
    }

    /// <summary>A number the way its cell format shows it: decimals, thousands, percent, dates, literal text and currency.</summary>
    public static string Number(double v, string fmt, bool d1904 = false)
    {
        if (fmt is "General" or "@" or "") return Math.Abs(v) is >= 1e11 or (< 1e-4 and > 0) ? v.ToString("0.#####E+0", CultureInfo.InvariantCulture) : Math.Round(v, 9).ToString("0.#########", CultureInfo.InvariantCulture);
        var parts = Regex.Split(fmt, @";(?=(?:[^""]*""[^""]*"")*[^""]*$)");
        // [>=1000]0.0,"K";0 : sections that say themselves what they are for
        static bool? Fits(string p, double v) => Regex.Match(p, @"^(?:\[[^\]<>=]*\])*\[(<=|>=|<>|<|>|=)\s*(-?[\d.]+)\]") is { Success: true } m && double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var than)
            ? m.Groups[1].Value switch { "<" => v < than, "<=" => v <= than, ">" => v > than, ">=" => v >= than, "=" => v == than, _ => v != than } : null;
        bool neg, own = parts.Any(p => Fits(p, v) != null);
        string f;
        if (own) { f = parts.FirstOrDefault(p => Fits(p, v) ?? true) ?? "General"; neg = false; }
        else { neg = v < 0 && parts.Length > 1; f = neg ? parts[1] : v == 0 && parts.Length > 2 ? parts[2] : parts[0]; }
        if (f.Contains("General", StringComparison.OrdinalIgnoreCase))
        {
            var g = Number(neg ? -v : v, "General");
            var lit = Regex.Replace(f, @"\[\$([^\]-]*)[^\]]*\]", "\"$1\"");
            return Regex.Replace(lit, @"""([^""]*)""|\\(.)|_.|\*.|\[[^\]]*\]|General", m => m.Value.Equals("General", StringComparison.OrdinalIgnoreCase) ? g : m.Groups[1].Value + m.Groups[2].Value, RegexOptions.IgnoreCase);
        }
        // [$₼-42C] keeps its currency, [Red] and conditions go
        f = Regex.Replace(f, @"\[\$([^\]-]*)[^\]]*\]", "\"$1\"");
        var bare = Regex.Replace(f, @"""[^""]*""|\\.|_.|\*.", "");
        bool elapsed = Regex.IsMatch(bare, @"\[[hms]+\]", RegexOptions.IgnoreCase);
        var core = Regex.Replace(bare, @"\[[^\]]*\]", "");
        core = Regex.Replace(core, @"(s+)\.0+", "$1", RegexOptions.IgnoreCase);
        if (elapsed || Regex.IsMatch(core, "[ymdhs]", RegexOptions.IgnoreCase) && !Regex.IsMatch(core, "[0#]{1}(?![.,]?0*s)", RegexOptions.IgnoreCase) || Regex.IsMatch(core, "[yd]", RegexOptions.IgnoreCase))
        {
            if (v is < 0 or > 2958465) return v.ToString(CultureInfo.InvariantCulture);
            if (elapsed) { var ts = TimeSpan.FromDays(v); return $"{(int)ts.TotalHours}:{ts.Minutes:00}{(core.Contains('s', StringComparison.OrdinalIgnoreCase) ? $":{ts.Seconds:00}" : "")}"; }
            // Excel believes 1900 was a leap year
            var t = d1904 ? new DateTime(1904, 1, 1).AddDays(v) : new DateTime(1899, 12, 30).AddDays(v < 60 ? v + 1 : v);
            int tenths = Regex.Match(bare, @"s\.(0+)", RegexOptions.IgnoreCase).Groups[1].Length;
            t = tenths > 0 ? t.AddMilliseconds(.5) : t.AddMilliseconds(500);
            bool pm = Regex.IsMatch(f, "AM/PM|A/P", RegexOptions.IgnoreCase);
            var clean = Regex.Replace(f, @"\[[^\]]*\]", "");
            var sb = new StringBuilder();
            bool hour = false;
            for (int i = 0; i < clean.Length;)
            {
                char c = char.ToLowerInvariant(clean[i]);
                if (clean[i] == '"') { int e = clean.IndexOf('"', i + 1); if (e < 0) break; sb.Append(clean[(i + 1)..e]); i = e + 1; continue; }
                if (clean[i] == '\\' && i + 1 < clean.Length) { sb.Append(clean[i + 1]); i += 2; continue; }
                if (clean[i] is '_' or '*' && i + 1 < clean.Length) { i += 2; continue; }
                if (string.Compare(clean, i, "AM/PM", 0, 5, StringComparison.OrdinalIgnoreCase) == 0) { sb.Append(t.Hour < 12 ? "AM" : "PM"); i += 5; continue; }
                int n = 1;
                while (i + n < clean.Length && char.ToLowerInvariant(clean[i + n]) == c) n++;
                var ci = L.Culture;
                switch (c)
                {
                    case 'y': sb.Append(n > 2 ? t.Year.ToString() : (t.Year % 100).ToString("00")); break;
                    case 'd': sb.Append(n switch { 1 => t.Day.ToString(), 2 => t.Day.ToString("00"), 3 => t.ToString("ddd", ci), _ => t.ToString("dddd", ci) }); break;
                    case 'h': { int h = pm ? (t.Hour + 11) % 12 + 1 : t.Hour; sb.Append(n > 1 ? h.ToString("00") : h.ToString()); hour = true; break; }
                    case 's': sb.Append(n > 1 ? t.Second.ToString("00") : t.Second.ToString()); break;
                    case '.' when i + 1 < clean.Length && clean[i + 1] == '0' && tenths > 0:
                        sb.Append('.').Append(t.ToString("fffffff", CultureInfo.InvariantCulture), 0, Math.Min(tenths, 3));
                        n = 1 + tenths;
                        break;
                    case 'm':
                        // minutes right after hours or right before seconds, otherwise months
                        if (n <= 2 && (hour || Regex.IsMatch(clean[(i + n)..], @"^[^a-z0-9]*s", RegexOptions.IgnoreCase))) { sb.Append(n > 1 ? t.Minute.ToString("00") : t.Minute.ToString()); hour = false; }
                        else sb.Append(n switch { 1 => t.Month.ToString(), 2 => t.Month.ToString("00"), 3 => t.ToString("MMM", ci), _ => t.ToString("MMMM", ci) });
                        break;
                    default: sb.Append(clean, i, n); break;
                }
                i += n;
            }
            return sb.ToString();
        }
        double x = Math.Abs(v);
        string sign = v < 0 && !neg ? "-" : "";
        // fractions: # ?/?, # ??/??, # ?/8
        if (Regex.Match(core, @"([#0?]*)(\s*)[#0?]+\s*/\s*([#0?]+|\d+)") is { Success: true } fr && !core.Contains('.'))
        {
            bool mixed = fr.Groups[2].Length > 0 && fr.Groups[1].Length > 0;
            double wh = mixed ? Math.Floor(x) : 0, rest = x - wh;
            int fixedDen = int.TryParse(fr.Groups[3].Value, out var fd) && fd > 0 ? fd : 0, max = (int)Math.Pow(10, Math.Min(3, fr.Groups[3].Length)) - 1, bd = Math.Max(1, fixedDen);
            if (fixedDen == 0) for (int q = 1; q <= max; q++) if (Math.Abs(rest - Math.Round(rest * q) / q) < Math.Abs(rest - Math.Round(rest * bd) / bd) - 1e-9) bd = q;
            long bn = (long)Math.Round(rest * bd);
            if (bn == bd && mixed) { wh++; bn = 0; }
            return sign + (bn == 0 ? F(wh) : wh > 0 ? $"{F(wh)} {bn}/{bd}" : $"{bn}/{bd}");
        }
        // 000-00-0000: the digits spread over the pattern, from the right
        if (Regex.IsMatch(core, @"[0#][^0#?.,E%\s][0#]") && !core.Contains('.') && !core.Contains(',') && x < 1e15)
        {
            var left = Math.Round(x).ToString("0", CultureInfo.InvariantCulture);
            var plain = Regex.Replace(f, @"\[[^\]]*\]", "");
            int at = left.Length, first = plain.IndexOfAny(['0', '#']);
            var back = new StringBuilder();
            for (int i = plain.Length - 1; i >= 0; i--)
            {
                char c = plain[i];
                if (c is '0' or '#') { if (at > 0) back.Insert(0, left[--at]); else if (c == '0') back.Insert(0, '0'); if (i == first && at > 0) { back.Insert(0, left[..at]); at = 0; } }
                else if (c is not ('"' or '\\')) back.Insert(0, c);
            }
            return sign + back.ToString().Trim();
        }
        int pct = core.Count(c => c == '%');
        for (int i = 0; i < pct; i++) x *= 100;
        var digits = Regex.Match(core, @"[0#?][0#?,. ]*(?:E[+-]?0+)?");
        string num;
        if (!digits.Success) num = "";
        else if (digits.Value.Contains('E')) num = x.ToString(Regex.Replace(digits.Value, "[?,]", "0"), CultureInfo.InvariantCulture);
        else
        {
            var d = digits.Value.TrimEnd();
            for (; d.EndsWith(','); d = d[..^1]) x /= 1000;
            int dot = d.IndexOf('.');
            var frac = dot < 0 ? "" : d[(dot + 1)..].Replace("?", "#").Replace(" ", "").Replace(",", "");
            var whole = dot < 0 ? d : d[..dot];
            int min = whole.Count(c => c == '0');
            num = x.ToString((whole.Contains(',') ? "#," + new string('0', Math.Max(1, min)) : min > 0 ? new string('0', min) : "#") + (frac.Length > 0 ? "." + frac : ""), CultureInfo.InvariantCulture);
        }
        // put it where the digits stand among the literals
        var o = new StringBuilder();
        bool put = false;
        for (int i = 0; i < f.Length; i++)
        {
            char c = f[i];
            if (c == '"') { int e = f.IndexOf('"', i + 1); if (e < 0) break; o.Append(f, i + 1, e - i - 1); i = e; }
            else if (c == '\\' && i + 1 < f.Length) o.Append(f[++i]);
            else if (c is '_' && i + 1 < f.Length) { o.Append(' '); i++; }
            else if (c is '*' && i + 1 < f.Length) i++;
            else if (c == '[') { int e = f.IndexOf(']', i); i = e < 0 ? f.Length : e; }
            else if (c is '0' or '#' or '?' or '.' or ',' or 'E' || put && c is '+' && i > 0 && f[i - 1] == 'E') { if (!put) { o.Append(num); put = true; } if (c == 'E') while (i + 1 < f.Length && f[i + 1] is '+' or '-' or '0') i++; }
            else o.Append(c);
        }
        var res = o.ToString().Trim();
        return v < 0 && !neg ? "-" + res : res;
    }

    // ================= PowerPoint =================

    public static string PowerPoint(string src, bool draw = false)
    {
        using var z = ZipFile.OpenRead(src);
        var part = MainPart(z, "ppt/presentation.xml");
        var pres = Docs.Xml(Docs.Entry(z, part)) ?? throw new IOException(L.En("This document is damaged"));
        var rels = Rels(z, part);
        double W = D(pres.One("sldSz").A("cx"), 9144000) / 12700, H = D(pres.One("sldSz").A("cy"), 6858000) / 12700;
        if (W < 36 || H < 36) (W, H) = (720, 540);
        var parts = new Dictionary<string, (XElement? X, Dictionary<string, (string Target, string Type, bool External)> R)>();
        (XElement? X, Dictionary<string, (string Target, string Type, bool External)> R) Load(string? p) => p == null ? (null, []) : parts.TryGetValue(p, out var hit) ? hit : parts[p] = (Docs.Xml(Docs.Entry(z, p)), Rels(z, p));
        var sb = new StringBuilder();
        int no = 0;
        foreach (var id in pres.One("sldIdLst").K("sldId"))
        {
            if (!rels.TryGetValue(id.Attributes().FirstOrDefault(a => a.Name.LocalName == "id" && a.Name.NamespaceName.Length > 0)?.Value ?? "", out var sr)) continue;
            var slide = Load(sr.Target);
            if (slide.X == null || slide.X.A("show") is "0" or "false") continue;
            no++;
            string? Of(Dictionary<string, (string Target, string Type, bool External)> r, string type) => r.Values.FirstOrDefault(x => x.Type == type).Target;
            var layout = Load(Of(slide.R, "slideLayout"));
            var master = Load(Of(layout.R, "slideMaster"));
            var theme = new Theme(Load(Of(master.R, "theme")).X, master.X.One("clrMap"));
            sb.Append(new Slide(z, theme, slide, layout, master, pres, no, draw).Render(W, H));
        }
        if (no == 0) throw new IOException(L.En("This presentation is empty"));
        return Docs.Shell(Path.GetFileNameWithoutExtension(src), sb.ToString(),
            $"body{{font-size:18pt;line-height:1.2}}.s{{position:relative;width:{F(W)}pt;height:{F(H)}pt;overflow:hidden;break-after:page;background:#fff}}.s:last-child{{break-after:auto}}.s div,.s img,.s svg{{position:absolute}}.s .t{{display:flex;flex-direction:column}}.s .t>*{{position:static;margin:0}}.s p{{margin:0;white-space:pre-wrap;overflow-wrap:break-word}}.s table{{border-collapse:collapse;width:100%;height:100%;table-layout:fixed}}.s td div{{position:static}}",
            $"size:{F(W)}pt {F(H)}pt;margin:0");
    }

    sealed class Slide(ZipArchive z, Theme theme, (XElement? X, Dictionary<string, (string Target, string Type, bool External)> R) slide,
        (XElement? X, Dictionary<string, (string Target, string Type, bool External)> R) layout, (XElement? X, Dictionary<string, (string Target, string Type, bool External)> R) master, XElement pres, int no, bool draw)
    {
        public string Render(double w, double h)
        {
            var sb = new StringBuilder();
            var bg = "";
            foreach (var p in new[] { slide, layout, master })
                if (p.X.One("cSld", "bg") is { } b)
                {
                    var pr = b.One("bgPr");
                    if (pr.One("blipFill", "blip").A("embed") is { Length: > 0 } e && p.R.TryGetValue(e, out var r) && Docs.Inline(r.Target, Docs.Entry(z, r.Target)) is { } u) bg = $"background:url({u}) center/cover;";
                    else if ((theme.Fill(pr) ?? theme.Of(b.One("bgRef"))) is { } f && f != "none") bg = $"background:{f};";
                    break;
                }
            sb.Append($"<div class=\"s\" style=\"{bg}\">");
            bool showMaster = !(slide.X.A("showMasterSp") is "0" or "false");
            if (showMaster && !(layout.X.A("showMasterSp") is "0" or "false")) Tree(master.X.One("cSld", "spTree"), master.R, sb, (1, 1, 0, 0), true, 0);
            if (showMaster) Tree(layout.X.One("cSld", "spTree"), layout.R, sb, (1, 1, 0, 0), true, 0);
            Tree(slide.X.One("cSld", "spTree"), slide.R, sb, (1, 1, 0, 0), false, 0);
            return sb.Append("</div>").ToString();
        }

        static XElement? Ph(XElement sp) => sp.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("nv", StringComparison.Ordinal)).One("nvPr", "ph");

        XElement? Match(XElement? tree, XElement ph)
        {
            string type = ph.A("type") is { Length: > 0 } t ? t : "obj", idx = ph.A("idx");
            var all = tree.K("sp").Concat(tree.K("pic")).Select(s => (S: s, P: Ph(s))).Where(x => x.P != null).ToList();
            static string N(string t) => t switch { "ctrTitle" => "title", "" or "obj" or "subTitle" or "tbl" or "chart" or "dgm" => "body", _ => t };
            return (idx.Length > 0 ? all.FirstOrDefault(x => x.P.A("idx") == idx).S : null) ?? all.FirstOrDefault(x => x.P.A("type") == type).S ?? all.FirstOrDefault(x => N(x.P.A("type")) == N(type)).S;
        }

        void Tree(XElement? tree, Dictionary<string, (string Target, string Type, bool External)> rels, StringBuilder sb, (double Sx, double Sy, double Dx, double Dy) m, bool inherited, int depth)
        {
            if (tree == null || depth > 12) return;
            foreach (var e0 in tree.Elements())
            {
                var e = e0.Name.LocalName == "AlternateContent" ? (e0.One("Choice")?.Elements().FirstOrDefault(x => x.Name.LocalName is "sp" or "pic" or "graphicFrame" or "grpSp") ?? e0.One("Fallback")?.Elements().FirstOrDefault()) : e0;
                if (e == null) continue;
                switch (e.Name.LocalName)
                {
                    case "grpSp":
                    {
                        var x = e.One("grpSpPr", "xfrm");
                        double cw = D(x.One("chExt").A("cx")), ch = D(x.One("chExt").A("cy"));
                        double sx = cw > 0 ? D(x.One("ext").A("cx")) / cw : 1, sy = ch > 0 ? D(x.One("ext").A("cy")) / ch : 1;
                        var n = (m.Sx * sx, m.Sy * sy, m.Dx + m.Sx * (D(x.One("off").A("x")) - D(x.One("chOff").A("x")) * sx), m.Dy + m.Sy * (D(x.One("off").A("y")) - D(x.One("chOff").A("y")) * sy));
                        Tree(e, rels, sb, x == null ? m : n, inherited, depth + 1);
                        break;
                    }
                    case "sp" or "cxnSp" or "pic":
                        // the master's and layout's placeholders are only templates
                        if (inherited && Ph(e) != null) break;
                        Shape(e, rels, sb, m);
                        break;
                    case "graphicFrame": Frame(e, rels, sb, m); break;
                }
            }
        }

        static string Box(XElement? x, (double Sx, double Sy, double Dx, double Dy) m, out double w, out double h)
        {
            double l = (m.Dx + m.Sx * D(x.One("off").A("x"))) / 12700, t = (m.Dy + m.Sy * D(x.One("off").A("y"))) / 12700;
            w = m.Sx * D(x.One("ext").A("cx")) / 12700;
            h = m.Sy * D(x.One("ext").A("cy")) / 12700;
            double rot = D(x.A("rot")) / 60000;
            var flip = (x.A("flipH") is "1" or "true" ? "scaleX(-1) " : "") + (x.A("flipV") is "1" or "true" ? "scaleY(-1)" : "");
            return $"left:{F(l)}pt;top:{F(t)}pt;width:{F(w)}pt;height:{F(h)}pt;{(rot != 0 ? $"rotate:{F(rot)}deg;" : "")}|{flip.Trim()}";
        }

        void Shape(XElement e, Dictionary<string, (string Target, string Type, bool External)> rels, StringBuilder sb, (double Sx, double Sy, double Dx, double Dy) m)
        {
            var pr = e.One("spPr");
            XElement? lay = null, mas = null;
            if (Ph(e) is { } ph)
            {
                lay = Match(layout.X.One("cSld", "spTree"), ph);
                mas = Match(master.X.One("cSld", "spTree"), lay != null ? Ph(lay)! : ph);
            }
            var x = pr.One("xfrm") ?? lay.One("spPr", "xfrm") ?? mas.One("spPr", "xfrm");
            if (x == null) return;
            var box = Box(x, m, out var w, out var h).Split('|');
            var flip = box[1].Length > 0 ? $"transform:{box[1]};" : "";
            var style = e.One("style");
            var fill = theme.Fill(pr) ?? (Ph(e) != null ? theme.Fill(lay.One("spPr")) ?? theme.Fill(mas.One("spPr")) : null) ?? (style.One("fillRef") is { } fr && fr.A("idx") is not ("0" or "") ? theme.Of(fr) : null);
            var ln = pr.One("ln") ?? lay.One("spPr", "ln") ?? mas.One("spPr", "ln");
            string? stroke = ln != null && theme.Fill(ln) is { } sf ? sf : style.One("lnRef") is { } lr && lr.A("idx") is not ("0" or "") ? theme.Of(lr) : null;
            if (stroke is "none" || stroke?.StartsWith("linear", StringComparison.Ordinal) == true) stroke = null;
            double sw = Math.Max(.25, D(ln.A("w"), 9525) / 12700);
            var dash = ln.One("prstDash").A("val") switch { "dash" or "lgDash" or "sysDash" => $"stroke-dasharray=\"{F(sw * 4)} {F(sw * 3)}\"", "dot" or "sysDot" => $"stroke-dasharray=\"{F(sw)} {F(sw * 2)}\"", _ => "" };

            // picture (its own element, or a shape filled with one)
            var blip = e.One("blipFill") ?? pr.One("blipFill");
            if (blip.One("blip") is { } bl)
            {
                var svgId = bl.Descendants().FirstOrDefault(s => s.Name.LocalName == "svgBlip").A("embed");
                string? u = null;
                foreach (var id in new[] { svgId, bl.A("embed") })
                    if (id.Length > 0 && rels.TryGetValue(id, out var r) && !r.External && (u = Docs.Inline(r.Target, Docs.Entry(z, r.Target))) != null) break;
                if (u != null)
                {
                    var c = blip.One("srcRect");
                    double cl = D(c.A("l")) / 100000, ct = D(c.A("t")) / 100000, cr = D(c.A("r")) / 100000, cb = D(c.A("b")) / 100000;
                    double iw = w / Math.Max(.01, 1 - cl - cr), ih = h / Math.Max(.01, 1 - ct - cb);
                    var geo = pr.One("prstGeom").A("prst");
                    var round = geo == "ellipse" ? "border-radius:50%;" : geo.Contains("ound", StringComparison.Ordinal) ? $"border-radius:{F(Math.Min(w, h) * .12)}pt;" : "";
                    var op = D(bl.One("alphaModFix").A("amt"), 100000) / 100000;
                    sb.Append($"<div style=\"{box[0]}{flip}overflow:hidden;{round}{(stroke != null ? $"outline:{F(sw)}pt solid {stroke};" : "")}{(op < 1 ? $"opacity:{F(op)};" : "")}\"><img src=\"{u}\" style=\"left:{F(-cl * iw)}pt;top:{F(-ct * ih)}pt;width:{F(iw)}pt;height:{F(ih)}pt;max-width:none\"></div>");
                }
                else sb.Append(Docs.Lost(bl.A("embed") is { Length: > 0 } no ? rels.TryGetValue(no, out var gone) ? gone.Target : no : bl.A("link"), $"width:{F(w)}pt;height:{F(h)}pt"));
                if (e.Name.LocalName == "pic") return;
            }
            else if (fill is not (null or "none") || stroke != null)
            {
                bool line = e.Name.LocalName == "cxnSp" || pr.One("prstGeom").A("prst") is "line" or "straightConnector1";
                double vw = Math.Max(w, .1), vh = Math.Max(h, .1);
                string g = Geometry(pr, vw, vh);
                string svgFill = line || fill is null or "none" ? "none" : fill;
                string defs = "";
                if (svgFill.StartsWith("linear", StringComparison.Ordinal))
                {
                    var stops = Regex.Matches(svgFill, @"(rgba\([^)]*\)) ([\d.]+)%");
                    double ang = (D(Regex.Match(svgFill, @"\(([\d.]+)deg").Groups[1].Value, 90) - 90) * Math.PI / 180;
                    var gid = "g" + Guid.NewGuid().ToString("N")[..8];
                    defs = $"<defs><linearGradient id=\"{gid}\" x1=\"{F(.5 - Math.Cos(ang) / 2)}\" y1=\"{F(.5 - Math.Sin(ang) / 2)}\" x2=\"{F(.5 + Math.Cos(ang) / 2)}\" y2=\"{F(.5 + Math.Sin(ang) / 2)}\">{string.Concat(stops.Select(s => $"<stop offset=\"{s.Groups[2].Value}%\" stop-color=\"{s.Groups[1].Value}\"/>"))}</linearGradient></defs>";
                    svgFill = $"url(#{gid})";
                }
                string heads = "";
                if (stroke != null)
                    foreach (var (end, mk) in new[] { ("headEnd", "marker-start"), ("tailEnd", "marker-end") })
                        if (ln.One(end).A("type") is { Length: > 0 } at && at != "none")
                        {
                            var mid = "a" + Guid.NewGuid().ToString("N")[..8];
                            defs += $"<marker id=\"{mid}\" viewBox=\"0 0 10 10\" refX=\"8\" refY=\"5\" markerWidth=\"5\" markerHeight=\"5\" orient=\"auto-start-reverse\"><path d=\"M0 0L10 5L0 10z\" fill=\"{stroke}\"/></marker>";
                            heads += $" {mk}=\"url(#{mid})\"";
                        }
                sb.Append($"<svg style=\"{box[0]}{flip}overflow:visible\" viewBox=\"0 0 {F(vw)} {F(vh)}\" preserveAspectRatio=\"none\">{defs}<g fill=\"{svgFill}\" stroke=\"{stroke ?? "none"}\" stroke-width=\"{F(sw)}\" {dash}{heads}>{g}</g></svg>");
            }

            if (e.One("txBody") is { } tx && tx.Descendants().Any(t => t.Name.LocalName is "t" or "fld"))
            {
                var bodies = new[] { tx.One("bodyPr"), lay.One("txBody", "bodyPr"), mas.One("txBody", "bodyPr") };
                string At(string a) => bodies.Select(b => b.A(a)).FirstOrDefault(v => v.Length > 0) ?? "";
                double In(string a, double or) => D(At(a), or) / 12700;
                var anchor = At("anchor") switch { "ctr" => "center", "b" => "flex-end", _ => "flex-start" };
                var scale = D(tx.One("bodyPr", "normAutofit").A("fontScale"), 100000) / 100000;
                var spc = 1 - D(tx.One("bodyPr", "normAutofit").A("lnSpcReduction")) / 100000;
                bool nowrap = At("wrap") == "none";
                var vert = At("vert") switch { "vert" or "eaVert" => "writing-mode:vertical-rl;", "vert270" => "writing-mode:vertical-rl;rotate:180deg;", _ => "" };
                sb.Append($"<div class=\"t\" style=\"{box[0]}padding:{F(In("tIns", 45720))}pt {F(In("rIns", 91440))}pt {F(In("bIns", 45720))}pt {F(In("lIns", 91440))}pt;justify-content:{anchor};{vert}{(nowrap ? "white-space:nowrap;" : "")}\">");
                sb.Append(Text(tx, lay, mas, Ph(e), style.One("fontRef") is { } fo ? theme.Of(fo) : null, scale, spc, rels)).Append("</div>");
            }
        }

        string Text(XElement tx, XElement? lay, XElement? mas, XElement? ph, string? refColor, double scale, double spc, Dictionary<string, (string Target, string Type, bool External)> rels)
        {
            var type = ph.A("type");
            var styles = master.X.One("txStyles");
            var deck = ph == null ? styles.One("otherStyle") : type is "title" or "ctrTitle" ? styles.One("titleStyle") : type is "dt" or "ftr" or "sldNum" ? styles.One("otherStyle") : styles.One("bodyStyle");
            var sources = new[] { ph == null ? pres.One("defaultTextStyle") : null, deck, mas.One("txBody", "lstStyle"), lay.One("txBody", "lstStyle"), tx.One("lstStyle") };
            var sb = new StringBuilder();
            var count = new int[10];
            foreach (var p in tx.K("p"))
            {
                var own = p.One("pPr");
                int lvl = Math.Clamp((int)D(own.A("lvl")), 0, 8);
                var chain = sources.Select(s => s.One($"lvl{lvl + 1}pPr")).Append(own).Where(s => s != null).ToList();
                string P(string a) => chain.Select(c => c.A(a)).LastOrDefault(v => v.Length > 0) ?? "";
                XElement? E(string n) => chain.Select(c => c.One(n)).LastOrDefault(v => v != null);
                var defs = chain.Take(chain.Count - (own != null ? 1 : 0)).Select(c => c.One("defRPr")).Where(d => d != null).ToList();
                string Run(XElement? r, out double size)
                {
                    var all = defs.Append(r).ToList();
                    string R(string a) => all.Select(c => c.A(a)).LastOrDefault(v => v.Length > 0) ?? "";
                    size = D(R("sz"), 1800) / 100 * scale;
                    var c = all.Select(d => theme.Fill(d)).LastOrDefault(v => v != null);
                    if (r == null || theme.Fill(r) == null) c = refColor != null && ph == null ? refColor : c;
                    if (c?.StartsWith("linear", StringComparison.Ordinal) == true) c = Regex.Match(c, @"rgba\([^)]*\)").Value;
                    var f = all.Select(d => d.One("latin").A("typeface")).LastOrDefault(v => v.Length > 0) ?? "+mn-lt";
                    f = f.StartsWith("+mj", StringComparison.Ordinal) ? theme.Major : f.StartsWith("+mn", StringComparison.Ordinal) ? theme.Minor : f;
                    var b = (int)D(R("baseline"));
                    return $"{Font(f)}font-size:{F(b != 0 ? size * .66 : size)}pt;{(c is not (null or "none") ? $"color:{c};" : "")}{(R("b") is "1" or "true" ? "font-weight:bold;" : "")}{(R("i") is "1" or "true" ? "font-style:italic;" : "")}{(R("u") is { Length: > 0 } u && u != "none" ? "text-decoration:underline;" : R("strike") is { Length: > 0 } st && st != "noStrike" ? "text-decoration:line-through;" : "")}{(R("cap") == "all" ? "text-transform:uppercase;" : "")}{(b > 0 ? "vertical-align:super;" : b < 0 ? "vertical-align:sub;" : "")}{(D(R("spc")) is var ls && ls != 0 ? $"letter-spacing:{F(ls / 100)}pt;" : "")}";
                }
                var t = new StringBuilder();
                double first = 0;
                string firstCss = "";
                foreach (var r in p.Elements())
                    switch (r.Name.LocalName)
                    {
                        case "r" or "fld":
                        {
                            var css = Run(r.One("rPr"), out var size);
                            if (first == 0) (first, firstCss) = (size, css);
                            var text = r.Name.LocalName == "fld" && r.A("type") == "slidenum" ? no.ToString() : r.One("t")?.Value ?? "";
                            t.Append($"<span style=\"{css}\">{Html.Esc(text)}</span>");
                            break;
                        }
                        case "br": t.Append("<br>"); break;
                    }
                bool blank = t.Length == 0;
                if (blank) { firstCss = Run(p.One("endParaRPr"), out first); t.Append($"<span style=\"{firstCss}\">&nbsp;</span>"); }
                // bullets
                var bul = chain.Select(c => c!.Elements().LastOrDefault(b => b.Name.LocalName is "buNone" or "buChar" or "buAutoNum" or "buBlip")).LastOrDefault(b => b != null);
                string mark = "";
                if (!blank && bul != null)
                {
                    if (bul.Name.LocalName == "buChar") mark = bul.A("char") is { Length: > 0 } ch ? ch[0] >= '\uF000' || ch is "§" or "Ø" or "ü" && E("buFont").A("typeface").StartsWith("Wing", StringComparison.Ordinal) ? ch is "ü" ? "✓" : ch is "Ø" ? "➢" : "▪" : E("buFont").A("typeface") == "Wingdings 3" ? "▶" : ch : "";
                    else if (bul.Name.LocalName == "buAutoNum")
                    {
                        int v = (int)D(bul.A("startAt"), 1) + count[lvl]++;
                        var k = bul.A("type");
                        var s = Counter(v, k.StartsWith("alphaLc", StringComparison.Ordinal) ? "lowerLetter" : k.StartsWith("alphaUc", StringComparison.Ordinal) ? "upperLetter" : k.StartsWith("romanLc", StringComparison.Ordinal) ? "lowerRoman" : k.StartsWith("romanUc", StringComparison.Ordinal) ? "upperRoman" : "decimal");
                        mark = k.EndsWith("ParenBoth", StringComparison.Ordinal) ? $"({s})" : k.EndsWith("ParenR", StringComparison.Ordinal) ? s + ")" : k.EndsWith("Plain", StringComparison.Ordinal) ? s : s + ".";
                    }
                }
                if (bul?.Name.LocalName != "buAutoNum") count[lvl] = 0;
                for (int i = lvl + 1; i < 10; i++) count[i] = 0;
                double mar = D(P("marL")) / 12700, ind = D(P("indent")) / 12700;
                double Space(string n) { var s = E(n); return s.One("spcPts") is { } pt ? D(pt.A("val")) / 100 : s.One("spcPct") is { } pc ? D(pc.A("val")) / 100000 * first : 0; }
                var ls = E("lnSpc");
                var lh = ls.One("spcPts") is { } lp ? $"{F(D(lp.A("val")) / 100)}pt" : F(D(ls.One("spcPct").A("val"), 100000) / 100000 * spc * 1.2);
                var bc = E("buClr") is { } bk ? theme.Of(bk) : null;
                if (mark.Length > 0) t.Insert(0, $"<span style=\"{firstCss}{(bc != null ? $"color:{bc};" : "")}text-decoration:none;font-weight:normal;display:inline-block;text-indent:0;min-width:{F(Math.Max(-ind, first * .6))}pt\">{Html.Esc(mark)}</span>");
                sb.Append($"<p style=\"margin-left:{F(mar)}pt;text-indent:{F(mark.Length > 0 || ind > 0 ? ind : 0)}pt;margin-top:{F(sb.Length > 0 ? Space("spcBef") : 0)}pt;margin-bottom:{F(Space("spcAft"))}pt;line-height:{lh};text-align:{P("algn") switch { "ctr" => "center", "r" => "right", "just" => "justify", _ => "left" }}\">{t}</p>");
            }
            return sb.ToString();
        }

        void Frame(XElement e, Dictionary<string, (string Target, string Type, bool External)> rels, StringBuilder sb, (double Sx, double Sy, double Dx, double Dy) m)
        {
            var box = Box(e.One("xfrm"), m, out var w, out var h).Split('|')[0];
            var data = e.One("graphic", "graphicData");
            if (data.One("tbl") is { } t)
            {
                var cols = t.One("tblGrid").K("gridCol").Select(c => D(c.A("w"))).ToList();
                double all = Math.Max(1, cols.Sum());
                bool head = t.One("tblPr").A("firstRow") is "1" or "true", band = t.One("tblPr").A("bandRow") is "1" or "true";
                sb.Append($"<div style=\"{box}height:auto\"><table><colgroup>{string.Concat(cols.Select(c => $"<col style=\"width:{F(c / all * 100)}%\">"))}</colgroup>");
                int ri = 0;
                foreach (var r in t.K("tr"))
                {
                    sb.Append($"<tr style=\"height:{F(D(r.A("h")) / 12700)}pt\">");
                    foreach (var c in r.K("tc"))
                    {
                        if (c.A("hMerge") is "1" or "true" || c.A("vMerge") is "1" or "true") continue;
                        var pr = c.One("tcPr");
                        // the built-in "Medium Style 2": accent header, banded rows
                        var fill = theme.Fill(pr) ?? (t.One("tblPr", "tableStyleId") == null ? null : head && ri == 0 ? "#" + theme.Named("accent1") : band && ri % 2 == 1 ? $"color-mix(in srgb,#{theme.Named("accent1")} 22%,#fff)" : band ? $"color-mix(in srgb,#{theme.Named("accent1")} 10%,#fff)" : null);
                        var css = new StringBuilder($"padding:{F(D(pr.A("marT"), 45720) / 12700)}pt {F(D(pr.A("marR"), 91440) / 12700)}pt {F(D(pr.A("marB"), 45720) / 12700)}pt {F(D(pr.A("marL"), 91440) / 12700)}pt;vertical-align:{pr.A("anchor") switch { "ctr" => "middle", "b" => "bottom", _ => "top" }};");
                        if (fill is not (null or "none")) css.Append($"background:{fill};");
                        foreach (var (n, s) in new[] { ("lnL", "left"), ("lnR", "right"), ("lnT", "top"), ("lnB", "bottom") })
                            if (pr.One(n) is { } bl) { if (theme.Fill(bl) is { } bc && bc != "none") css.Append($"border-{s}:{F(Math.Max(.5, D(bl.A("w"), 12700) / 12700))}pt solid {bc};"); }
                            else if (t.One("tblPr", "tableStyleId") != null) css.Append($"border-{s}:1pt solid #fff;");
                        string span = (D(c.A("gridSpan")) > 1 ? $" colspan=\"{(int)D(c.A("gridSpan"))}\"" : "") + (D(c.A("rowSpan")) > 1 ? $" rowspan=\"{(int)D(c.A("rowSpan"))}\"" : "");
                        sb.Append($"<td{span} style=\"{css}\">{(c.One("txBody") is { } tx ? Text(tx, null, null, null, head && ri == 0 && t.One("tblPr", "tableStyleId") != null ? "#" + theme.Named("lt1") : null, 1, 1, rels) : "")}</td>");
                    }
                    sb.Append("</tr>");
                    ri++;
                }
                sb.Append("</table></div>");
                return;
            }
            if (data.One("chart").A("id") is { Length: > 0 } cid && rels.TryGetValue(cid, out var cr)) { sb.Append($"<div style=\"{box}overflow:hidden;font-size:10pt\">{Chart(ChartPart(z, cr.Target), draw ? theme : null, w, h)}</div>"); return; }
            // SmartArt keeps a drawn copy of itself
            string? Drawn()
            {
                // its data part names the drawing; a slide may hold several
                if (rels.TryGetValue(data.One("relIds").A("dm"), out var dm) && Docs.Xml(Docs.Entry(z, dm.Target))?.Descendants().FirstOrDefault(x => x.Name.LocalName == "dataModelExt").A("relId") is { Length: > 0 } rid && rels.TryGetValue(rid, out var dr)) return dr.Target;
                return rels.Values.FirstOrDefault(r => r.Type == "diagramDrawing").Target;
            }
            if (data.One("relIds") != null && Drawn() is { } dd && Docs.Xml(Docs.Entry(z, dd)).One("spTree") is { } tree)
            {
                var x = e.One("xfrm");
                Tree(tree, Rels(z, dd), sb, (m.Sx, m.Sy, m.Dx + m.Sx * D(x.One("off").A("x")), m.Dy + m.Sy * D(x.One("off").A("y"))), false, 1);
            }
            else if (data?.Descendants().FirstOrDefault(p => p.Name.LocalName == "pic") is { } pic) Shape(pic, rels, sb, m);
        }

        static string Geometry(XElement? pr, double w, double h)
        {
            if (pr.One("custGeom") is { } cg)
            {
                var sb = new StringBuilder();
                foreach (var p in cg.One("pathLst").K("path"))
                {
                    double pw = D(p.A("w")), ph = D(p.A("h")), sx = pw > 0 ? w / pw : 1 / 12700.0, sy = ph > 0 ? h / ph : 1 / 12700.0;
                    var d = new StringBuilder();
                    double lx = 0, ly = 0;
                    foreach (var c in p.Elements())
                    {
                        var pts = c.K("pt").Select(q => (X: D(q.A("x")) * sx, Y: D(q.A("y")) * sy)).ToList();
                        string Pt() => string.Join(' ', pts.Select(q => $"{F(q.X)} {F(q.Y)}"));
                        switch (c.Name.LocalName)
                        {
                            case "moveTo": d.Append('M').Append(Pt()); break;
                            case "lnTo": d.Append('L').Append(Pt()); break;
                            case "cubicBezTo": d.Append('C').Append(Pt()); break;
                            case "quadBezTo": d.Append('Q').Append(Pt()); break;
                            case "close": d.Append('Z'); break;
                            case "arcTo":
                            {
                                double rx = D(c.A("wR")) * sx, ry = D(c.A("hR")) * sy, a = D(c.A("stAng")) / 60000 * Math.PI / 180, s = D(c.A("swAng")) / 60000 * Math.PI / 180;
                                double cx = lx - rx * Math.Cos(a), cy = ly - ry * Math.Sin(a);
                                pts = [(cx + rx * Math.Cos(a + s), cy + ry * Math.Sin(a + s))];
                                d.Append($"A{F(rx)} {F(ry)} 0 {(Math.Abs(s) > Math.PI ? 1 : 0)} {(s > 0 ? 1 : 0)} {Pt()}");
                                break;
                            }
                        }
                        if (pts.Count > 0) (lx, ly) = pts[^1];
                    }
                    sb.Append($"<path d=\"{d}\"/>");
                }
                return sb.ToString();
            }
            var adj = pr.One("prstGeom", "avLst").K("gd").ToDictionary(g => g.A("name"), g => D(g.A("fmla").Replace("val ", "")) / 100000);
            double A(string n, double or) => adj.TryGetValue(n, out var v) ? v : or;
            string Poly(params double[] p) => "<path d=\"M" + string.Join('L', p.Chunk(2).Select(q => $"{F(q[0] * w)} {F(q[1] * h)}")) + "Z\"/>";
            double min = Math.Min(w, h);
            switch (pr.One("prstGeom").A("prst"))
            {
                case "ellipse" or "flowChartConnector": return $"<ellipse cx=\"{F(w / 2)}\" cy=\"{F(h / 2)}\" rx=\"{F(w / 2)}\" ry=\"{F(h / 2)}\"/>";
                case "roundRect" or "flowChartAlternateProcess": { var r = F(min * Math.Min(.5, A("adj", .16667))); return $"<rect width=\"{F(w)}\" height=\"{F(h)}\" rx=\"{r}\" ry=\"{r}\"/>"; }
                case "flowChartTerminator": return $"<rect width=\"{F(w)}\" height=\"{F(h)}\" rx=\"{F(min / 2)}\"/>";
                case "line" or "straightConnector1": return $"<path d=\"M0 0L{F(w)} {F(h)}\" fill=\"none\"/>";
                case "bentConnector3": return $"<path d=\"M0 0H{F(w * A("adj1", .5))}V{F(h)}H{F(w)}\" fill=\"none\"/>";
                case "curvedConnector3": return $"<path d=\"M0 0C{F(w / 2)} 0 {F(w / 2)} {F(h)} {F(w)} {F(h)}\" fill=\"none\"/>";
                case "triangle" or "flowChartExtract": return Poly(A("adj", .5), 0, 1, 1, 0, 1);
                case "rtTriangle": return Poly(0, 0, 1, 1, 0, 1);
                case "diamond" or "flowChartDecision": return Poly(.5, 0, 1, .5, .5, 1, 0, .5);
                case "parallelogram" or "flowChartInputOutput": { var k = Math.Min(.9, A("adj", .25) * min / w); return Poly(k, 0, 1, 0, 1 - k, 1, 0, 1); }
                case "trapezoid": { var k = Math.Min(.5, A("adj", .25) * min / w); return Poly(k, 0, 1 - k, 0, 1, 1, 0, 1); }
                case "hexagon": { var k = Math.Min(.5, A("adj", .25) * min / w); return Poly(k, 0, 1 - k, 0, 1, .5, 1 - k, 1, k, 1, 0, .5); }
                case "octagon": { double kx = A("adj", .29289) * min / w, ky = A("adj", .29289) * min / h; return Poly(kx, 0, 1 - kx, 0, 1, ky, 1, 1 - ky, 1 - kx, 1, kx, 1, 0, 1 - ky, 0, ky); }
                case "pentagon": return Poly(.5, 0, 1, .382, .809, 1, .191, 1, 0, .382);
                case "homePlate": { var k = Math.Min(1, A("adj", .5) * min / w); return Poly(0, 0, 1 - k, 0, 1, .5, 1 - k, 1, 0, 1); }
                case "chevron": { var k = Math.Min(1, A("adj", .5) * min / w); return Poly(0, 0, 1 - k, 0, 1, .5, 1 - k, 1, 0, 1, k, .5); }
                case "rightArrow": { double k = Math.Min(1, A("adj2", .5) * min / w), t = (1 - A("adj1", .5)) / 2; return Poly(0, t, 1 - k, t, 1 - k, 0, 1, .5, 1 - k, 1, 1 - k, 1 - t, 0, 1 - t); }
                case "leftArrow": { double k = Math.Min(1, A("adj2", .5) * min / w), t = (1 - A("adj1", .5)) / 2; return Poly(1, t, k, t, k, 0, 0, .5, k, 1, k, 1 - t, 1, 1 - t); }
                case "downArrow": { double k = Math.Min(1, A("adj2", .5) * min / h), t = (1 - A("adj1", .5)) / 2; return Poly(t, 0, 1 - t, 0, 1 - t, 1 - k, 1, 1 - k, .5, 1, 0, 1 - k, t, 1 - k); }
                case "upArrow": { double k = Math.Min(1, A("adj2", .5) * min / h), t = (1 - A("adj1", .5)) / 2; return Poly(t, 1, 1 - t, 1, 1 - t, k, 1, k, .5, 0, 0, k, t, k); }
                case "plus" or "mathPlus": return Poly(.33, 0, .67, 0, .67, .33, 1, .33, 1, .67, .67, .67, .67, 1, .33, 1, .33, .67, 0, .67, 0, .33, .33, .33);
                case "star5": return Poly([.. Enumerable.Range(0, 10).SelectMany(i => { double a = Math.PI * i / 5 - Math.PI / 2, r = i % 2 == 0 ? .5 : .19; return new[] { .5 + r * Math.Cos(a), .5 + r * Math.Sin(a) }; })]);
                case "donut": { var k = A("adj", .25) * min; return $"<path fill-rule=\"evenodd\" d=\"M0 {F(h / 2)}A{F(w / 2)} {F(h / 2)} 0 1 1 {F(w)} {F(h / 2)}A{F(w / 2)} {F(h / 2)} 0 1 1 0 {F(h / 2)}ZM{F(k)} {F(h / 2)}A{F(w / 2 - k)} {F(h / 2 - k)} 0 1 0 {F(w - k)} {F(h / 2)}A{F(w / 2 - k)} {F(h / 2 - k)} 0 1 0 {F(k)} {F(h / 2)}Z\"/>"; }
                case "round2SameRect" or "round1Rect": { var r = min * A("adj1", .16667); return $"<path d=\"M0 {F(h)}V{F(r)}Q0 0 {F(r)} 0H{F(w - r)}Q{F(w)} 0 {F(w)} {F(r)}V{F(h)}Z\"/>"; }
                default: return $"<rect width=\"{F(w)}\" height=\"{F(h)}\"/>";
            }
        }
    }
}
