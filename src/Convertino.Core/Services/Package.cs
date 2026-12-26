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

    /// <summary>What a .desktop file should start for this copy: an AppImage's program runs from a mount that is gone after it, a package's is behind /usr/bin.</summary>
    public static string Launcher => AppImageFile ?? (Current == Form.Deb ? "/usr/bin/convertino" : Environment.ProcessPath) ?? "convertino";

    /// <summary>
    /// Several copies can live side by side (a .deb, an AppImage, install.sh's) and want .desktop files of the same name. One may be
    /// written or removed when there is none, when it starts this copy, or when what it starts is gone.
    /// </summary>
    public static bool MayReplace(string entry)
    {
        string[] lines;
        try { lines = File.ReadAllLines(entry); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new FileInfo(entry).LinkTarget == null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        string? Value(string key) => lines.FirstOrDefault(l => l.StartsWith(key + "=", StringComparison.Ordinal))?[(key.Length + 1)..].Trim();
        var exec = Value("Exec") ?? "";
        var starts = Value("TryExec") is { Length: > 0 } t ? t : exec.StartsWith('"') ? exec[1..].Split('"')[0] : exec.Split(' ')[0];
        if (starts.Length == 0) return false; // not one of ours: they all say what they start
        var target = starts.Contains('/') ? starts : Paths.Which(starts);
        return target == null || !File.Exists(target) || Real(target) == Real(Launcher);
    }

    static string Real(string path)
    {
        try { return new FileInfo(path).ResolveLinkTarget(true)?.FullName ?? Path.GetFullPath(path); }
        catch (IOException) { return path; }
    }

    /// <summary>How this copy gets a new version, for the update card; null when it can replace itself or simply was unpacked somewhere.</summary>
    public static string? HowToUpdate => Current switch
    {
        Form.Deb => L.T("This copy is a .deb package: download the new one and install it over this one"),
        Form.AppImage => L.T("This copy is an AppImage: download the new file and put it in place of this one"),
        Form.Flatpak => FromStore ? L.T("This copy is a Flatpak: “flatpak update” or your app store brings the new version")
            : L.T("This copy is a Flatpak from a file: download the new .flatpak and open it, or run “flatpak install” with it"),
        Form.System => L.T("Your package manager installed this copy and updates it"),
        _ => null,
    };

    /// <summary>
    /// Installed from our file, a Flatpak has no address to update from, and "flatpak update" finds nothing to do. From in here that
    /// can't be seen, so a build for a store has to say so: a file named "package" with "store" in it (see the manifest).
    /// </summary>
    static bool FromStore
    {
        get
        {
            try { return File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "package")).Trim() == "store"; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>What a Flatpak goes without, as it can't use the programs of the computer; null for every other copy.</summary>
    public static string? Lacks => Flatpak ? L.T("The Flatpak can't use programs of your computer, so it can't make PDFs smaller (Ghostscript) or keep the exact layout of office files and web pages (LibreOffice, a browser). The .deb and the AppImage can.") : null;

    /// <summary>
    /// "Open with" hands a Flatpak a file from a folder it can't see through a private door (/run/user/…/doc/…), where no result could
    /// be put beside it. The desktop tells which file it really is.
    /// </summary>
    public static string RealPath(string path)
    {
        if (!Flatpak || !Behind(path)) return path;
        try
        {
            var b = new byte[4096];
            var n = (int)getxattr(path, "user.document-portal.host-path", b, b.Length);
            return n > 1 && System.Text.Encoding.UTF8.GetString(b, 0, n).TrimEnd('\0') is ['/', ..] real ? real : path;
        }
        catch (EntryPointNotFoundException) { return path; }
    }

    /// <summary>For the user's own terminal: lets the Flatpak into the folders of these files. Quoted for the shell, whatever is in their names.</summary>
    public static string LetIn(IEnumerable<string> files) => "flatpak override --user "
        + string.Concat(files.Select(f => Path.GetDirectoryName(f) ?? f).Distinct().Select(d => $"--filesystem='{d.Replace("'", "'\\''").Replace(":", "\\:")}' ")) + AppId;

    /// <summary>
    /// The files a Flatpak was given but can't use: they aren't there for it, or only behind the private door, where a result
    /// can't be put beside them (it would stay under a hidden name while the job says all is well).
    /// </summary>
    public static List<string> Hidden(IEnumerable<string> files) => !Flatpak ? [] :
        [.. files.Where(f => f.StartsWith('/') && (!File.Exists(f) && !Directory.Exists(f) || Behind(f)))];

    /// <summary>Handed in through the desktop's private door, with no word on where the file really is.</summary>
    public static bool Behind(string path) => path.StartsWith("/run/user/", StringComparison.Ordinal) && path.Split('/') is [_, _, _, _, "doc", ..] || path.StartsWith("/run/flatpak/doc/", StringComparison.Ordinal);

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
