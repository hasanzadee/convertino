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
            if (!File.Exists(Path.Combine(home, "settings.json")) || State(home) is (Later or LaterSaid) && !Running())
                FirstStart(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Convertino"), home);
            return home;
        }
    }

    // How taking the settings over went, in a file beside them: there was nothing to take (no file), done, or not yet. After
    // "done", a line for each thing that wasn't taken because this copy had its own: "=" and its name, or "settings".
    const string StateFile = "other-copy.txt", Done = "taken over", Later = "try again", LaterSaid = "try again, said";
    // which settings were changed here since a try that failed; only a list that fits the settings.json there is counts
    const string SetFile = "other-copy-set.json", Everything = "*";
    const string Fresh = "{\"LaunchAtStartup\":false}";

    static string[] Note(string home)
    {
        try { return SharedFile.Read(Path.Combine(home, StateFile))?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    static string? State(string home) => Note(home).FirstOrDefault();

    static bool Running()
    {
        if (!OperatingSystem.IsWindows() || !Mutex.TryOpenExisting(@"Local\Convertino.Singleton", out var m)) return false;
        m.Dispose();
        return true;
    }

    /// <summary>
    /// Take the normal copy's settings over, now or, when a file is in use, at a later start; with
    /// none, begin with "Start with Windows" off, which the Store wants to be the user's own choice. Written down at once, because the first start may be a command in a terminal and not the app.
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
            var kept = new List<string>();
            var taken = Import(from, to, kept);
            Directory.CreateDirectory(to);
            // the note before the defaults: with settings.json there and no note, nobody would try again
            if (taken == null) File.Delete(Path.Combine(to, StateFile));
            else if (taken == true || state == null) SharedFile.Write(Path.Combine(to, StateFile), taken == true ? string.Join("\n", kept.Prepend(Done)) : Later);
            if (taken == true) File.Delete(Path.Combine(to, SetFile));
            if (!File.Exists(settings)) SharedFile.Write(settings, Fresh);
            return taken == true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; } // no log yet either; defaults then
    }

    /// <summary>What to say about the normal copy, or null when that was said. <paramref name="said"/>: the user has seen the last word on it.</summary>
    public static string? AboutOtherCopy(string home, bool said) => State(home) switch
    {
        LaterSaid => null,
        Later => L.T("Your settings couldn't be copied yet: it tries again at the next start."),
        _ when said => null,
        Done when Note(home).Length > 1 => L.T("This one took over most of your settings: the panel says what it didn't."),
        Done => L.T("This one took over your settings. Uninstall the other one."),
        _ => L.T("Only one can run at a time: uninstall one of them."),
    };

    /// <summary>For the panel, until <see cref="Seen"/>: exactly what wasn't taken over.</summary>
    public static string? NotTaken(string home) => Is && Note(home) is [Done, _, ..] note ? What(note) : null;

    internal static string What(string[] note) => L.T("From the other copy of Convertino, this wasn't taken over because this one has its own: {0}",
        string.Join(", ", note.Skip(1).Select(k => k == "settings" ? L.T("the settings you have changed here") : k[1..]).Distinct()));

    public static void Seen(string home)
    {
        try { Log.Info("not taken over: " + string.Join(", ", Note(home).Skip(1))); SharedFile.Write(Path.Combine(home, StateFile), Done); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("other copy", ex); }
    }

    /// <summary>The same for the self-test, where this isn't a Store copy.</summary>
    public static string? NotTakenThere(string home) => Note(home) is [Done, _, ..] note ? What(note) : null;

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
    /// Copy the settings over. First all of it to a folder beside (what's half there would be taken for the user's), then in,
    /// adding to what is already in <paramref name="to"/> and never writing over it: recipes, commands, watched folders and days
    /// of activity one by one, a plugin or any other file whole or not at all, and a setting only if it surely wasn't changed
    /// here. It can be cut short anywhere and done again. Not the AI models (large, and downloaded again when wanted), the log,
    /// or what can be undone, which only the copy that did it may undo.
    /// </summary>
    /// <param name="kept">What stayed as it was here although the other copy has it too.</param>
    /// <returns>Null when there is nothing to take over; false when it didn't work this time.</returns>
    static bool? Import(string from, string to, List<string> kept)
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
                if (top is "models" or StateFile or SetFile || rel.StartsWith(@"plugins\.") || top.StartsWith("rename") || top.StartsWith("convertino.log") || top.EndsWith(".tmp") || top.EndsWith(".lock")) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(half, rel))!);
                f.CopyTo(Path.Combine(half, rel));
            }
            Directory.CreateDirectory(to);
            Plugins(half, to, kept);
            foreach (var f in Directory.GetFiles(half, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(half, f);
                var target = Path.Combine(to, rel);
                if (rel == "settings.json") continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (!File.Exists(target)) File.Move(f, target);
                else if (!Same(f, target) && !Joined(rel, f, target, kept) && rel != "plugin-catalogue.json") kept.Add("=" + rel.Replace('\\', '/')); // that one is only a list from GitHub
            }
            var settings = Path.Combine(half, "settings.json");
            Chosen(settings, Path.Combine(to, "settings.json"), Path.Combine(to, SetFile), kept);
            File.Move(settings, Path.Combine(to, "settings.json"), true); // last: until then it's the first start
            try { Directory.Delete(half, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or FormatException)
        {
            // the log lives in the folder this is about: no line there, but defaults instead of no start
            try { if (Directory.Exists(half)) Directory.Delete(half, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    /// <summary>A plugin is one thing: its folder, and the yes it had with it. One that's here already isn't touched.</summary>
    static void Plugins(string half, string to, List<string> kept)
    {
        string plugins = Path.Combine(half, "plugins"), yes = Path.Combine(half, "plugins.json"), here = Path.Combine(to, "plugins.json");
        if (Directory.Exists(plugins))
        {
            using var only = SharedFile.Lock(here + ".lock", TimeSpan.FromSeconds(10)) ?? throw new IOException("plugins.json is in use");
            var had = Parsed(yes);
            var has = File.Exists(here) ? Parsed(here) ?? throw new IOException("plugins.json can't be read") : [];
            var home = Directory.CreateDirectory(Path.Combine(to, "plugins")).FullName;
            var coming = Directory.GetDirectories(plugins).Where(d => !Directory.Exists(Path.Combine(home, Path.GetFileName(d)))).ToList();
            foreach (var d in Directory.GetDirectories(plugins).Except(coming))
                if (!SameFolder(d, Path.Combine(home, Path.GetFileName(d)))) kept.Add("=" + Path.GetFileName(d));
            foreach (var id in coming.Select(d => Path.GetFileName(d)))
                if (had?[id] is { } entry) has[id] = entry.DeepClone(); else has.Remove(id);
            if (coming.Count > 0 && (has.Count > 0 || File.Exists(here))) SharedFile.Write(here, has.ToJsonString()); // first: a yes without its files allows nothing, files without theirs would stay off
            foreach (var d in coming) SharedFile.MoveFolder(d, Path.Combine(home, Path.GetFileName(d)));
            Directory.Delete(plugins, true);
        }
        File.Delete(yes);
    }

    static bool Same(string a, string b) => new FileInfo(a).Length == new FileInfo(b).Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));

    static bool SameFolder(string a, string b)
    {
        static List<string> In(string d) => [.. Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(d, f)).Order(StringComparer.Ordinal)];
        return In(a) is var x && x.SequenceEqual(In(b)) && x.All(f => Same(Path.Combine(a, f), Path.Combine(b, f)));
    }

    /// <summary>Two lists made into one. False when it isn't a list, or one of them can't be read.</summary>
    static bool Joined(string name, string theirs, string mine, List<string> kept)
    {
        if (name is not ("recipes.json" or "watch.json" or "stats.json")) return false;
        try
        {
            if (ParsedAny(theirs) is not { } other || ParsedAny(mine) is not { } own) return false;
            bool more = false;
            void Add(JsonArray to, JsonArray? from, Func<JsonNode, string?> key)
            {
                foreach (var item in from ?? [])
                {
                    if (item == null || key(item) is not { } k) continue;
                    if (to.FirstOrDefault(x => x != null && string.Equals(key(x), k, StringComparison.OrdinalIgnoreCase)) is not { } have) { to.Add(item.DeepClone()); more = true; }
                    else if (!JsonNode.DeepEquals(have, item)) kept.Add("=" + k.Split('|')[0]);
                }
            }
            switch (name)
            {
                case "recipes.json":
                    foreach (var list in new[] { "recipes", "commands" })
                    {
                        if (other[list] is not JsonArray from) continue;
                        if (own[list] is not JsonArray to) own[list] = to = [];
                        Add(to, from, x => (string?)x["name"]);
                    }
                    break;
                case "watch.json":
                    Add(own.AsArray(), other.AsArray(), x => $"{(string?)x["Path"]}|{(string?)x["Action"]}");
                    break;
                default:
                    if (other["Days"] is not JsonObject days) break;
                    if (own["Days"] is not JsonObject here) own["Days"] = here = [];
                    foreach (var (day, count) in days)
                        if (!here.ContainsKey(day)) { here[day] = count?.DeepClone(); more = true; }
                        else if (!JsonNode.DeepEquals(here[day], count)) kept.Add("=" + day);
                    break;
            }
            if (more) SharedFile.Write(mine, own.ToJsonString(Plain));
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException) { return false; } // hand-made, and not what it should be
    }

    /// <summary>Put what was set here into the settings that come in.</summary>
    static void Chosen(string theirs, string mine, string set, List<string> kept)
    {
        if (SharedFile.Read(mine) is not { } text || text == Fresh || Parsed(mine) is not { } own) return;
        if (Parsed(theirs) is not { } other) { kept.Add("settings"); File.Copy(mine, theirs, true); return; }
        // without a list to go by, whatever is written there may be what the user wants
        var changed = Parsed(set) is { } l && (string?)l["for"] == Sum(text) && l["set"] is JsonArray keys ? keys.Select(k => (string?)k ?? "").ToHashSet() : [Everything];
        bool said = false;
        foreach (var (name, value) in own)
        {
            if (!changed.Contains(Everything) && !changed.Contains(name)) continue;
            if (name == "Recent" && value is JsonArray latest && other[name] is JsonArray earlier)
            {
                var all = latest.Concat(earlier).Where(x => x != null).DistinctBy(x => x!["Path"]?.ToString()).Take(8).Select(x => x!.DeepClone()).ToArray();
                other[name] = new JsonArray(all);
                continue;
            }
            if (JsonNode.DeepEquals(other[name], value)) continue;
            said |= name is not ("FirstRunDone" or "OtherCopySaid" or "LastUpdateCheck" or "LastNotifiedVersion");
            other[name] = value?.DeepClone();
        }
        if (said) kept.Add("settings");
        File.WriteAllText(theirs, other.ToJsonString(Plain));
    }

    static string Sum(string s) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    /// <summary>While the other copy's settings are still to come: remember which ones the user has changed here.</summary>
    /// <param name="was">The file before this save.</param>
    /// <param name="before">The settings as this program had them last, null when it can't tell.</param>
    internal static void Changed(string home, string? was, string? before, string now)
    {
        if (!Waiting(home)) return;
        var file = Path.Combine(home, SetFile);
        var set = new HashSet<string>();
        if (Parsed(file) is { } l && was != null && (string?)l["for"] == Sum(was) && l["set"] is JsonArray keys) foreach (var k in keys) set.Add((string?)k ?? "");
        else if (was is not (null or Fresh)) set.Add(Everything);
        if (before == null || JsonNode.Parse(before) is not JsonObject a || JsonNode.Parse(now) is not JsonObject b) set.Add(Everything);
        else
        {
            var names = b.Where(x => !a.ContainsKey(x.Key) || !JsonNode.DeepEquals(a[x.Key], x.Value)).Select(x => x.Key).ToList();
            if (names.Count == 0) set.Add(Everything); // something was set to what it was: a choice too, and nobody knows which
            set.UnionWith(names);
        }
        SharedFile.Write(file, new JsonObject { ["for"] = Sum(now), ["set"] = new JsonArray([.. set.Select(k => (JsonNode)k)]) }.ToJsonString());
    }

    internal static bool Waiting(string home) => Is && State(home) is Later or LaterSaid;

    static readonly JsonSerializerOptions Plain = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static JsonObject? Parsed(string file)
    {
        try { return ParsedAny(file) as JsonObject; } catch (JsonException) { return null; }
    }

    static JsonNode? ParsedAny(string file) => SharedFile.Read(file) is { } text
        ? JsonNode.Parse(text, new JsonNodeOptions { PropertyNameCaseInsensitive = true }, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) : null;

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
