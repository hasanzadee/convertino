using ImageMagick;

namespace Convertino.Services;

/// <summary>A picture as plain 8-bit RGBA, with nothing but its colour profile and resolution taken along (no EXIF, no thumbnail).</summary>
public sealed class Pixels
{
    public required byte[] Rgba { get; init; }
    public required int W { get; init; }
    public required int H { get; init; }
    public IColorProfile? Icc { get; init; }
    public Density? Density { get; init; }
    public bool HasAlpha { get; init; }

    public static Pixels Of(MagickImage img)
    {
        using var c = (MagickImage)img.Clone();
        var icc = c.GetColorProfile();
        if (c.ColorSpace == ColorSpace.CMYK && icc != null) { c.TransformColorSpace(ColorProfiles.SRGB); icc = null; }
        else if (icc != null && icc.ColorSpace != ColorSpace.sRGB) icc = null; // a grey profile doesn't fit RGB pixels
        if (c.ColorSpace != ColorSpace.sRGB) c.ColorSpace = ColorSpace.sRGB;
        c.Depth = 8;
        return new()
        {
            W = (int)c.Width, H = (int)c.Height, Icc = icc, Density = c.Density,
            HasAlpha = c.HasAlpha && !c.IsOpaque, Rgba = c.ToByteArray(MagickFormat.Rgba),
        };
    }

    public Pixels With(byte[] rgba, int w, int h) => new() { Rgba = rgba, W = w, H = h, Icc = Icc, Density = Density, HasAlpha = HasAlpha };

    public MagickImage ToImage()
    {
        var img = new MagickImage(Rgba, new MagickReadSettings { Width = (uint)W, Height = (uint)H, Format = MagickFormat.Rgba });
        if (!HasAlpha) img.Alpha(AlphaAction.Off);
        if (Density != null) img.Density = Density;
        if (Icc != null) img.SetProfile(Icc);
        return img;
    }

    /// <summary>Write beside the source in its own format (PNG for what Convertino can't write, and for GIF: 256 colours would spoil it).</summary>
    public string Save(string src, string suffix, string? ext = null)
    {
        ext ??= EditOps.OutputExt(src);
        if (ext == "gif" || ext == "webp" && Math.Max(W, H) > 16383 || ext is "jpg" or "jpeg" && Math.Max(W, H) > 65500) ext = "png"; // more than those can hold
        var dst = Paths.Beside(src, ext, suffix);
        using var img = ToImage();
        try { EditOps.Write(img, dst, ext); }
        catch { Media.TryDelete(dst); throw; }
        return dst;
    }

    /// <summary>
    /// Give invisible pixels the colour of what's next to them, so resizing and models don't drag a stray black or white in from under
    /// the transparency. Push-pull: average the known pixels down a pyramid, then fill the holes from the coarser level.
    /// </summary>
    public static void Bleed(byte[] rgba, int w, int h)
    {
        var levels = new List<(float[] V, int W, int H)>();
        var v = new float[w * h * 4];
        Parallel.For(0, h, y =>
        {
            for (int i = y * w * 4, e = i + w * 4; i < e; i += 4)
            {
                float a = rgba[i + 3] / 255f;
                v[i] = rgba[i] * a; v[i + 1] = rgba[i + 1] * a; v[i + 2] = rgba[i + 2] * a; v[i + 3] = a;
            }
        });
        levels.Add((v, w, h));
        while (levels[^1] is var (p, pw, ph) && (pw > 1 || ph > 1))
        {
            int nw = (pw + 1) / 2, nh = (ph + 1) / 2;
            var q = new float[nw * nh * 4];
            for (int y = 0; y < ph; y++)
                for (int x = 0; x < pw; x++)
                    for (int c = 0; c < 4; c++) q[(y / 2 * nw + x / 2) * 4 + c] += p[(y * pw + x) * 4 + c];
            for (int i = 0; i < q.Length; i += 4)
                if (q[i + 3] > 1) { float k = 1 / q[i + 3]; q[i] *= k; q[i + 1] *= k; q[i + 2] *= k; q[i + 3] = 1; }
            levels.Add((q, nw, nh));
        }
        for (int l = levels.Count - 2; l >= 0; l--)
        {
            var (p2, w2, h2) = levels[l];
            var (c2, cw, _) = levels[l + 1];
            for (int y = 0; y < h2; y++)
                for (int x = 0; x < w2; x++)
                {
                    int i = (y * w2 + x) * 4, j = (y / 2 * cw + x / 2) * 4;
                    float need = 1 - p2[i + 3];
                    if (need <= 0 || c2[j + 3] <= 0) continue;
                    for (int c = 0; c < 3; c++) p2[i + c] += c2[j + c] / c2[j + 3] * need;
                    p2[i + 3] = 1;
                }
        }
        for (int i = 0; i < rgba.Length; i += 4)
            if (rgba[i + 3] == 0)
                for (int c = 0; c < 3; c++) rgba[i + c] = (byte)Math.Clamp(v[i + c] + 0.5f, 0, 255);
    }
}
