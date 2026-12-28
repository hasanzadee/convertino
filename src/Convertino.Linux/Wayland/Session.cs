using System.Runtime.InteropServices;
using Convertino.Native;

namespace Convertino.Wayland;

/// <summary>
/// The kind of desktop session. On Wayland Convertino's windows are XWayland windows: only those may be put at a chosen
/// place, and every compositor hands them the drags of native Wayland apps. What differs is which X11 windows a compositor
/// drops into and gives the keyboard to, so the few places that care ask here.
/// </summary>
public static class Session
{
    public enum Desktop { Other, Gnome, Kde, Wlroots }

    /// <summary>Our X server is XWayland: the pointer, the keys and the screen are only ours while one of our own windows has them.</summary>
    public static bool Wayland { get; private set; }
    public static Desktop Kind { get; } = Find();

    static Desktop Find()
    {
        var d = ":" + (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").ToUpperInvariant() + ":";
        if (d.Contains(":KDE:")) return Desktop.Kde;
        if (d.Contains("GNOME") || d.Contains(":UNITY:")) return Desktop.Gnome;
        return Environment.GetEnvironmentVariable("SWAYSOCK") != null || Environment.GetEnvironmentVariable("HYPRLAND_INSTANCE_SIGNATURE") != null
            || new[] { "SWAY", "HYPRLAND", "WAYFIRE", "RIVER", "LABWC", "WLROOTS" }.Any(d.Contains) ? Desktop.Wlroots : Desktop.Other;
    }

    /// <summary>XWayland says so itself (an extension, since 21.1); older ones are told by the session.</summary>
    public static void Detect(IntPtr display) => Wayland = display != IntPtr.Zero && X11.XQueryExtension(display, "XWAYLAND", out _, out _, out _)
        || Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") == "wayland" && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    /// <summary>
    /// Whether the flower may keep out of the window manager's hands. KWin passes over such windows when it looks for a drop
    /// target (InputRedirection: pickDragTarget skips everything that isn't a client), and Mutter never gives them the keyboard.
    /// </summary>
    public static bool Unmanaged(bool drag) => !Wayland || Kind switch { Desktop.Kde => false, Desktop.Gnome => drag, _ => true };
}
