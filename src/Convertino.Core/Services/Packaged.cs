using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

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
            // a later try waits until no Convertino is running: the app would write its settings over what comes in
            if (!File.Exists(Path.Combine(home, "settings.json")) || State(home) is Later or LaterSaid && !Running())
                FirstStart(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Convertino"), home);
            return home;
        }
    }

    // how taking the settings over went, in a file beside them: there was nothing to take (no file), done, or not yet
    const string StateFile = "other-copy.txt", Done = "taken over", Later = "try again", LaterSaid = "try again, said";

    static string? State(string home)
    {
        try { return SharedFile.Read(Path.Combine(home, StateFile))?.Trim(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    static bool Running()
    {
        if (!OperatingSystem.IsWindows() || !Mutex.TryOpenExisting(@"Local\Convertino.Singleton", out var m)) return false;
        m.Dispose();
        return true;
    }

    /// <summary>
    /// Take the normal copy's settings over, now or, when a file is in use, at a later start; with none, begin with "Start with Windows" off, which the Store wants to be the
    /// user's own choice. Written down at once, because the first start may be a command in a terminal and not the app.
    /// </summary>
    public static bool FirstStart(string from, string to)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            using var only = SharedFile.Lock(to + ".lock", TimeSpan.FromSeconds(15)); // the app and a command in a terminal may both be the first
            var settings = Path.Combine(to, "settings.json");
            var state = State(to);
            if (only == null || File.Exists(settings) && state is not (Later or LaterSaid)) return state == Done;
            var taken = Import(from, to);
            Directory.CreateDirectory(to);
            // the note before the defaults: with settings.json there and no note, nobody would try again
            if (taken == null) File.Delete(Path.Combine(to, StateFile));
            else if (taken == true || state == null) SharedFile.Write(Path.Combine(to, StateFile), taken == true ? Done : Later);
            if (!File.Exists(settings)) SharedFile.Write(settings, "{\"LaunchAtStartup\":false}");
            return taken == true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; } // no log yet either; defaults then
    }

    /// <summary>What to say about the normal copy, or null when that was said. <paramref name="said"/>: the user has seen the last word on it.</summary>
    public static string? AboutOtherCopy(string home, bool said) => State(home) switch
    {
        LaterSaid => null,
        Later => L.T("Its settings couldn't be copied yet, so this one starts with its own and tries again next time. Only one of the two can run at a time."),
        _ when said => null,
        Done => L.T("This one took over your settings. Uninstall the other one: only one can run at a time."),
        _ => L.T("Uninstall one of them: only one can run at a time."),
    };

    /// <summary>It was said; true when that was the last word.</summary>
    public static bool OtherCopySaid(string home)
    {
        if (State(home) is not (Later or LaterSaid)) return true;
        try { SharedFile.Write(Path.Combine(home, StateFile), LaterSaid); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("other copy", ex); }
        return false;
    }

    /// <summary>A normal copy, whose own "Start with Windows" and right-click menu this one can't reach.</summary>
    public static bool NormalCopyThere =>
        File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Convertino", "Convertino.exe"));

    /// <summary>
    /// Copy the settings over. First all of it to a folder beside (what's half there would be taken for the user's), then in.
    /// What is already in <paramref name="to"/> stays: files whole, and in settings.json whatever isn't as it was at the first
    /// start. Not the AI models (large, and downloaded again when wanted), the log, or what can be undone, which only the copy
    /// that did it may undo. Null when there is nothing to take over; false when it didn't work this time.
    /// </summary>
    static bool? Import(string from, string to)
    {
        var half = to + ".new";
        try
        {
            if (!File.Exists(Path.Combine(from, "settings.json"))) return null;
            if (Directory.Exists(half)) Directory.Delete(half, true);
            Directory.CreateDirectory(half);
            foreach (var f in new DirectoryInfo(from).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                var rel = Path.GetRelativePath(from, f.FullName);
                var top = rel.Split(Path.DirectorySeparatorChar)[0];
                if (top is "models" or StateFile || rel.StartsWith(@"plugins\.") || top.StartsWith("rename") || top.StartsWith("convertino.log") || top.EndsWith(".tmp") || top.EndsWith(".lock")) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(half, rel))!);
                f.CopyTo(Path.Combine(half, rel));
            }
            Directory.CreateDirectory(to);
            // a plugin is one thing: its folder whole, and the yes it had only with that folder
            string yes = Path.Combine(half, "plugins.json"), plugins = Path.Combine(half, "plugins");
            var had = Parsed(yes);
            var has = Parsed(Path.Combine(to, "plugins.json")) ?? [];
            if (Directory.Exists(plugins))
                foreach (var d in Directory.GetDirectories(plugins))
                {
                    var id = Path.GetFileName(d);
                    if (Directory.Exists(Path.Combine(to, "plugins", id))) continue;
                    if (had?[id] is { } entry) has[id] = entry.DeepClone();
                    Directory.CreateDirectory(Path.Combine(to, "plugins"));
                    SharedFile.MoveFolder(d, Path.Combine(to, "plugins", id));
                }
            if (has.Count > 0) SharedFile.Write(Path.Combine(to, "plugins.json"), has.ToJsonString());
            File.Delete(yes);

            var settings = Path.Combine(half, "settings.json");
            if (Parsed(settings) is { } theirs && Parsed(Path.Combine(to, "settings.json")) is { } mine)
            {
                var untouched = JsonSerializer.SerializeToNode(new Settings { LaunchAtStartup = false })!.AsObject();
                foreach (var (name, value) in mine)
                    if (!untouched.TryGetPropertyValue(name, out var v) || !JsonNode.DeepEquals(v, value)) theirs[name] = value?.DeepClone();
                File.WriteAllText(settings, theirs.ToJsonString(new() { WriteIndented = true }));
            }
            foreach (var f in Directory.EnumerateFiles(half, "*", SearchOption.AllDirectories).OrderBy(f => f == settings).ToList())
            {
                var target = Path.Combine(to, Path.GetRelativePath(half, f));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (f == settings || !File.Exists(target)) File.Move(f, target, true); // settings.json last: until then it's the first start
            }
            try { Directory.Delete(half, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the log lives in the folder this is about: no line there, but defaults instead of no start
            try { if (Directory.Exists(half)) Directory.Delete(half, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    static JsonObject? Parsed(string file)
    {
        try { return SharedFile.Read(file) is { } text ? JsonNode.Parse(text) as JsonObject : null; }
        catch (JsonException) { return null; }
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
