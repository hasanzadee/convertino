using ImageMagick;

namespace Convertino.Services;

/// <summary>
/// Dev: the photo windows' work without a window (convertino photo-selftest [folder]), on made-up pictures. What needs a model is
/// tested only where that model is installed. Used by tools/photo-smoke.sh.
/// </summary>
static class PhotoSelfTest
{
    public static async Task<int> Run(string dir, TextWriter o)
    {
        Directory.CreateDirectory(dir);
        int failed = 0;
        void Check(string what, bool ok, string more = "") { if (!ok) failed++; o.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}{(more == "" ? "" : ": " + more)}"); }

        // ---- a frame that keeps its shape and stays inside
        var c = new RectD(100, 100, 300, 400);
        var rnd = new Random(1);
        bool inside = true;
        for (int i = 0; i < 4000; i++)
        {
            c = i % 5 == 0 ? FixedCrop.Zoom(c, 0.8 + rnd.NextDouble() * 0.45, 1000, 800)
                : FixedCrop.Drag(c, (FixedCrop.Part)rnd.Next(1, 6), rnd.Next(-500, 500), rnd.Next(-500, 500), 1000, 800);
            inside &= c.X >= -1e-6 && c.Y >= -1e-6 && c.X + c.Width <= 1000 + 1e-6 && c.Y + c.Height <= 800 + 1e-6 && Math.Abs(c.Width / c.Height - 0.75) < 1e-6 && c.Width > 10;
        }
        Check("crop frame", inside);

        // ---- ID photo sizes
        using (var person = new MagickImage("gradient:#c0c0ff-#404040", new MagickReadSettings { Width = 1500, Height = 2000 }))
        {
            var src = Path.Combine(dir, "person.jpg");
            person.Write(src);
            var head = new HeadLine(500, 1100, 760);
            foreach (var f in IdPhoto.Formats)
            {
                var crop = IdPhoto.Propose(f, head, 1500, 2000);
                double mm = head.Height / crop.Height * f.H;
                var made = IdPhoto.Save(src, person, f, crop, null, sheet: true);
                using var one = new MagickImage(made[0]);
                using var sheet = new MagickImage(made[1]);
                bool size = one.Width == f.PxW && one.Height == f.PxH && Math.Abs(one.Density.X - 300) < 0.5
                    && Math.Min(sheet.Width, sheet.Height) == 1181 && Math.Max(sheet.Width, sheet.Height) == 1772;
                Check($"ID photo {f.Id}", size && IdPhoto.Check(f, head, crop).Ok && (!f.Ruled || mm >= f.HeadMin && mm <= f.HeadMax), $"{one.Width}×{one.Height}, head {mm:0.0} mm, {Path.GetFileName(made[1])}");
            }
        }

        // ---- a page photographed at an angle
        Scan.Pt[] truth = [new(310, 220), new(1130, 330), new(1010, 1420), new(170, 1240)];
        using (var photo = Photographed(truth))
        {
            var src = Path.Combine(dir, "page.jpg");
            photo.Quality = 90;
            photo.Write(src);
            var p = Scan.Find(photo);
            double off = p == null ? 999 : p.Corners.Zip(truth, (a, b) => Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y))).Max();
            Check("page corners", p is { Sure: true } && off < 4, $"off by {off:0.0} px");
            foreach (var look in Enum.GetValues<ScanLook>())
            {
                using var flat = new MagickImage(Scan.Save(src, photo, truth, look, pdf: false));
                using var px = flat.GetPixels();
                Check($"straightened, {look}", flat.Width > 700 && flat.Height > 900 && (look == ScanLook.Photo || px.GetPixel(20, (int)flat.Height / 2).ToColor()!.R > 245), $"{flat.Width}×{flat.Height}");
            }
            Check("straightened PDF", new FileInfo(Scan.Save(src, photo, truth, ScanLook.Clean, pdf: true)).Length > 5000);
            Check("crossed corners refused", !Scan.Valid([truth[0], truth[2], truth[1], truth[3]]));
        }

        // ---- faces: gone for good, and from the metadata too
        using (var noise = new MagickImage("plasma:fractal", new MagickReadSettings { Width = 640, Height = 480 }))
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.ImageDescription, "SECRET");
            noise.SetProfile(exif);
            var src = Path.Combine(dir, "people.jpg");
            noise.Write(src);
            using var img = Images.Load(src);
            var dst = Hide.Save(src, img, [new(new(100, 100, 120, 160), false), new(new(400, 300, 100, 30), true)]);
            var before = Pixels.Of(img);
            var after = Pixels.Of(img);
            Hide.Paint(after, [new(new(100, 100, 120, 160), false), new(new(400, 300, 100, 30), true)]);
            int Colours(int x, int y, int w, int h)
            {
                var set = new HashSet<int>();
                for (int j = y; j < y + h; j++) for (int i = x; i < x + w; i++) set.Add(BitConverter.ToInt32(after.Rgba, (j * after.W + i) * 4));
                return set.Count;
            }
            bool same = true;
            for (int y = 0; y < after.H; y++)
                for (int x = 0; x < after.W; x++)
                    if (!(x is >= 100 and < 220 && y is >= 100 and < 260 || x is >= 400 and < 500 && y is >= 300 and < 330))
                        same &= BitConverter.ToInt32(after.Rgba, (y * after.W + x) * 4) == BitConverter.ToInt32(before.Rgba, (y * after.W + x) * 4);
            Check("mosaic", Colours(100, 100, 120, 160) <= 40 && Colours(400, 300, 100, 30) == 1 && same, $"{Colours(100, 100, 120, 160)} colours in a face, {Colours(400, 300, 100, 30)} in a plate");
            using var back = new MagickImage(dst);
            Check("no metadata", back.GetExifProfile() == null && !File.ReadAllBytes(dst).AsSpan().ContainsText("SECRET"));
        }

        // ---- erase: paint, undo, and (with the model) nothing outside the brush changes
        using (var wall = new MagickImage("gradient:#d0e0f0-#806040", new MagickReadSettings { Width = 900, Height = 700 }))
        {
            var s = new EraseSession(wall);
            s.BeginStroke();
            s.Stroke(300, 300, 500, 320, 30);
            Check("paint", s is { Painted: true, Changed: false, CanUndo: true });
            s.Undo();
            Check("undo paint", s is { Painted: false, CanUndo: false });
            if (Models.Get("erase") is { Installed: true, Supported: true })
            {
                var before = Pixels.Of(wall).Rgba;
                s.BeginStroke();
                s.Stroke(300, 300, 500, 320, 30);
                await s.Fill(default);
                using var got = new MagickImage(s.Save(Path.Combine(dir, "wall.png")));
                var after = Pixels.Of(got).Rgba;
                int outside = 0, changed = 0;
                for (int y = 0; y < 700; y++)
                    for (int x = 0; x < 900; x++)
                    {
                        if (BitConverter.ToInt32(before, (y * 900 + x) * 4) == BitConverter.ToInt32(after, (y * 900 + x) * 4)) continue;
                        changed++;
                        double t = Math.Clamp(((x + .5 - 300) * 200 + (y + .5 - 300) * 20) / (200 * 200 + 20 * 20), 0, 1);
                        if (Math.Sqrt(Math.Pow(x + .5 - 300 - 200 * t, 2) + Math.Pow(y + .5 - 300 - 20 * t, 2)) > 30.01) outside++;
                    }
                Check("erase", outside == 0 && s.Changed, $"{changed} px changed, {outside} outside the brush");
                s.Undo();
                Check("undo erase", s is { Painted: true, Changed: false });
            }
            else o.WriteLine("skip erase (model not installed)");
        }
        o.WriteLine(failed == 0 ? "all good" : $"{failed} failed");
        return failed == 0 ? 0 : 1;
    }

    static bool ContainsText(this Span<byte> b, string s) => b.IndexOf(System.Text.Encoding.ASCII.GetBytes(s)) >= 0;

    /// <summary>A white page with lines of "text" on a brown table, with these corners.</summary>
    static MagickImage Photographed(Scan.Pt[] q)
    {
        const int w = 1300, h = 1600, pw = 840, ph = 1188;
        // page → photo is what Straighten undoes, so the photo is drawn by inverting it: solve the 8 unknowns
        double[,] m = new double[8, 9];
        (double X, double Y)[] corner = [(0, 0), (pw, 0), (pw, ph), (0, ph)];
        for (int i = 0; i < 4; i++)
        {
            var ((u, v), (x, y)) = (corner[i], (q[i].X, q[i].Y));
            double[] a = [x, y, 1, 0, 0, 0, -u * x, -u * y, u], b = [0, 0, 0, x, y, 1, -v * x, -v * y, v];
            for (int k = 0; k < 9; k++) { m[i * 2, k] = a[k]; m[i * 2 + 1, k] = b[k]; }
        }
        for (int i = 0; i < 8; i++)
        {
            int p = i;
            for (int r = i + 1; r < 8; r++) if (Math.Abs(m[r, i]) > Math.Abs(m[p, i])) p = r;
            for (int k = 0; k < 9; k++) (m[i, k], m[p, k]) = (m[p, k], m[i, k]);
            for (int r = 0; r < 8; r++)
            {
                if (r == i) continue;
                double f = m[r, i] / m[i, i];
                for (int k = i; k < 9; k++) m[r, k] -= f * m[i, k];
            }
        }
        var t = new double[8];
        for (int i = 0; i < 8; i++) t[i] = m[i, 8] / m[i, i];
        var rnd = new Random(5);
        var px = new byte[w * h * 3];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double z = t[6] * x + t[7] * y + 1, u = (t[0] * x + t[1] * y + t[2]) / z, v = (t[3] * x + t[4] * y + t[5]) / z;
                bool page = u >= 0 && v >= 0 && u < pw && v < ph;
                bool ink = page && u is > 80 and < 740 && v is > 90 and < 1080 && (int)v % 34 < 12 && (int)(u / 9) % 5 != 0 && (int)u % 9 < 6;
                double light = 0.75 + 0.25 * x / w, n = rnd.NextDouble() * 8 - 4;
                var (r, g, b) = ink ? (40, 40, 50) : page ? (245, 244, 240) : (120, 84, 56);
                int o = (y * w + x) * 3;
                px[o] = (byte)(r * light + n + 4); px[o + 1] = (byte)(g * light + n + 4); px[o + 2] = (byte)(b * light + n + 4);
            }
        return new MagickImage(px, new MagickReadSettings { Width = w, Height = h, Format = MagickFormat.Rgb, Depth = 8 });
    }
}
