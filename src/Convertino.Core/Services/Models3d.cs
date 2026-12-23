using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using ImageMagick;

namespace Convertino.Services;

/// <summary>3-D meshes: STL, OBJ, PLY, OFF, 3MF and GLB into one another, and a shaded picture. Geometry only: no materials or scenes.</summary>
public static class Models3d
{
    sealed class Mesh
    {
        public List<Vector3> V = [];
        public List<(int A, int B, int C)> F = [];
        public void Poly(IReadOnlyList<int> p) { for (int i = 2; i < p.Count; i++) F.Add((p[0], p[i - 1], p[i])); }
    }

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    const int MaxFaces = 20_000_000;
    static IOException Bad => new(L.En("This 3D model is damaged"));

    public static async Task Convert(Job job, string to)
    {
        for (int i = 0; i < job.Inputs.Count; i++)
        {
            job.Token.ThrowIfCancellationRequested();
            job.Report(i, job.Inputs.Count, .1);
            var src = job.Inputs[i];
            var dst = Paths.Beside(src, to);
            int faces = 0;
            await Task.Run(() =>
            {
                var m = Read(src);
                faces = m.F.Count;
                switch (to)
                {
                    case "stl": Stl(m, dst); break;
                    case "obj": Text(dst, w => { foreach (var v in m.V) w.WriteLine(string.Create(Inv, $"v {v.X} {v.Y} {v.Z}")); foreach (var f in m.F) w.WriteLine($"f {f.A + 1} {f.B + 1} {f.C + 1}"); }); break;
                    case "off": Text(dst, w => { w.WriteLine("OFF"); w.WriteLine($"{m.V.Count} {m.F.Count} 0"); foreach (var v in m.V) w.WriteLine(string.Create(Inv, $"{v.X} {v.Y} {v.Z}")); foreach (var f in m.F) w.WriteLine($"3 {f.A} {f.B} {f.C}"); }); break;
                    case "ply": Ply(m, dst); break;
                    case "3mf": ThreeMf(m, dst); break;
                    case "glb": Glb(m, dst); break;
                    case "png": Render(m, dst); break;
                    default: throw new NotSupportedException(to);
                }
            }, job.Token);
            job.Outputs.Add(dst);
            job.Summary = L.N(faces, "{0:N0} triangle", "{0:N0} triangles") + " · " + Images.SizeSummary(job);
        }
    }

    static float N(string s) => float.TryParse(s, NumberStyles.Float, Inv, out var v) && float.IsFinite(v) ? v : throw Bad;
    static string[] Words(string l) => l.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);

    static Mesh Read(string src)
    {
        Mesh m;
        try
        {
            m = Kinds.Ext(src) switch { "stl" => ReadStl(src), "obj" => ReadObj(src), "ply" => ReadPly(src), "off" => ReadOff(src), "3mf" => Read3mf(src), "glb" or "gltf" => ReadGltf(src), var e => throw new NotSupportedException(e) };
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or EndOfStreamException or FormatException or NullReferenceException or InvalidOperationException or OverflowException or KeyNotFoundException or System.Text.Json.JsonException) { Log.Error("model", ex); throw Bad; }
        if (m.F.Count == 0) throw new IOException(L.En("No surfaces in this 3D model"));
        if (m.F.Any(f => (uint)f.A >= m.V.Count || (uint)f.B >= m.V.Count || (uint)f.C >= m.V.Count)) throw Bad;
        return m;
    }

    sealed class Weld(Mesh m)
    {
        readonly Dictionary<Vector3, int> _at = [];
        public int Add(Vector3 v) { if (!_at.TryGetValue(v, out var i)) { _at[v] = i = m.V.Count; m.V.Add(v); } return i; }
    }

    static Mesh ReadStl(string src)
    {
        var m = new Mesh();
        var weld = new Weld(m);
        var d = File.ReadAllBytes(src);
        // "solid" also opens some binary files: their size gives them away
        if (d.Length >= 84 && BitConverter.ToUInt32(d, 80) is var n && 84 + 50L * n == d.Length || !Encoding.ASCII.GetString(d, 0, Math.Min(d.Length, 512)).Contains("facet", StringComparison.OrdinalIgnoreCase))
        {
            if (d.Length < 84) throw Bad;
            uint count = Math.Min(BitConverter.ToUInt32(d, 80), (uint)((d.Length - 84) / 50));
            Vector3 V(int o) => new(BitConverter.ToSingle(d, o), BitConverter.ToSingle(d, o + 4), BitConverter.ToSingle(d, o + 8));
            for (int i = 0, o = 96; i < count; i++, o += 50) m.F.Add((weld.Add(V(o)), weld.Add(V(o + 12)), weld.Add(V(o + 24))));
            return m;
        }
        var t = new List<int>(3);
        foreach (var l in File.ReadLines(src))
        {
            var w = Words(l);
            if (w.Length < 4 || !w[0].Equals("vertex", StringComparison.OrdinalIgnoreCase)) continue;
            t.Add(weld.Add(new(N(w[1]), N(w[2]), N(w[3]))));
            if (t.Count == 3) { m.F.Add((t[0], t[1], t[2])); t.Clear(); }
        }
        return m;
    }

    static Mesh ReadObj(string src)
    {
        var m = new Mesh();
        foreach (var l in File.ReadLines(src))
        {
            var w = Words(l);
            if (w.Length < 4) continue;
            if (w[0] == "v") m.V.Add(new(N(w[1]), N(w[2]), N(w[3])));
            else if (w[0] == "f") m.Poly([.. w.Skip(1).Select(x => int.Parse(x.Split('/')[0], Inv) is var i && i < 0 ? m.V.Count + i : i - 1)]);
            if (m.F.Count > MaxFaces) throw new IOException(L.En("This 3D model is too big"));
        }
        return m;
    }

    static Mesh ReadOff(string src)
    {
        // line by line: a vertex or a face may be followed by its colour
        using var e = File.ReadLines(src).Select(l => Words(l.Split('#')[0])).Where(w => w.Length > 0).GetEnumerator();
        string[] Next() => e.MoveNext() ? e.Current : throw Bad;
        var h = Next();
        if (h[0].EndsWith("OFF", StringComparison.OrdinalIgnoreCase)) h = h.Length > 2 ? h[1..] : Next();
        int nv = int.Parse(h[0], Inv), nf = int.Parse(h[1], Inv);
        var m = new Mesh();
        for (int i = 0; i < nv; i++) { var w = Next(); m.V.Add(new(N(w[0]), N(w[1]), N(w[2]))); }
        for (int i = 0; i < nf; i++) { var w = Next(); m.Poly([.. w.Skip(1).Take(int.Parse(w[0], Inv)).Select(x => int.Parse(x, Inv))]); }
        return m;
    }

    static Mesh ReadPly(string src)
    {
        var d = File.ReadAllBytes(src);
        int end = Encoding.ASCII.GetString(d, 0, Math.Min(d.Length, 1 << 16)).IndexOf("end_header", StringComparison.Ordinal);
        if (end < 0) throw Bad;
        var head = Encoding.ASCII.GetString(d, 0, end).Split('\n').Select(l => Words(l.Trim())).Where(w => w.Length > 0).ToList();
        int p = Array.IndexOf(d, (byte)'\n', end) + 1;
        var fmt = head.First(w => w[0] == "format")[1];
        var els = new List<(string Name, int Count, List<(string Name, string Type, string? Len)> Props)>();
        foreach (var w in head)
            if (w[0] == "element") els.Add((w[1], int.Parse(w[2], Inv), []));
            else if (w[0] == "property") els[^1].Props.Add(w[1] == "list" ? (w[4], w[3], w[2]) : (w[2], w[1], null));
        var words = fmt == "ascii" ? Encoding.ASCII.GetString(d, p, d.Length - p).Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries) : null;
        int at = 0;
        bool big = fmt == "binary_big_endian";
        double Next(string type)
        {
            if (words != null) return double.Parse(words[at++], Inv);
            var s = d.AsSpan(p);
            switch (type)
            {
                case "char" or "int8": p++; return (sbyte)s[0];
                case "uchar" or "uint8": p++; return s[0];
                case "short" or "int16": p += 2; return big ? BinaryPrimitives.ReadInt16BigEndian(s) : BinaryPrimitives.ReadInt16LittleEndian(s);
                case "ushort" or "uint16": p += 2; return big ? BinaryPrimitives.ReadUInt16BigEndian(s) : BinaryPrimitives.ReadUInt16LittleEndian(s);
                case "int" or "int32": p += 4; return big ? BinaryPrimitives.ReadInt32BigEndian(s) : BinaryPrimitives.ReadInt32LittleEndian(s);
                case "uint" or "uint32": p += 4; return big ? BinaryPrimitives.ReadUInt32BigEndian(s) : BinaryPrimitives.ReadUInt32LittleEndian(s);
                case "float" or "float32": p += 4; return big ? BinaryPrimitives.ReadSingleBigEndian(s) : BinaryPrimitives.ReadSingleLittleEndian(s);
                case "double" or "float64": p += 8; return big ? BinaryPrimitives.ReadDoubleBigEndian(s) : BinaryPrimitives.ReadDoubleLittleEndian(s);
                default: throw Bad;
            }
        }
        var m = new Mesh();
        if (els.Any(x => x.Props.Count == 0 && x.Count > 0)) throw Bad;
        foreach (var (name, count, props) in els)
            for (int i = 0; i < count; i++)
            {
                var v = new Vector3();
                foreach (var (pn, type, len) in props)
                {
                    if (len != null)
                    {
                        int n = (int)Next(len);
                        if (n is < 0 or > 10000) throw Bad;
                        var idx = new int[n];
                        for (int k = 0; k < n; k++) idx[k] = (int)Next(type);
                        if (name == "face" && pn.StartsWith("vertex_ind", StringComparison.Ordinal)) m.Poly(idx);
                        continue;
                    }
                    float x = (float)Next(type);
                    if (pn == "x") v.X = x; else if (pn == "y") v.Y = x; else if (pn == "z") v.Z = x;
                }
                if (name == "vertex") m.V.Add(v);
            }
        return m;
    }

    static void Limit(Mesh m) { if (m.F.Count > MaxFaces || m.V.Count > 3 * MaxFaces) throw new IOException(L.En("This 3D model is too big")); }

    static Mesh Read3mf(string src)
    {
        using var z = ZipFile.OpenRead(src);
        var m = new Mesh();
        var parts = new Dictionary<string, System.Xml.Linq.XElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in z.Entries.Where(e => e.FullName.EndsWith(".model", StringComparison.OrdinalIgnoreCase)).ToList())
            if (Docs.Xml(Docs.Entry(z, e.FullName)) is { } x) parts[e.FullName] = x;
        var objects = new Dictionary<(string Part, string Id), System.Xml.Linq.XElement>();
        foreach (var (part, x) in parts) foreach (var o in x.One("resources").K("object")) objects[(part, o.A("id"))] = o;
        // twelve numbers, row by row, for row vectors: the same way round as Matrix4x4
        static Matrix4x4 At(string t)
        {
            var w = Words(t);
            if (w.Length != 12) return Matrix4x4.Identity;
            var f = w.Select(N).ToArray();
            return new(f[0], f[1], f[2], 0, f[3], f[4], f[5], 0, f[6], f[7], f[8], 0, f[9], f[10], f[11], 1);
        }
        int visits = 0;
        void Put(string part, string id, Matrix4x4 at, int depth)
        {
            if (depth > 16 || !objects.TryGetValue((part, id), out var o)) return;
            if (++visits > 200_000) throw new IOException(L.En("This 3D model is too big"));
            if (o.One("mesh") is { } mesh)
            {
                int b = m.V.Count;
                bool flip = at.GetDeterminant() < 0;
                foreach (var v in mesh.One("vertices").K("vertex")) m.V.Add(Vector3.Transform(new Vector3(N(v.A("x")), N(v.A("y")), N(v.A("z"))), at));
                foreach (var t in mesh.One("triangles").K("triangle"))
                {
                    int v1 = b + int.Parse(t.A("v1"), Inv), v2 = b + int.Parse(t.A("v2"), Inv), v3 = b + int.Parse(t.A("v3"), Inv);
                    m.F.Add(flip ? (v1, v3, v2) : (v1, v2, v3));
                }
                Limit(m);
            }
            foreach (var c in o.One("components").K("component"))
                Put(c.A("path") is { Length: > 0 } p ? p.TrimStart('/') : part, c.A("objectid"), At(c.A("transform")) * at, depth + 1);
        }
        foreach (var (part, x) in parts)
            foreach (var i in x.One("build").K("item")) Put(i.A("path") is { Length: > 0 } p ? p.TrimStart('/') : part, i.A("objectid"), At(i.A("transform")), 0);
        // no build list: whatever it holds
        if (m.F.Count == 0) foreach (var (part, id) in objects.Where(o => o.Value.One("mesh") != null).Select(o => o.Key).ToList()) Put(part, id, Matrix4x4.Identity, 16);
        return m;
    }

    static Mesh ReadGltf(string src)
    {
        var d = File.ReadAllBytes(src);
        JsonNode j;
        byte[]? bin = null;
        if (d.Length > 20 && BitConverter.ToUInt32(d, 0) == 0x46546C67)
        {
            int len = (int)BitConverter.ToUInt32(d, 12);
            j = JsonNode.Parse(d.AsSpan(20, len))!;
            if (d.Length > 28 + len) bin = d.AsSpan(28 + len, (int)BitConverter.ToUInt32(d, 20 + len)).ToArray();
        }
        else j = JsonNode.Parse(d)!;
        var dir = Path.GetFullPath(Path.GetDirectoryName(Path.GetFullPath(src))!) + Path.DirectorySeparatorChar;
        var buffers = (j["buffers"]?.AsArray() ?? []).Select(b =>
        {
            var u = b?["uri"]?.ToString();
            if (u == null) return bin ?? throw Bad;
            if (u.StartsWith("data:", StringComparison.Ordinal)) return System.Convert.FromBase64String(u[(u.IndexOf(',') + 1)..]);
            var p = Path.GetFullPath(Path.Combine(dir, Uri.UnescapeDataString(u)));
            if (u.Contains(':') || !p.StartsWith(dir, StringComparison.OrdinalIgnoreCase) || !File.Exists(p)) throw new IOException(L.En("This model's data file is missing: {0}", Path.GetFileName(u)));
            return File.ReadAllBytes(p);
        }).ToList();
        var m = new Mesh();
        (byte[] B, int At, int Stride, int Count, int Type) Acc(int i)
        {
            var a = j["accessors"]![i]!;
            if (a["sparse"] != null || a["bufferView"] == null) throw new IOException(L.En("This glTF uses features Convertino doesn't read"));
            var v = j["bufferViews"]![a["bufferView"]!.GetValue<int>()]!;
            int type = a["componentType"]!.GetValue<int>(), size = (type is 5120 or 5121 ? 1 : type is 5122 or 5123 ? 2 : 4) * (a["type"]!.ToString() == "VEC3" ? 3 : 1);
            var data = buffers[v["buffer"]!.GetValue<int>()];
            int at = (v["byteOffset"]?.GetValue<int>() ?? 0) + (a["byteOffset"]?.GetValue<int>() ?? 0), step = v["byteStride"]?.GetValue<int>() ?? size, count = a["count"]!.GetValue<int>();
            if (at < 0 || count < 0 || step < size || count > 0 && at + (long)(count - 1) * step + size > data.Length) throw Bad;
            return (data, at, step, count, type);
        }
        var seen = new HashSet<int>();
        void Node(int i, Matrix4x4 up, int depth)
        {
            // a scene is a tree: a node met twice is a damaged file, or one made to never end
            if (depth > 500 || !seen.Add(i)) return;
            var n = j["nodes"]![i]!;
            Matrix4x4 l;
            if (n["matrix"] is JsonArray mx) { var f = mx.Select(x => x!.GetValue<float>()).ToArray(); l = new(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11], f[12], f[13], f[14], f[15]); }
            else
            {
                float[] A(string k, params float[] or) => n[k] is JsonArray a ? [.. a.Select(x => x!.GetValue<float>())] : or;
                var (s, r, t) = (A("scale", 1, 1, 1), A("rotation", 0, 0, 0, 1), A("translation", 0, 0, 0));
                l = Matrix4x4.CreateScale(s[0], s[1], s[2]) * Matrix4x4.CreateFromQuaternion(new(r[0], r[1], r[2], r[3])) * Matrix4x4.CreateTranslation(t[0], t[1], t[2]);
            }
            var w = l * up;
            if (n["mesh"] is { } mi)
                foreach (var p in j["meshes"]![mi.GetValue<int>()]!["primitives"]!.AsArray())
                {
                    if ((p!["mode"]?.GetValue<int>() ?? 4) != 4) continue;
                    if (p["extensions"]?["KHR_draco_mesh_compression"] != null) throw new IOException(L.En("This glTF uses features Convertino doesn't read"));
                    var (b, at, st, c, ty) = Acc(p["attributes"]!["POSITION"]!.GetValue<int>());
                    if (ty != 5126) throw new IOException(L.En("This glTF uses features Convertino doesn't read"));
                    int first = m.V.Count;
                    // glTF is Y-up, everything else here Z-up
                    for (int k = 0; k < c; k++) { var v = Vector3.Transform(new Vector3(BitConverter.ToSingle(b, at + k * st), BitConverter.ToSingle(b, at + k * st + 4), BitConverter.ToSingle(b, at + k * st + 8)), w); m.V.Add(new(v.X, -v.Z, v.Y)); }
                    var idx = new List<int>();
                    if (p["indices"] is { } ii) { var (ib, ia, ist, ic, it) = Acc(ii.GetValue<int>()); for (int k = 0; k < ic; k++) idx.Add(first + (it == 5121 ? ib[ia + k * ist] : it == 5123 ? BitConverter.ToUInt16(ib, ia + k * ist) : (int)BitConverter.ToUInt32(ib, ia + k * ist))); }
                    else idx.AddRange(Enumerable.Range(first, c));
                    for (int k = 0; k + 2 < idx.Count; k += 3) m.F.Add((idx[k], idx[k + 1], idx[k + 2]));
                    Limit(m);
                }
            foreach (var k in n["children"]?.AsArray() ?? []) Node(k!.GetValue<int>(), w, depth + 1);
        }
        foreach (var r in j["scenes"]?[j["scene"]?.GetValue<int>() ?? 0]?["nodes"]?.AsArray() ?? []) Node(r!.GetValue<int>(), Matrix4x4.Identity, 0);
        return m;
    }

    static void Text(string dst, Action<StreamWriter> write) { using var w = new StreamWriter(dst, false, new UTF8Encoding(false)) { NewLine = "\n" }; write(w); }

    static Vector3 Normal(Mesh m, (int A, int B, int C) f) { var n = Vector3.Cross(m.V[f.B] - m.V[f.A], m.V[f.C] - m.V[f.A]); return n.LengthSquared() > 0 ? Vector3.Normalize(n) : n; }

    static void Stl(Mesh m, string dst)
    {
        using var w = new BinaryWriter(File.Create(dst));
        w.Write(Encoding.ASCII.GetBytes("Convertino".PadRight(80)));
        w.Write((uint)m.F.Count);
        void V(Vector3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
        foreach (var f in m.F) { V(Normal(m, f)); V(m.V[f.A]); V(m.V[f.B]); V(m.V[f.C]); w.Write((ushort)0); }
    }

    static void Ply(Mesh m, string dst)
    {
        using var w = new BinaryWriter(File.Create(dst));
        w.Write(Encoding.ASCII.GetBytes($"ply\nformat binary_little_endian 1.0\nelement vertex {m.V.Count}\nproperty float x\nproperty float y\nproperty float z\nelement face {m.F.Count}\nproperty list uchar int vertex_indices\nend_header\n"));
        foreach (var v in m.V) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
        foreach (var f in m.F) { w.Write((byte)3); w.Write(f.A); w.Write(f.B); w.Write(f.C); }
    }

    static void ThreeMf(Mesh m, string dst)
    {
        using var z = ZipFile.Open(dst, ZipArchiveMode.Create);
        void Put(string n, Action<StreamWriter> a) { using var w = new StreamWriter(z.CreateEntry(n).Open(), new UTF8Encoding(false)); a(w); }
        Put("[Content_Types].xml", w => w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"model\" ContentType=\"application/vnd.ms-package.3dmanufacturing-3dmodel+xml\"/></Types>"));
        Put("_rels/.rels", w => w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Target=\"/3D/3dmodel.model\" Id=\"rel0\" Type=\"http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel\"/></Relationships>"));
        Put("3D/3dmodel.model", w =>
        {
            w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\"?><model unit=\"millimeter\" xml:lang=\"en-US\" xmlns=\"http://schemas.microsoft.com/3dmanufacturing/core/2015/02\"><resources><object id=\"1\" type=\"model\"><mesh><vertices>");
            foreach (var v in m.V) w.Write(string.Create(Inv, $"<vertex x=\"{v.X}\" y=\"{v.Y}\" z=\"{v.Z}\"/>"));
            w.Write("</vertices><triangles>");
            foreach (var f in m.F) w.Write($"<triangle v1=\"{f.A}\" v2=\"{f.B}\" v3=\"{f.C}\"/>");
            w.Write("</triangles></mesh></object></resources><build><item objectid=\"1\"/></build></model>");
        });
    }

    static void Glb(Mesh m, string dst)
    {
        int vb = m.V.Count * 12, ib = m.F.Count * 12;
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (var v in m.V) { var g = new Vector3(v.X, v.Z, -v.Y); lo = Vector3.Min(lo, g); hi = Vector3.Max(hi, g); }
        var j = Encoding.UTF8.GetBytes(string.Create(Inv, $"{{\"asset\":{{\"version\":\"2.0\",\"generator\":\"Convertino\"}},\"scene\":0,\"scenes\":[{{\"nodes\":[0]}}],\"nodes\":[{{\"mesh\":0}}],\"materials\":[{{\"doubleSided\":true,\"pbrMetallicRoughness\":{{\"baseColorFactor\":[0.75,0.77,0.82,1],\"metallicFactor\":0.1,\"roughnessFactor\":0.7}}}}],\"meshes\":[{{\"primitives\":[{{\"attributes\":{{\"POSITION\":0}},\"indices\":1,\"material\":0}}]}}],\"buffers\":[{{\"byteLength\":{vb + ib}}}],\"bufferViews\":[{{\"buffer\":0,\"byteLength\":{vb},\"target\":34962}},{{\"buffer\":0,\"byteOffset\":{vb},\"byteLength\":{ib},\"target\":34963}}],\"accessors\":[{{\"bufferView\":0,\"componentType\":5126,\"count\":{m.V.Count},\"type\":\"VEC3\",\"min\":[{lo.X},{lo.Y},{lo.Z}],\"max\":[{hi.X},{hi.Y},{hi.Z}]}},{{\"bufferView\":1,\"componentType\":5125,\"count\":{m.F.Count * 3},\"type\":\"SCALAR\"}}]}}"));
        int pad = (4 - j.Length % 4) % 4;
        using var w = new BinaryWriter(File.Create(dst));
        w.Write(0x46546C67u); w.Write(2u); w.Write((uint)(28 + j.Length + pad + vb + ib));
        w.Write((uint)(j.Length + pad)); w.Write(0x4E4F534Au); w.Write(j); for (int i = 0; i < pad; i++) w.Write((byte)' ');
        w.Write((uint)(vb + ib)); w.Write(0x004E4942u);
        foreach (var v in m.V) { w.Write(v.X); w.Write(v.Z); w.Write(-v.Y); }
        foreach (var f in m.F) { w.Write(f.A); w.Write(f.B); w.Write(f.C); }
    }

    /// <summary>A three-quarter view, flat-shaded, drawn at twice the size and scaled down.</summary>
    static void Render(Mesh m, string dst)
    {
        const int size = 1200, S = size * 2;
        var view = Matrix4x4.CreateRotationZ(-MathF.PI * .28f) * Matrix4x4.CreateRotationX(-MathF.PI * .36f);
        var p = m.V.Select(v => Vector3.Transform(v, view)).ToArray();
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (var v in p) { lo = Vector3.Min(lo, v); hi = Vector3.Max(hi, v); }
        float k = S * .86f / Math.Max(Math.Max(hi.X - lo.X, hi.Y - lo.Y), 1e-9f);
        var mid = (lo + hi) / 2;
        for (int i = 0; i < p.Length; i++) p[i] = new((p[i].X - mid.X) * k + S / 2f, S / 2f - (p[i].Y - mid.Y) * k, p[i].Z * k);
        var depth = new float[S * S];
        Array.Fill(depth, float.MinValue);
        var px = new byte[S * S * 4];
        var light = Vector3.Normalize(new(-.35f, -.55f, .75f));
        foreach (var f in m.F)
        {
            Vector3 a = p[f.A], b = p[f.B], c = p[f.C], n = Vector3.Cross(b - a, c - a);
            if (n.LengthSquared() == 0) continue;
            n = Vector3.Normalize(n);
            if (n.Z < 0) n = -n;
            float l = .28f + .72f * Math.Max(0, Vector3.Dot(n, light));
            byte R = (byte)(168 * l + 30), G = (byte)(150 * l + 30), B = (byte)(222 * l + 28);
            float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            if (Math.Abs(area) < 1e-6f) continue;
            int x0 = Math.Max(0, (int)Math.Min(a.X, Math.Min(b.X, c.X))), x1 = Math.Min(S - 1, (int)Math.Max(a.X, Math.Max(b.X, c.X)) + 1), y0 = Math.Max(0, (int)Math.Min(a.Y, Math.Min(b.Y, c.Y))), y1 = Math.Min(S - 1, (int)Math.Max(a.Y, Math.Max(b.Y, c.Y)) + 1);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float w0 = ((b.X - x) * (c.Y - y) - (b.Y - y) * (c.X - x)) / area, w1 = ((c.X - x) * (a.Y - y) - (c.Y - y) * (a.X - x)) / area, w2 = 1 - w0 - w1;
                    if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                    float z = w0 * a.Z + w1 * b.Z + w2 * c.Z;
                    int o = y * S + x;
                    if (z <= depth[o]) continue;
                    depth[o] = z;
                    px[o * 4] = B; px[o * 4 + 1] = G; px[o * 4 + 2] = R; px[o * 4 + 3] = 255;
                }
        }
        using var img = Images.FromBgra(px, S, S);
        img.Resize(size, size);
        img.Write(dst, MagickFormat.Png);
    }
}
