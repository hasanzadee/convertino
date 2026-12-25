namespace Convertino.Services;

/// <summary>
/// How this copy got here: by our own installer (it can replace itself), or as a package somebody else looks after.
/// A .deb carries a file named "package" beside the program; an AppImage and a Flatpak are told by their environment.
/// </summary>
public static class Package
{
    public enum Form { Own, Deb, AppImage, Flatpak, System }

    static readonly Lazy<Form> _form = new(Find);
    public static Form Current => _form.Value;

    public static bool Flatpak => Current == Form.Flatpak;

    /// <summary>The .AppImage file itself: the program inside runs from a mount that is gone after it exits.</summary>
    public static string? AppImageFile => Current == Form.AppImage ? Environment.GetEnvironmentVariable("APPIMAGE") : null;

    /// <summary>The app's name for the desktop's services. GNOME turns down shortcuts for a name without dots, so it isn't just "convertino".</summary>
    public static string AppId => Flatpak && Environment.GetEnvironmentVariable("FLATPAK_ID") is { Length: > 0 } id ? id : "io.github.hasanzadee.Convertino";

    /// <summary>What to type, or to bind to a key, to call this copy.</summary>
    public static string Command => Current switch { Form.Flatpak => "flatpak run " + AppId, Form.AppImage => $"'{AppImageFile!.Replace("'", "'\\''")}'", _ => "convertino" };

    static Form Find()
    {
        if (!OperatingSystem.IsLinux()) return Form.Own;
        if (File.Exists("/.flatpak-info")) return Form.Flatpak;
        var dir = AppContext.BaseDirectory;
        // $APPIMAGE is inherited by everything an AppImage starts: it only counts when we run from inside its own mount
        if (Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } image && File.Exists(image)
            && Environment.GetEnvironmentVariable("APPDIR") is { Length: > 0 } root && dir.StartsWith(Path.TrimEndingDirectorySeparator(root) + "/", StringComparison.Ordinal)) return Form.AppImage;
        try { if (File.ReadAllText(Path.Combine(dir, "package")).Trim() == "deb") return Form.Deb; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return dir.StartsWith("/usr/", StringComparison.Ordinal) || dir.StartsWith("/opt/", StringComparison.Ordinal) || dir.StartsWith("/nix/", StringComparison.Ordinal) ? Form.System : Form.Own;
    }

    /// <summary>How this copy gets a new version, for the update card; null when it can replace itself or simply was unpacked somewhere.</summary>
    public static string? HowToUpdate => Current switch
    {
        Form.Deb => L.T("This copy is a .deb package: download the new one and install it over this one"),
        Form.AppImage => L.T("This copy is an AppImage: download the new file and put it in place of this one"),
        Form.Flatpak => L.T("This copy is a Flatpak: “flatpak update” or your app store brings the new version"),
        Form.System => L.T("Your package manager installed this copy and updates it"),
        _ => null,
    };

    /// <summary>What a Flatpak goes without, as it can't use the programs of the computer; null for every other copy.</summary>
    public static string? Lacks => Flatpak ? L.T("The Flatpak can't use programs of your computer, so it can't make PDFs smaller (Ghostscript) or keep the exact layout of office files and web pages (LibreOffice, a browser). The .deb and the AppImage can.") : null;

    /// <summary>
    /// "Open with" hands a Flatpak a file from a folder it can't see through a private door (/run/user/…/doc/…), where no result could
    /// be put beside it. The desktop tells which file it really is.
    /// </summary>
    public static string RealPath(string path)
    {
        if (!Flatpak || !path.Contains("/doc/", StringComparison.Ordinal)) return path;
        try
        {
            var b = new byte[4096];
            var n = (int)getxattr(path, "user.document-portal.host-path", b, b.Length);
            return n > 1 && System.Text.Encoding.UTF8.GetString(b, 0, n).TrimEnd('\0') is ['/', ..] real ? real : path;
        }
        catch (EntryPointNotFoundException) { return path; }
    }

    /// <summary>For the user's own terminal: lets the Flatpak into a folder. Quoted for the shell, whatever is in its name.</summary>
    public static string LetIn(string dir) => $"flatpak override --user --filesystem='{dir.Replace("'", "'\\''").Replace(":", "\\:")}' {AppId}";

    [System.Runtime.InteropServices.DllImport("libc")] static extern nint getxattr([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string path, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string name, byte[] value, nint size);
    [System.Runtime.InteropServices.DllImport("libc")] static extern IntPtr gnu_get_libc_version();

    /// <summary>whisper.cpp's build needs more than the rest of the app: a system older than glibc 2.34 (Debian 11, Ubuntu 20.04).</summary>
    public static bool OldGlibc
    {
        get
        {
            if (!OperatingSystem.IsLinux()) return false;
            try { return Version.TryParse(System.Runtime.InteropServices.Marshal.PtrToStringUTF8(gnu_get_libc_version()), out var v) && v < new Version(2, 34); }
            catch (EntryPointNotFoundException) { return false; }
        }
    }
}
