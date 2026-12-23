using System.Globalization;
using System.Text;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;

namespace Convertino.Services;

/// <summary>AutoCAD drawings: DWG ⇄ DXF, and model space drawn from above as SVG (which prints to a vector PDF).</summary>
public static class Cad
{
    static CadDocument Load(string src)
    {
        try { return Kinds.Ext(src) == "dwg" ? DwgReader.Read(src) : DxfReader.Read(src); }
        catch (Exception ex) when (ex is not IOException) { Log.Error("cad read", ex); throw new IOException(L.En("This drawing can't be read: it's damaged or from an unsupported AutoCAD version")); }
    }

    /// <summary>DWG → DXF and back, SVG, or a picture.</summary>
    public static async Task Convert(Job job, string to)
    {
        for (int i = 0; i < job.Inputs.Count; i++)
        {
            job.Token.ThrowIfCancellationRequested();
            job.Report(i, job.Inputs.Count, .1);
            var src = job.Inputs[i];
            var dst = Paths.Beside(src, to);
            await Task.Run(() =>
            {
                if (to == "svg") { File.WriteAllText(dst, ToSvg(src), new UTF8Encoding(false)); return; }
                var doc = Load(src);
                // AutoCAD 2010 or newer: older versions keep text in one code page and would lose Cyrillic or ə
                if (doc.Header.Version is not (ACadVersion.AC1024 or ACadVersion.AC1027 or ACadVersion.AC1032)) doc.Header.Version = ACadVersion.AC1024;
                // small DXFs leave out the standard layers and styles every DWG has to have
                try { doc.CreateDefaults(); } catch (Exception ex) { Log.Info($"cad defaults: {ex.Message}"); }
                try
                {
                    if (to == "dwg") DwgWriter.Write(dst, doc); else DxfWriter.Write(dst, doc, false);
                }
                catch (Exception ex)
                {
                    Log.Error("cad write", ex);
                    try { File.Delete(dst); } catch { }
                    throw new IOException(L.En("This drawing has parts that can't be written as {0}", to.ToUpperInvariant()));
                }
            }, job.Token);
            job.Outputs.Add(dst);
        }
        job.Summary = Images.SizeSummary(job);
    }

    /// <summary>2-D affine map.</summary>
    readonly record struct M(double A, double B, double C, double D, double E, double F)
    {
        public static readonly M One = new(1, 0, 0, 1, 0, 0);
        public (double X, double Y) At(double x, double y) => (A * x + C * y + E, B * x + D * y + F);
        public M Then(M o) => new(o.A * A + o.C * B, o.B * A + o.D * B, o.A * C + o.C * D, o.B * C + o.D * D, o.A * E + o.C * F + o.E, o.B * E + o.D * F + o.F);
        public double Scale => Math.Sqrt(Math.Abs(A * D - B * C));
        public double Angle => Math.Atan2(B, A);
    }

    abstract record Item(string Color);
    sealed record Path_(List<(double X, double Y)> Pts, bool Closed, bool Filled, string Color, double Width, int Group) : Item(Color);
    sealed record Say(double X, double Y, double H, double Rot, string Text, string Anchor, string Base, string Color) : Item(Color);

    const int MaxItems = 600_000;

    public static string ToSvg(string src)
    {
        var doc = Load(src);
        var items = new List<Item>();
        int group = 0, skipped = 0, visits = 0;
        // blocks inside blocks multiply: count what is looked at, not only what is drawn
        void Visit() { if (++visits > 4_000_000) throw new IOException(L.En("This drawing is too big to draw here")); }

        static string Hex(ACadSharp.Color c) => c.IsByLayer || c.IsByBlock ? "#000000" : c.Index is 7 or 0 or 255 && !c.IsTrueColor ? "#000000" : c is { R: > 235, G: > 235, B: > 235 } ? "#000000" : $"#{c.R:X2}{c.G:X2}{c.B:X2}";

        void Draw(Entity e, M m, string block, string? layer, int depth)
        {
            Visit();
            if (items.Count > MaxItems) throw new IOException(L.En("This drawing is too big to draw here"));
            if (e.IsInvisible) return;
            if (e.Layer is { } l && (!l.IsOn || l.Flags.HasFlag(ACadSharp.Tables.LayerFlags.Frozen))) return;
            string color = e.Color.IsByBlock ? block : e.Color.IsByLayer ? e.Layer?.Name == "0" && layer != null ? layer : Hex(e.Layer?.Color ?? e.Color) : Hex(e.Color);
            void Line(IEnumerable<XYZ> pts, bool closed, bool fill = false, double width = 0, bool mirror = false, int g = 0)
            {
                var p = pts.Where(q => double.IsFinite(q.X) && double.IsFinite(q.Y)).Select(q => m.At(mirror ? -q.X : q.X, q.Y)).ToList();
                if (p.Count > 0) items.Add(new Path_(p, closed, fill, color, width * m.Scale, g));
            }
            void Text(double x, double y, double h, double rot, string t, string anchor, string bas, bool mirror = false)
            {
                if (string.IsNullOrWhiteSpace(t) || h <= 0) return;
                var (px, py) = m.At(mirror ? -x : x, y);
                items.Add(new Say(px, py, h * m.Scale, m.Angle + rot, t, anchor, bas, color));
            }
            switch (e)
            {
                case Line ln: Line([ln.StartPoint, ln.EndPoint], false); break;
                case Arc a: Line(a.PolygonalVertexes(48), false, mirror: a.Normal.Z < 0); break;
                case Circle c: Line(Enumerable.Range(0, 72).Select(i => new XYZ(c.Center.X + c.Radius * Math.Cos(i * Math.PI / 36), c.Center.Y + c.Radius * Math.Sin(i * Math.PI / 36), 0)), true, mirror: c.Normal.Z < 0); break;
                case Ellipse el: Line(el.PolygonalVertexes(72), el.IsFullEllipse); break;
                case Spline s: if (s.TryPolygonalVertexes(Math.Clamp(s.ControlPoints.Count * 8, 32, 400), out var sp)) Line(sp, s.IsClosed); else if (s.FitPoints.Count > 1) Line(s.FitPoints, s.IsClosed); break;
                case LwPolyline lw: Line(Bulged(lw.Vertices.Select(v => (v.Location.X, v.Location.Y, v.Bulge)).ToList(), lw.IsClosed), lw.IsClosed, width: lw.ConstantWidth, mirror: lw.Normal.Z < 0); break;
                case Polyline2D p2: Line(Bulged(p2.Vertices.Select(v => (v.Location.X, v.Location.Y, v.Bulge)).ToList(), p2.IsClosed), p2.IsClosed, mirror: p2.Normal.Z < 0); break;
                case Polyline3D p3: Line(p3.Vertices.Select(v => v.Location), p3.IsClosed); break;
                case Solid so: Line([so.FirstCorner, so.SecondCorner, so.FourthCorner, so.ThirdCorner], true, true, mirror: so.Normal.Z < 0); break;
                case Face3D f3: Line([f3.FirstCorner, f3.SecondCorner, f3.ThirdCorner, f3.FourthCorner], true); break;
                case ACadSharp.Entities.Point pt: Line([pt.Location, new XYZ(pt.Location.X + 1e-9, pt.Location.Y, 0)], false); break;
                case Leader le: Line(le.Vertices, false); break;
                case Ray or XLine: break; // endless construction lines
                case Hatch h:
                {
                    int g = ++group;
                    foreach (var path in h.Paths)
                    {
                        var pts = new List<XYZ>();
                        foreach (var ed in path.Edges)
                            switch (ed)
                            {
                                case Hatch.BoundaryPath.Polyline pl: pts.AddRange(Bulged(pl.Vertices.Select(v => (v.X, v.Y, v.Z)).ToList(), true)); break;
                                case Hatch.BoundaryPath.Line hl: pts.Add(new XYZ(hl.Start.X, hl.Start.Y, 0)); pts.Add(new XYZ(hl.End.X, hl.End.Y, 0)); break;
                                default: try { var ent = ed.ToEntity(); pts.AddRange(ent is Arc ha ? ha.PolygonalVertexes(32) : ent is Circle hc ? Enumerable.Range(0, 48).Select(i => new XYZ(hc.Center.X + hc.Radius * Math.Cos(i * Math.PI / 24), hc.Center.Y + hc.Radius * Math.Sin(i * Math.PI / 24), 0)) : ent is Ellipse he ? he.PolygonalVertexes(48) : ent is Spline hs && hs.TryPolygonalVertexes(64, out var hv) ? hv : []); } catch { } break;
                            }
                        if (pts.Count > 2) Line(pts, true, true, h.IsSolid ? 0 : -1, h.Normal.Z < 0, g);
                    }
                    break;
                }
                case MText mt:
                {
                    var lines = mt.GetPlainTextLines();
                    int ap = (int)mt.AttachmentPoint; // 1..9: top left … bottom right
                    double rot = Math.Atan2(mt.AlignmentPoint.Y, mt.AlignmentPoint.X), step = mt.Height * 1.66 * (mt.LineSpacing > 0 ? mt.LineSpacing : 1);
                    // break long lines the way the text frame does
                    var wrapped = lines.SelectMany(t => Wrap(t, mt.RectangleWidth > 0 ? (int)Math.Max(4, mt.RectangleWidth / (mt.Height * .62)) : int.MaxValue)).ToList();
                    int row = (ap - 1) / 3;
                    double y0 = row == 0 ? -mt.Height : row == 1 ? step * (wrapped.Count - 1) / 2 - mt.Height / 2 : step * (wrapped.Count - 1);
                    for (int i = 0; i < wrapped.Count; i++)
                    {
                        double dy = y0 - i * step;
                        Text(mt.InsertPoint.X - dy * Math.Sin(rot), mt.InsertPoint.Y + dy * Math.Cos(rot), mt.Height, rot, wrapped[i], ((ap - 1) % 3) switch { 1 => "middle", 2 => "end", _ => "start" }, "");
                    }
                    break;
                }
                case AttributeDefinition: break;
                case TextEntity te:
                {
                    var hz = te.HorizontalAlignment;
                    bool use = hz is not (TextHorizontalAlignment.Left or TextHorizontalAlignment.Aligned or TextHorizontalAlignment.Fit) || te.VerticalAlignment != TextVerticalAlignmentType.Baseline;
                    var at = use && (te.AlignmentPoint.X != 0 || te.AlignmentPoint.Y != 0) ? te.AlignmentPoint : te.InsertPoint;
                    Text(at.X, at.Y, te.Height, te.Rotation, te.Value.Replace("%%d", "°", StringComparison.OrdinalIgnoreCase).Replace("%%c", "⌀", StringComparison.OrdinalIgnoreCase).Replace("%%p", "±", StringComparison.OrdinalIgnoreCase).Replace("%%u", "", StringComparison.OrdinalIgnoreCase).Replace("%%o", "", StringComparison.OrdinalIgnoreCase),
                        hz switch { TextHorizontalAlignment.Center or TextHorizontalAlignment.Middle => "middle", TextHorizontalAlignment.Right => "end", _ => "start" },
                        hz == TextHorizontalAlignment.Middle || te.VerticalAlignment == TextVerticalAlignmentType.Middle ? "central" : te.VerticalAlignment == TextVerticalAlignmentType.Top ? "hanging" : "", te.Normal.Z < 0);
                    break;
                }
                case Insert ins when ins.Block != null && depth < 16:
                {
                    var b = ins.Block.BlockEntity?.BasePoint ?? XYZ.Zero;
                    double cs = Math.Cos(ins.Rotation), sn = Math.Sin(ins.Rotation);
                    for (int r = 0; r < Math.Clamp((int)ins.RowCount, 1, 500); r++)
                        for (int c = 0; c < Math.Clamp((int)ins.ColumnCount, 1, 500); c++)
                        {
                            Visit();
                            double ox = c * ins.ColumnSpacing, oy = r * ins.RowSpacing;
                            var t = new M(1, 0, 0, 1, -b.X, -b.Y).Then(new(ins.XScale, 0, 0, ins.YScale, ox, oy)).Then(new(cs, sn, -sn, cs, ins.InsertPoint.X, ins.InsertPoint.Y));
                            if (ins.Normal.Z < 0) t = t.Then(new(-1, 0, 0, 1, 0, 0));
                            foreach (var k in ins.Block.Entities) Draw(k, t.Then(m), color, color, depth + 1);
                        }
                    foreach (var at in ins.Attributes) Draw(at, m, color, layer, depth + 1);
                    break;
                }
                case Dimension d when d.Block != null && depth < 16:
                    foreach (var k in d.Block.Entities) Draw(k, m, color, color, depth + 1);
                    break;
                default: skipped++; break;
            }
        }
        foreach (var e in doc.Entities.ToList())
            try { Draw(e, M.One, "#000000", null, 0); }
            catch (Exception ex) when (ex is not IOException) { skipped++; if (skipped < 5) Log.Info($"cad: {e.GetType().Name} skipped: {ex.Message}"); }
        if (skipped > 0) Log.Info($"cad: {skipped} object(s) not drawn");
        if (items.Count == 0) throw new IOException(L.En("Nothing to draw: this drawing's model space is empty"));

        // the picture's frame: a stray object light-years away mustn't shrink the rest to a dot
        var xs = items.SelectMany(i => i is Path_ p ? p.Pts.Select(q => q.X) : [((Say)i).X]).Order().ToList();
        var ys = items.SelectMany(i => i is Path_ p ? p.Pts.Select(q => q.Y) : [((Say)i).Y]).Order().ToList();
        static (double, double) Range(List<double> v)
        {
            double lo = v[0], hi = v[^1], a = v[v.Count / 100], b = v[v.Count - 1 - v.Count / 100], s = Math.Max(b - a, 1e-6);
            return (lo < a - s * 5 ? a - s * .1 : lo, hi > b + s * 5 ? b + s * .1 : hi);
        }
        var (x0, x1) = Range(xs);
        var (y0_, y1) = Range(ys);
        double maxH = items.OfType<Say>().Select(s => s.H).Where(h => h < (y1 - y0_) / 2 + 1).DefaultIfEmpty(0).Max();
        x0 -= maxH; x1 += maxH; y0_ -= maxH; y1 += maxH;
        double w = Math.Max(x1 - x0, 1e-6), h_ = Math.Max(y1 - y0_, 1e-6), k = 1500 / Math.Max(w, h_);
        const double pad = 30;
        string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        string Pt((double X, double Y) q) => $"{F((q.X - x0) * k + pad)} {F((y1 - q.Y) * k + pad)}";
        double W = w * k + 2 * pad, H = h_ * k + 2 * pad;
        var sb = new StringBuilder($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{F(W)}\" height=\"{F(H)}\" viewBox=\"0 0 {F(W)} {F(H)}\"><rect width=\"100%\" height=\"100%\" fill=\"#fff\"/><g fill=\"none\" stroke-width=\".8\" stroke-linecap=\"round\" stroke-linejoin=\"round\">");
        for (int i = 0; i < items.Count; i++)
            switch (items[i])
            {
                case Path_ { Filled: true } p:
                {
                    // a hatch with holes is one path
                    var d = new StringBuilder();
                    int j = i;
                    for (; j < items.Count && items[j] is Path_ { Filled: true } q && (q == p || p.Group > 0 && q.Group == p.Group); j++) d.Append('M').Append(string.Join('L', q.Pts.Select(Pt))).Append('Z');
                    sb.Append($"<path d=\"{d}\" fill=\"{p.Color}\" fill-rule=\"evenodd\"{(p.Width < 0 ? " fill-opacity=\".18\"" : "")}/>");
                    i = j - 1;
                    break;
                }
                case Path_ p:
                    sb.Append($"<path d=\"M{string.Join('L', p.Pts.Select(Pt))}{(p.Closed ? "Z" : "")}\" stroke=\"{p.Color}\"{(p.Width * k > .8 ? $" stroke-width=\"{F(p.Width * k)}\"" : "")}/>");
                    break;
                case Say s:
                {
                    var at = Pt((s.X, s.Y)).Split(' ');
                    sb.Append($"<text x=\"{at[0]}\" y=\"{at[1]}\" font-family=\"Arial,'Liberation Sans',sans-serif\" font-size=\"{F(Math.Max(.3, s.H * k * 1.38))}\" fill=\"{s.Color}\" text-anchor=\"{s.Anchor}\"{(s.Base.Length > 0 ? $" dominant-baseline=\"{s.Base}\"" : "")}{(Math.Abs(s.Rot) > 1e-4 ? $" transform=\"rotate({F(-s.Rot * 180 / Math.PI)} {at[0]} {at[1]})\"" : "")}>{Html.Esc(Html.Clean(s.Text))}</text>");
                    break;
                }
            }
        return sb.Append("</g></svg>").ToString();
    }

    static IEnumerable<string> Wrap(string t, int max)
    {
        if (t.Length <= max) { yield return t; yield break; }
        var line = new StringBuilder();
        foreach (var word in t.Split(' '))
        {
            if (line.Length > 0 && line.Length + word.Length + 1 > max) { yield return line.ToString(); line.Clear(); }
            if (line.Length > 0) line.Append(' ');
            line.Append(word);
        }
        yield return line.ToString();
    }

    /// <summary>Polyline arcs (a bulge is tan of a quarter of the angle) as short lines.</summary>
    static List<XYZ> Bulged(List<(double X, double Y, double Bulge)> v, bool closed)
    {
        var o = new List<XYZ>();
        for (int i = 0; i < v.Count; i++)
        {
            var a = v[i];
            o.Add(new XYZ(a.X, a.Y, 0));
            if (Math.Abs(a.Bulge) < 1e-9 || i == v.Count - 1 && !closed) continue;
            var b = v[(i + 1) % v.Count];
            double dx = b.X - a.X, dy = b.Y - a.Y, chord = Math.Sqrt(dx * dx + dy * dy), th = 4 * Math.Atan(a.Bulge);
            if (chord < 1e-12) continue;
            double r = chord / 2 / Math.Sin(th / 2), f = r * Math.Cos(th / 2);
            double cx = (a.X + b.X) / 2 - dy / chord * f, cy = (a.Y + b.Y) / 2 + dx / chord * f, s = Math.Atan2(a.Y - cy, a.X - cx);
            int n = Math.Clamp((int)(Math.Abs(th) / .12), 3, 64);
            for (int j = 1; j < n; j++) o.Add(new XYZ(cx + Math.Abs(r) * Math.Cos(s + th * j / n), cy + Math.Abs(r) * Math.Sin(s + th * j / n), 0));
        }
        return o;
    }
}
