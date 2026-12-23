namespace Convertino.Services;

/// <summary>Dragging a frame whose proportions are fixed (ID photo): it never leaves the picture and never changes shape.</summary>
public static class FixedCrop
{
    public enum Part { None, Move, TopLeft, TopRight, BottomRight, BottomLeft }

    /// <summary>What a point is over; <paramref name="near"/> is how close to a corner counts.</summary>
    public static Part Hit(RectD c, double x, double y, double near)
    {
        bool l = Math.Abs(x - c.X) < near, r = Math.Abs(x - c.X - c.Width) < near, t = Math.Abs(y - c.Y) < near, b = Math.Abs(y - c.Y - c.Height) < near;
        if (l && t) return Part.TopLeft;
        if (r && t) return Part.TopRight;
        if (r && b) return Part.BottomRight;
        if (l && b) return Part.BottomLeft;
        return x > c.X && x < c.X + c.Width && y > c.Y && y < c.Y + c.Height ? Part.Move : Part.None;
    }

    /// <summary>The frame after dragging a part of <paramref name="s"/> by dx, dy inside a w×h picture.</summary>
    public static RectD Drag(RectD s, Part part, double dx, double dy, double w, double h)
    {
        if (part == Part.None) return s;
        if (part == Part.Move) return new(Math.Clamp(s.X + dx, 0, Math.Max(0, w - s.Width)), Math.Clamp(s.Y + dy, 0, Math.Max(0, h - s.Height)), s.Width, s.Height);
        bool left = part is Part.TopLeft or Part.BottomLeft, top = part is Part.TopLeft or Part.TopRight;
        // the opposite corner stays
        double ax = left ? s.X + s.Width : s.X, ay = top ? s.Y + s.Height : s.Y, ratio = s.Width / s.Height;
        double want = Math.Max(s.Width + (left ? -dx : dx), (s.Height + (top ? -dy : dy)) * ratio);
        double most = Math.Min(left ? ax : w - ax, (top ? ay : h - ay) * ratio);
        double nw = Math.Clamp(want, Math.Min(24, most), most), nh = nw / ratio;
        return new(left ? ax - nw : ax, top ? ay - nh : ay, nw, nh);
    }

    /// <summary>Grow or shrink around the middle (mouse wheel).</summary>
    public static RectD Zoom(RectD s, double k, double w, double h)
    {
        double ratio = s.Width / s.Height, most = Math.Min(w, h * ratio), nw = Math.Clamp(s.Width * k, Math.Min(24, most), most), nh = nw / ratio;
        return new(Math.Clamp(s.X + (s.Width - nw) / 2, 0, Math.Max(0, w - nw)), Math.Clamp(s.Y + (s.Height - nh) / 2, 0, Math.Max(0, h - nh)), nw, nh);
    }
}
