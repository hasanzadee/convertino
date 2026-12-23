using System.Diagnostics;
using ImageMagick;

namespace Convertino.Services;

/// <summary>
/// ×2 and ×4 enlargement: Real-ESRGAN's small general model (realesr-general-x4v3, BSD-3) tile by tile, or a plain
/// resize where it can't run or isn't wanted. The model always makes ×4; ×2 is that, halved.
/// </summary>
public static class Upscale
{
    static readonly OnnxModel Net = new("upscale");
    /// <summary>The biggest result, in pixels: about 400 MB in memory while it's being made.</summary>
    const long MaxOut = 100_000_000;
    const int Tile = 256, Margin = 32, Core = Tile - 2 * Margin;

    public static List<PetalAction> Petals() =>
    [
        Catalog.Tool("upscale2", "Upscale ×2", "upscale", "Enlarge 2 times", j => Run(j, 2)),
        Catalog.Tool("upscale4", "Upscale ×4", "upscale", "Enlarge 4 times", j => Run(j, 4)),
    ];

    /// <summary>Use the model? Installed: yes. Else ask; "No" is offered the plain resize; nobody to ask (command line): plain.</summary>
    static async Task<bool> Ai(Job job)
    {
        if (Net.Installed) return true;
        if (!Models.Offered("upscale") || job.Ask == null) return false;
        try { await Models.Require(job, "upscale"); return true; }
        catch (OperationCanceledException) when (!job.Token.IsCancellationRequested)
        {
            if (await job.Ask(L.T("Enlarge without AI?"), L.T("A plain resize: smooth, but it adds no detail."), L.T("Enlarge"), L.T("Cancel"), null)) return false;
            throw;
        }
    }

    static async Task Run(Job job, int k)
    {
        bool ai = await Ai(job);
        var sw = Stopwatch.StartNew();
        int n = job.Inputs.Count, tooBig = 0;
        string dims = "", why = "";
        bool several = false;
        using var lease = ai ? await Net.Enter(job.Token) : null;
        for (int i = 0; i < n; i++)
        {
            job.Token.ThrowIfCancellationRequested();
            job.Report(i, n);
            var src = job.Inputs[i];
            int at = i;
            await Task.Run(() =>
            {
                using var img = Images.Load(src);
                long w = img.Width * k, h = img.Height * k;
                if (w * h > MaxOut)
                {
                    tooBig++;
                    why = L.En("The result would be {0} × {1} px: more than {2} megapixels is too big", w, h, MaxOut / 1_000_000);
                    return;
                }
                dims = $"{img.Width}×{img.Height} → {w}×{h}";
                var p = Pixels.Of(img);
                var big = ai ? Enlarge(p, k, job.Token, f => job.Report(at, n, f * 0.95)) : Plain(p, k);
                job.Token.ThrowIfCancellationRequested();
                job.Outputs.Add(big.Save(src, $"(x{k})"));
                several |= Images.Several(src);
            }, job.Token);
        }
        if (job.Outputs.Count == 0) throw new InvalidOperationException(why);
        job.Summary = (n == 1 ? dims : L.N(job.Outputs.Count, "{0} image", "{0} images"))
            + " · " + (ai ? $"{Net.Device} · " + L.T("{0:0.0} s", sw.Elapsed.TotalSeconds) : L.T("plain resize, no AI"))
            + (several ? " · " + L.T("only one page or frame is kept") : "")
            + (tooBig > 0 ? " · " + L.N(tooBig, "{0} too big, skipped", "{0} too big, skipped") : "");
    }

    static Pixels Plain(Pixels p, int k)
    {
        if (p.HasAlpha) Pixels.Bleed(p.Rgba, p.W, p.H);
        using var c = p.With(p.Rgba, p.W, p.H).ToImage();
        c.FilterType = FilterType.Lanczos;
        c.Resize(new MagickGeometry((uint)(p.W * k), (uint)(p.H * k)) { IgnoreAspectRatio = true });
        return p.With(c.ToByteArray(MagickFormat.Rgba), p.W * k, p.H * k);
    }

    /// <summary>
    /// Fixed-size tiles (a GPU compiles the graph once). Each sees 32 px around the part it's used for, about as far as the
    /// network looks, so neighbours agree where they meet; past the picture's edge the border pixels repeat.
    /// </summary>
    internal static Pixels Enlarge(Pixels p, int k, CancellationToken ct, Action<double> report)
    {
        int w = p.W, h = p.H, ow = w * k, oh = h * k;
        var src = p.Rgba;
        if (p.HasAlpha) Pixels.Bleed(src, w, h);
        var dst = new byte[ow * oh * 4];
        int nx = (w + Core - 1) / Core, ny = (h + Core - 1) / Core, done = 0;
        const int n = Tile * Tile, bt = Tile * 4, bn = bt * bt;
        var data = new float[3 * n];
        for (int ty = 0; ty < ny; ty++)
            for (int tx = 0; tx < nx; tx++)
            {
                ct.ThrowIfCancellationRequested();
                int x0 = tx * Core, y0 = ty * Core;
                for (int y = 0; y < Tile; y++)
                {
                    int sy = Math.Clamp(y0 - Margin + y, 0, h - 1) * w;
                    for (int x = 0; x < Tile; x++)
                    {
                        int s = (sy + Math.Clamp(x0 - Margin + x, 0, w - 1)) * 4, d = y * Tile + x;
                        data[d] = src[s] / 255f;
                        data[n + d] = src[s + 1] / 255f;
                        data[2 * n + d] = src[s + 2] / 255f;
                    }
                }
                var r = Net.Run(ct, ("input", data, [1, 3, Tile, Tile]))["output"];
                int cw = Math.Min(Core, w - x0) * k, ch = Math.Min(Core, h - y0) * k, step = 4 / k;
                Parallel.For(0, ch, y =>
                {
                    int o = ((y0 * k + y) * ow + x0 * k) * 4;
                    for (int x = 0; x < cw; x++, o += 4)
                    {
                        int at = (Margin * 4 + y * step) * bt + Margin * 4 + x * step;
                        for (int c = 0; c < 3; c++)
                        {
                            float v = r[c * bn + at];
                            if (step == 2) v = (v + r[c * bn + at + 1] + r[c * bn + at + bt] + r[c * bn + at + bt + 1]) / 4;
                            dst[o + c] = (byte)Math.Clamp(v * 255 + 0.5f, 0, 255);
                        }
                        dst[o + 3] = 255;
                    }
                });
                report(++done / (double)(nx * ny));
            }
        if (p.HasAlpha)
        {
            // the model knows no transparency: that is enlarged on its own
            using var a = new MagickImage(src, new MagickReadSettings { Width = (uint)w, Height = (uint)h, Format = MagickFormat.Rgba });
            a.FilterType = FilterType.Mitchell;
            a.Resize(new MagickGeometry((uint)ow, (uint)oh) { IgnoreAspectRatio = true });
            var ap = a.ToByteArray(MagickFormat.Rgba);
            for (int i = 3; i < dst.Length; i += 4) dst[i] = ap[i];
        }
        return p.With(dst, ow, oh);
    }
}
