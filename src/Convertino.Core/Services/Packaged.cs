using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Convertino.Services;

/// <summary>
/// Is this the copy from the Microsoft Store (packaging/windows/STORE.md)? Windows then keeps its program folder read-only,
/// gives it a registry and an AppData of its own that no other program sees, updates it, and starts it at sign-in itself.
/// Whatever the normal copy does in those places is asked here first.
/// </summary>
public static class Packaged
{
    static readonly string? Family = Find();
    // tests see what the Store copy shows; only with a settings folder of their own
    static readonly bool Pretend = Environment.GetEnvironmentVariable("CONVERTINO_PRETEND_PACKAGED") == "1" && Environment.GetEnvironmentVariable("CONVERTINO_APPDATA") is { Length: > 0 };

    public static bool Is => Family != null || Pretend;
    /// <summary>Is there a package to ask Windows about, not only a pretended one?</summary>
    public static bool Real => Family != null;

    /// <summary>
    /// Settings of the Store copy: a real folder, which goes when the app is uninstalled. Not %APPDATA%\Convertino, where a
    /// packaged app changes a normal copy's files if they're there and gets private ones if they aren't, so nobody could say which.
    /// The first time, the settings of a normal copy are copied over; those stay as they are.
    /// </summary>
    internal static string? Settings
    {
        get
        {
            if (Family == null) return null;
            var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", Family, "LocalState", "Convertino");
            if (!File.Exists(Path.Combine(home, "settings.json"))) FirstStart(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Convertino"), home);
            return home;
        }
    }

    /// <summary>
    /// Take the normal copy's settings over; with none, begin with "Start with Windows" off, which the Store wants to be the
    /// user's own choice. Written down at once, because the first start may be a command in a terminal and not the app.
    /// </summary>
    public static bool FirstStart(string from, string to)
    {
        if (Import(from, to)) return true;
        try
        {
            Directory.CreateDirectory(to);
            File.WriteAllText(Path.Combine(to, "settings.json"), "{\"LaunchAtStartup\":false}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // no log yet either; defaults then
        return false;
    }

    /// <summary>A normal copy, whose own "Start with Windows" and right-click menu this one can't reach.</summary>
    public static bool NormalCopyThere =>
        File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Convertino", "Convertino.exe"));

    /// <summary>
    /// Copy the settings over, all or nothing: what's half there would be taken for the user's. Not the AI models (large, and
    /// downloaded again when wanted), the log, or what can be undone, which only the copy that did it may undo.
    /// </summary>
    static bool Import(string from, string to)
    {
        var half = to + ".new";
        try
        {
            if (!File.Exists(Path.Combine(from, "settings.json"))) return false;
            if (Directory.Exists(half)) Directory.Delete(half, true);
            Directory.CreateDirectory(half);
            foreach (var f in new DirectoryInfo(from).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                var rel = Path.GetRelativePath(from, f.FullName);
                var top = rel.Split(Path.DirectorySeparatorChar)[0];
                if (top == "models" || rel.StartsWith(@"plugins\.") || top.StartsWith("rename") || top.StartsWith("convertino.log") || top.EndsWith(".tmp")) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(half, rel))!);
                f.CopyTo(Path.Combine(half, rel));
            }
            Directory.Move(half, to);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the log lives in the folder this is about: no line there, but defaults instead of no start
            try { if (Directory.Exists(half)) Directory.Delete(half, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    /// <summary>The package's family name when this very program is in it; one merely started by a packaged app may inherit that app's identity.</summary>
    static string? Find()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return null;
        try
        {
            if (Ask(GetCurrentPackagePath) is not { } folder || Ask(GetCurrentPackageFamilyName) is not { } family) return null;
            var mine = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
            folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            return mine.Equals(folder, StringComparison.OrdinalIgnoreCase) || mine.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? family : null;
        }
        catch (EntryPointNotFoundException) { return null; }
    }

    delegate int Question(ref int length, StringBuilder? text);

    static string? Ask(Question q)
    {
        int n = 0;
        if (q(ref n, null) != 122 || n is < 2 or > 4096) return null; // ERROR_INSUFFICIENT_BUFFER = there's an answer; else no package
        var s = new StringBuilder(n);
        return q(ref n, s) == 0 ? s.ToString() : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetCurrentPackagePath(ref int length, StringBuilder? path);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetCurrentPackageFamilyName(ref int length, StringBuilder? name);
}
