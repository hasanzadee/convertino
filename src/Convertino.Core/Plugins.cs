using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Convertino.Services;

namespace Convertino;

/// <summary>What plugin.json says (docs/PLUGINS.md).</summary>
public sealed class PluginManifest
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Author { get; set; } = "";
    public string Licence { get; set; } = "";
    /// <summary>The other spelling, for people who write that one.</summary>
    public string? License { get; set; }
    public string? Description { get; set; }
    /// <summary>Programs its scripts call, per system ("windows", "linux", "mac", "any"); what "run" starts counts by itself.</summary>
    public Dictionary<string, List<string>>? Needs { get; set; }
    /// <summary>What it sends where, for one that goes online.</summary>
    public string? Network { get; set; }
    public List<PluginPetal> Petals { get; set; } = [];
}

public sealed class PluginPetal
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Extensions or kinds, as in a recipe; empty = any file.</summary>
    public List<string> For { get; set; } = [];
    public string? Icon { get; set; }
    /// <summary>Extension of the file it makes ("txt"); none = it makes no file.</summary>
    public string? Output { get; set; }
    public int Timeout { get; set; } = 300;
    /// <summary>"windows", "linux", "mac", or "any" for whichever isn't listed.</summary>
    public Dictionary<string, PluginRun> Run { get; set; } = [];
}

public sealed class PluginRun
{
    /// <summary>A name on PATH ("python3") or a file of the plugin ("{plugin}/bin/tool").</summary>
    public string Program { get; set; } = "";
    public List<string> Args { get; set; } = [];
}

/// <summary>
/// Petals made by other people: a folder with a plugin.json, installed from a .zip or a folder the user picked, or from the
/// catalogue the user opened (<see cref="PluginCatalogue"/>). A plugin runs someone else's program with the user's rights, so it only comes in through a card that says so
/// and shows its commands, and what was agreed to is pinned: a hash over every file of the plugin, looked at again before
/// each run. Any change, and it stays off until it's looked at anew.
/// </summary>
public static partial class Plugins
{
    const int MaxEntries = 2000, MaxPetals = 20;
    const long MaxBytes = 200L << 20;

    public static string Folder => Path.Combine(Paths.AppData, "plugins");
    static string ListPath => Path.Combine(Paths.AppData, "plugins.json");

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // ---------- what the user agreed to ----------

    sealed class Entry
    {
        public string Hash { get; set; } = "";
        public bool Enabled { get; set; } = true;
        /// <summary>"convertino" or "other" for one from the catalogue; none for a file of the user's.</summary>
        public string? From { get; set; }
    }

    static readonly object Gate = new();

    static Dictionary<string, Entry> List()
    {
        lock (Gate)
            try { return File.Exists(ListPath) ? JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(ListPath), Json) ?? [] : []; }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { Log.Error("plugins list", ex); return []; } // unreadable: nothing is allowed
    }

    static void Edit(Action<Dictionary<string, Entry>> change)
    {
        lock (Gate)
        {
            var list = List();
            change(list);
            var tmp = ListPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(list, Json));
            File.Move(tmp, ListPath, true);
            _cache = null;
        }
    }

    // ---------- plugin.json ----------

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,39}$")]
    private static partial Regex IdShape();

    [GeneratedRegex("^[a-z0-9]{1,10}(\\.[a-z0-9]{1,10})?$")]
    private static partial Regex ExtShape();

    /// <summary>Line breaks, control characters and direction marks.</summary>
    internal static bool Invisible(string s) =>
        s.Any(c => CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    internal static bool IsId(string s) => IdShape().IsMatch(s) && !s.EndsWith('\n') && Fetch.SafeName(s) == s;

    /// <summary>Text for the card: a newline or a right-to-left mark in a name could make it say something else.</summary>
    static string Line(string? s, string what, int max, bool needed = true)
    {
        s = (s ?? "").Trim();
        if (needed && s.Length == 0) throw new ArgumentException(L.En("plugin.json: \"{0}\" is missing", what));
        if (s.Length > max) throw new ArgumentException(L.En("plugin.json: \"{0}\" is too long", what));
        if (Invisible(s))
            throw new ArgumentException(L.En("plugin.json: \"{0}\" has invisible characters", what));
        return s;
    }

    static PluginManifest Read(string dir)
    {
        var file = Path.Combine(dir, "plugin.json");
        if (!File.Exists(file)) throw new ArgumentException(L.En("There's no plugin.json in it"));
        if (new FileInfo(file).Length > 256 << 10) throw new ArgumentException(L.En("plugin.json is too big"));
        PluginManifest m;
        try { m = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(file), Json) ?? new(); }
        catch (JsonException ex) { throw new ArgumentException(L.En("plugin.json can't be read: {0}", ex.Message)); }
        if (!IdShape().IsMatch(m.Id ?? "") || Fetch.SafeName(m.Id) != m.Id) throw new ArgumentException(L.En("plugin.json: \"{0}\" has to be small letters, digits and dashes", "id"));
        m.Name = Line(m.Name, "name", 40);
        m.Version = Line(m.Version, "version", 20);
        m.Author = Line(m.Author, "author", 60);
        m.Licence = Line(string.IsNullOrWhiteSpace(m.Licence) ? m.License : m.Licence, "licence", 40);
        m.Description = Line(m.Description, "description", 200, needed: false);
        m.Network = Line(m.Network, "network", 200, needed: false) is { Length: > 0 } net ? net : null;
        foreach (var (os, programs) in m.Needs ?? [])
            if (os is not ("windows" or "linux" or "mac" or "any") || programs == null || programs.Count > 10 || !programs.All(IsProgram)) throw new ArgumentException(L.En("plugin.json: \"{0}\" lists program names for windows, linux, mac or any", "needs"));
        if (m.Petals is not { Count: > 0 and <= MaxPetals }) throw new ArgumentException(L.En("plugin.json: a plugin has 1 to {0} petals", MaxPetals));
        var ids = new HashSet<string>();
        foreach (var p in m.Petals)
        {
            if (p == null || !IdShape().IsMatch(p.Id ?? "") || !ids.Add(p.Id!)) throw new ArgumentException(L.En("plugin.json: \"{0}\" has to be small letters, digits and dashes", "petals.id"));
            p.Name = Line(p.Name, "petals.name", 30);
            // it becomes part of the result's file name
            if (p.Name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|', '{', '}']) >= 0 || p.Name.StartsWith('.')) throw new ArgumentException(L.En("plugin.json: \"{0}\" has a character that can't be in a file name", "petals.name"));
            p.For = [.. (p.For ?? []).Select(f => Line(f, "petals.for", 20))];
            p.Output = string.IsNullOrWhiteSpace(p.Output) ? null : p.Output.Trim().TrimStart('.').ToLowerInvariant();
            if (p.Output != null && !ExtShape().IsMatch(p.Output)) throw new ArgumentException(L.En("plugin.json: \"{0}\" is a file extension, like txt", "petals.output"));
            if (p.Run is not { Count: > 0 }) throw new ArgumentException(L.En("plugin.json: \"{0}\" is missing", "petals.run"));
            foreach (var (os, run) in p.Run)
            {
                if (os is not ("windows" or "linux" or "mac" or "any") || run == null) throw new ArgumentException(L.En("plugin.json: \"{0}\" is for windows, linux, mac or any", "petals.run"));
                run.Program = Line(run.Program, "petals.run.program", 200);
                run.Args = [.. (run.Args ?? []).Select(a => Line(a, "petals.run.args", 1000, needed: false))];
                if (run.Program.StartsWith("{plugin}/"))
                {
                    if (run.Program.Split('/', '\\').Any(x => x is ".." or "." or "")) throw new ArgumentException(L.En("plugin.json: the program has to be inside the plugin"));
                }
                else if (run.Program.IndexOfAny(['/', '\\', ':', '{']) >= 0) throw new ArgumentException(L.En("plugin.json: a program is a name on PATH or {{plugin}}/…, not \"{0}\"", run.Program));
                if (p.Output != null != run.Args.Any(a => a.Contains("{out}"))) throw new ArgumentException(L.En("plugin.json: \"output\" and {{out}} in \"args\" go together ({0})", p.Id));
            }
        }
        return m;
    }

    internal static string Os => OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "mac" : "linux";

    static PluginRun? RunHere(PluginPetal p) => p.Run.GetValueOrDefault(Os) ?? p.Run.GetValueOrDefault("any");

    // ---------- programs it needs ----------

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+-]{0,39}\z")]
    private static partial Regex ProgramShape();
    internal static bool IsProgram(string? s) => s != null && ProgramShape().IsMatch(s);

    /// <summary>What it takes from PATH on this system, without the shell every system has.</summary>
    public static List<string> Needs(PluginManifest m) =>
        [.. m.Petals.Select(RunHere).Where(r => r != null && !r.Program.StartsWith("{plugin}/")).Select(r => r!.Program)
            .Concat(m.Needs?.GetValueOrDefault(Os) ?? m.Needs?.GetValueOrDefault("any") ?? [])
            .Where(p => p is not ("sh" or "powershell" or "powershell.exe")).Distinct().Order(StringComparer.Ordinal)];

    public static List<string> Missing(IEnumerable<string> programs) => [.. programs.Where(p => Find(p) == null)];

    /// <summary>A program of that name, where a command would find it; ffmpeg also where the rest of the app does.</summary>
    static string? Find(string program)
    {
        if (Commands.Resolve(program, out _) is { } found) return IsStoreStub(found) ? null : found;
        return program switch { "ffmpeg" => Media.FFmpeg, "ffprobe" => Media.FFprobe, _ => null };
    }

    /// <summary>Windows has a "python3" that only opens the Store. The real one from the Store leaves a folder of its own beside it.</summary>
    static bool IsStoreStub(string exe) =>
        OperatingSystem.IsWindows() && Path.GetDirectoryName(exe) is { } dir && dir.EndsWith(@"\Microsoft\WindowsApps", StringComparison.OrdinalIgnoreCase)
        && Path.GetFileName(exe).StartsWith("python", StringComparison.OrdinalIgnoreCase) && !Directory.EnumerateDirectories(dir, "PythonSoftwareFoundation.Python*").Any();

    // ---------- files and their hash ----------

    /// <summary>Every file below, as "sub/name"; refuses links, which could lead out of the folder and change behind the hash.</summary>
    static List<(string Rel, string Path)> Inventory(string dir)
    {
        var list = new List<(string, string)>();
        long bytes = 0;
        void Walk(DirectoryInfo d, string rel, int depth)
        {
            if (depth > 16) throw new ArgumentException(L.En("The plugin has too many folders inside each other"));
            foreach (var e in d.EnumerateFileSystemInfos())
            {
                if (e.LinkTarget != null || e.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new ArgumentException(L.En("The plugin has a link in it ({0}): not allowed", rel + e.Name));
                if (e is DirectoryInfo sub) { Walk(sub, rel + e.Name + "/", depth + 1); continue; }
                bytes += ((FileInfo)e).Length;
                list.Add((rel + e.Name, e.FullName));
                if (list.Count > MaxEntries || bytes > MaxBytes) throw new ArgumentException(L.En("The plugin is too big ({0} files or {1} at most)", MaxEntries, Paths.HumanSize(MaxBytes)));
            }
        }
        Walk(new DirectoryInfo(dir), "", 0);
        return [.. list.OrderBy(x => x.Item1, StringComparer.Ordinal)];
    }

    /// <summary>One SHA-256 over all names, sizes and contents.</summary>
    static string HashOf(string dir)
    {
        using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[1 << 16];
        foreach (var (rel, path) in Inventory(dir))
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var name = Encoding.UTF8.GetBytes(rel);
            all.AppendData(BitConverter.GetBytes(name.Length));
            all.AppendData(name);
            all.AppendData(BitConverter.GetBytes(f.Length));
            for (int n; (n = f.Read(buf)) > 0;) all.AppendData(buf, 0, n);
        }
        return System.Convert.ToHexString(all.GetHashAndReset()).ToLowerInvariant();
    }

    // ---------- installing ----------

    /// <summary>A plugin copied aside and read, waiting for the user's yes. What is shown is what gets installed.</summary>
    public sealed class Staged : IDisposable
    {
        internal string Dir = "", Hash = "";
        /// <summary>It's an installed plugin that changed, looked at in place.</summary>
        internal bool InPlace;
        public required PluginManifest Manifest { get; init; }
        /// <summary>The version it would replace, if there's one.</summary>
        public string? Replaces { get; internal set; }
        /// <summary>Set by the catalogue, after the package matched it. Whatever a .zip says about its author, this stays empty for it.</summary>
        internal string? From;
        /// <summary>The version it would replace, only while that is still the one the user agreed to: a tampered one is nothing to compare with.</summary>
        internal PluginManifest? Before;
        internal int FilesDiffer;

        /// <summary>One line per petal: name, what for, and the command as it would run here.</summary>
        public List<(string Petal, string For, string Command)> Commands => [.. Manifest.Petals.Select(p => (p.Name, Recipes.ForText(p.For), CommandLine(p)))];

        /// <summary>Against the version it replaces: "new", what it ran before, or null for no difference; and the petals that go.</summary>
        public string? Change(int petal)
        {
            if (Before == null) return null;
            var now = Manifest.Petals[petal];
            if (Before.Petals.Find(p => p.Id == now.Id) is not { } old) return L.T("new");
            if (CommandLine(old) is var was && was != CommandLine(now)) return L.T("changed, it was: {0}", was);
            return Recipes.ForText(old.For) != Recipes.ForText(now.For) ? L.T("changed, it was for {0}", Recipes.ForText(old.For)) : null;
        }

        public string? Gone => Before?.Petals.Where(p => Manifest.Petals.All(n => n.Id != p.Id)).Select(p => p.Name).ToList() is { Count: > 0 } gone ? L.T("No longer there: {0}", string.Join(", ", gone)) : null;

        /// <summary>One sentence about an update: did the commands change, and how many files.</summary>
        public string? Difference => Replaces == null ? null
            : Before == null ? L.T("The version you have was changed on this computer: there's nothing to compare with")
            : (Enumerable.Range(0, Manifest.Petals.Count).All(i => Change(i) == null) && Gone == null ? L.T("The commands are the same as in version {0}.", Replaces) : L.T("The commands aren't the same as in version {0}: look at the marked ones.", Replaces))
              + (FilesDiffer == 0 ? "" : " " + L.N(FilesDiffer, "{0} file is different.", "{0} files are different."));

        /// <summary>Whose it is, as far as Convertino knows; not what the plugin says about itself.</summary>
        public string? Origin => From switch
        {
            "convertino" or "test" => L.T("Made by the Convertino project, from its catalogue. It was looked at before it was listed; that's no guarantee."),
            not null => L.T("From the catalogue, made by {0} and not by the Convertino project. It was looked at before it was listed; that's no guarantee.", Manifest.Author),
            _ => InPlace ? null : L.T("From a file or folder of yours, not from the catalogue: nobody looked at it for you."),
        };

        public string Warning => From is "convertino" or "test"
            ? L.T("This runs a program with your rights: it can read, change and send any file you can. Convertino can't fence it in. Allow it only if you trust where it comes from.")
            : L.T("This runs someone else's program with your rights: it can read, change and send any file you can. Convertino can't check it. Allow it only if you trust where it comes from.");

        /// <summary>"needs python3", and whether it's there; null when it needs nothing.</summary>
        public string? Requires => Plugins.Requires(Needs(Manifest));
        public bool Lacks => Missing(Needs(Manifest)).Count > 0;

        /// <summary>The plugin's own files, for "and it brings these programs".</summary>
        public int FileCount => Inventory(Dir).Count;

        /// <summary>The user said yes.</summary>
        public void Accept()
        {
            // the copy could have been touched while the card was up
            if (HashOf(Dir) != Hash) throw new InvalidOperationException(L.En("The plugin changed while you were looking at it: try again"));
            var id = Manifest.Id;
            if (!InPlace)
            {
                var home = Path.Combine(Folder, id);
                string? old = null;
                if (Directory.Exists(home)) { old = Path.Combine(Folder, $".old-{Guid.NewGuid():N}"); Directory.Move(home, old); }
                try { Directory.Move(Dir, home); }
                catch { if (old != null) Directory.Move(old, home); throw; }
                if (old != null) TryDelete(old);
                Dir = "";
            }
            Edit(l => l[id] = new() { Hash = Hash, From = From });
            Log.Info($"plugin {id} {Manifest.Version} allowed, {Hash}");
        }

        public void Dispose() { if (!InPlace && Dir.Length > 0) { TryDelete(Dir); Dir = ""; } }
    }

    static string CommandLine(PluginPetal p) =>
        RunHere(p) is { } r ? string.Join(' ', new[] { r.Program }.Concat(r.Args).Select(a => a.Length == 0 || a.Contains(' ') ? $"\"{a}\"" : a)) : L.T("not on this system");

    /// <summary>The same words in the catalogue and on the card.</summary>
    public static string? Requires(IReadOnlyList<string> needs) => needs.Count == 0 ? null
        : Missing(needs) is { Count: > 0 } m ? L.T("needs {0}, which isn't here: install it first", string.Join(", ", m)) : L.T("needs {0} (found)", string.Join(", ", needs));

    static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("plugin cleanup", ex); }
    }

    /// <summary>Copy a .zip or a folder aside and read its plugin.json. Nothing of it runs. Throws with the reason when it isn't a sound plugin.</summary>
    public static Staged Stage(string source)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        Directory.CreateDirectory(Folder);
        foreach (var left in Directory.EnumerateDirectories(Folder, ".*"))
            if (Directory.GetCreationTimeUtc(left) < DateTime.UtcNow.AddDays(-1)) TryDelete(left);
        var dir = Path.Combine(Folder, $".new-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            if (Directory.Exists(source))
            {
                if (File.Exists(Path.Combine(source, "plugin.json")) is false) throw new ArgumentException(L.En("There's no plugin.json in it"));
                foreach (var (rel, path) in Inventory(source))
                {
                    var to = Path.Combine(dir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(path, to);
                }
            }
            else if (File.Exists(source) && Kinds.Ext(source) == "zip") Unpack(source, dir);
            else throw new ArgumentException(L.En("A plugin is a .zip file or a folder with a plugin.json"));

            var hash = HashOf(dir); // before reading it, so what's shown can't be older than what's agreed to
            var m = Read(dir);
            var staged = new Staged { Manifest = m, Dir = dir, Hash = hash };
            MarkRunnable(m, dir);
            var home = Path.Combine(Folder, m.Id);
            try
            {
                if (Directory.Exists(home))
                {
                    var old = Read(home);
                    staged.Replaces = old.Version;
                    if (List().TryGetValue(m.Id, out var e) && HashOf(home) == e.Hash) { staged.Before = old; staged.FilesDiffer = Differing(home, dir); }
                }
            }
            catch (ArgumentException) { staged.Replaces = "?"; }
            return staged;
        }
        catch { TryDelete(dir); throw; }
    }

    /// <summary>Files that were added, went or have other content.</summary>
    static int Differing(string a, string b)
    {
        static HashSet<string> Sums(string dir) => [.. Inventory(dir).Select(f => { using var s = File.OpenRead(f.Path); return System.Convert.ToHexString(SHA256.HashData(s)) + f.Rel; })];
        var (x, y) = (Sums(a), Sums(b));
        x.SymmetricExceptWith(y);
        return x.Select(s => s[64..]).Distinct().Count();
    }

    /// <summary>A plugin's own program needs its x bit on Linux and macOS (a zip made on Windows has none).</summary>
    static void MarkRunnable(PluginManifest m, string dir)
    {
        if (OperatingSystem.IsWindows()) return;
        foreach (var p in m.Petals)
            if (RunHere(p) is { } r && r.Program.StartsWith("{plugin}/") && Path.Combine(dir, r.Program[9..]) is var f && File.Exists(f))
                File.SetUnixFileMode(f, File.GetUnixFileMode(f) | UnixFileMode.UserExecute);
    }

    static void Unpack(string zip, string dir)
    {
        try
        {
            using var a = ZipFile.OpenRead(zip);
            if (a.Entries.Count > MaxEntries) throw new ArgumentException(L.En("The plugin is too big ({0} files or {1} at most)", MaxEntries, Paths.HumanSize(MaxBytes)));
            // zipped as a folder: "my-plugin/plugin.json" → its content
            var manifest = a.Entries.Where(e => e.FullName.Replace('\\', '/').Split('/') is { Length: 1 or 2 } p && p[^1] == "plugin.json").OrderBy(e => e.FullName.Length).FirstOrDefault()
                ?? throw new ArgumentException(L.En("There's no plugin.json in it"));
            var root = manifest.FullName.Replace('\\', '/')[..^"plugin.json".Length];
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            var buf = new byte[1 << 16];
            foreach (var e in a.Entries)
            {
                var name = e.FullName.Replace('\\', '/');
                if (name.EndsWith('/') || !name.StartsWith(root, StringComparison.Ordinal)) continue;
                var rel = name[root.Length..];
                var parts = rel.Split('/');
                // each part has to be a plain file name already: no "..", drives, streams, devices or names Windows would change
                if (parts.Length > 16 || parts.Any(p => p.Length is 0 or > 120 || p is "." or ".." || p.TrimStart('.') is var bare && (bare.Length == 0 || Fetch.SafeName(bare) != bare)))
                    throw new ArgumentException(L.En("The .zip has an unsafe file name in it: {0}", rel.Length > 60 ? rel[..60] + "…" : rel));
                if (((e.ExternalAttributes >> 16) & 0xF000) is not (0 or 0x8000)) throw new ArgumentException(L.En("The plugin has a link in it ({0}): not allowed", rel));
                if (!seen.Add(rel)) throw new ArgumentException(L.En("The .zip has two files called {0}", rel));
                var to = Path.GetFullPath(Path.Combine(dir, rel));
                if (!to.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new ArgumentException(L.En("The .zip has an unsafe file name in it: {0}", rel));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                using var from = e.Open();
                using var f = new FileStream(to, FileMode.CreateNew, FileAccess.Write);
                // counted as it comes out: the sizes a zip states can lie
                for (int n; (n = from.Read(buf)) > 0;)
                {
                    if ((total += n) > MaxBytes) throw new ArgumentException(L.En("The plugin is too big ({0} files or {1} at most)", MaxEntries, Paths.HumanSize(MaxBytes)));
                    f.Write(buf, 0, n);
                }
            }
        }
        catch (InvalidDataException) { throw new ArgumentException(L.En("The .zip is damaged")); }
        catch (IOException ex) when (ex.HResult == unchecked((int)0x80070050)) { throw new ArgumentException(L.En("The .zip has two files called {0}", "")); }
    }

    // ---------- the installed ones ----------

    public enum State { On, Off, Changed, Broken }

    public sealed record Installed(string Id, PluginManifest? Manifest, State State, string? Problem, string? From = null);

    static (long Stamp, List<Installed> List)? _cache;

    /// <summary>Changes when a file of a plugin does: enough to notice while listing; the hash itself is looked at before every run.</summary>
    static long Stamp()
    {
        var h = new HashCode();
        if (File.Exists(ListPath)) h.Add(File.GetLastWriteTimeUtc(ListPath));
        if (Directory.Exists(Folder))
            foreach (var d in Directory.EnumerateDirectories(Folder).Where(d => !Path.GetFileName(d).StartsWith('.')).Order(StringComparer.Ordinal))
            {
                h.Add(d);
                int n = 0;
                foreach (var f in new DirectoryInfo(d).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, MaxRecursionDepth = 16 }).OrderBy(f => f.FullName, StringComparer.Ordinal))
                {
                    h.Add(f.FullName); h.Add(f.Length); h.Add(f.LastWriteTimeUtc);
                    if (++n > MaxEntries) break;
                }
            }
        return h.ToHashCode();
    }

    public static List<Installed> All()
    {
        lock (Gate)
        {
            if (!Directory.Exists(Folder)) return [];
            long stamp;
            try { stamp = Stamp(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { stamp = 0; }
            if (stamp != 0 && _cache is { } c && c.Stamp == stamp) return c.List;
            var allowed = List();
            var result = new List<Installed>();
            foreach (var d in Directory.EnumerateDirectories(Folder).Order(StringComparer.Ordinal))
            {
                var id = Path.GetFileName(d);
                if (id.StartsWith('.')) continue;
                try
                {
                    var m = Read(d);
                    if (m.Id != id) throw new ArgumentException(L.En("plugin.json: \"{0}\" is another plugin's", "id"));
                    // a folder put here by hand, without the card, counts as changed: it needs the same yes
                    var state = !allowed.TryGetValue(id, out var e) || e.Hash != HashOf(d) ? State.Changed : e.Enabled ? State.On : State.Off;
                    result.Add(new(id, m, state, null, e?.From));
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { result.Add(new(id, null, State.Broken, ex.Message)); }
            }
            if (stamp != 0) _cache = (stamp, result);
            return result;
        }
    }

    public static void Enable(string id, bool on) => Edit(l => { if (l.TryGetValue(id, out var e)) e.Enabled = on; });

    /// <summary>Look at a changed plugin again, where it is, for the same card as at the installation.</summary>
    public static Staged Review(string id)
    {
        if (All().All(p => p.Id != id)) throw new ArgumentException(L.En("There's no plugin called {0}", id));
        var dir = Path.Combine(Folder, id);
        var hash = HashOf(dir); // before reading it, see Stage
        return new Staged { Manifest = Read(dir), Dir = dir, Hash = hash, InPlace = true, Replaces = null };
    }

    public static bool Remove(string id)
    {
        if (!IdShape().IsMatch(id)) return false;
        var dir = Path.Combine(Folder, id);
        bool there = Directory.Exists(dir);
        Edit(l => l.Remove(id));
        if (there) Directory.Delete(dir, true);
        return there;
    }

    // ---------- petals ----------

    /// <summary>The petals of allowed plugins that take these files.</summary>
    public static List<PetalAction> Petals(IReadOnlyList<string> files)
    {
        var list = new List<PetalAction>();
        if (!Recipes.Enabled) return list;
        try
        {
            foreach (var plugin in All().Where(p => p.State == State.On))
                foreach (var p in plugin.Manifest!.Petals)
                    if (RunHere(p) is { } run && Recipes.Matches(p.For, files)) list.Add(Petal(plugin.Manifest, p, run));
        }
        catch (Exception ex) { Log.Error("plugins", ex); }
        return list;
    }

    static PetalAction Petal(PluginManifest m, PluginPetal p, PluginRun run)
    {
        string label = p.Name.Length > 12 ? p.Name[..11].TrimEnd() + "…" : p.Name;
        return new()
        {
            Id = $"plugin-{m.Id}.{p.Id}", Label = label, Short = p.Name, Verb = L.T("{0} (plugin {1})", p.Name, m.Name), Icon = string.IsNullOrWhiteSpace(p.Icon) ? "plugin" : p.Icon,
            EnglishLabel = label, EnglishShort = p.Name, EnglishVerb = p.Name,
            Run = job =>
            {
                var dir = Path.Combine(Folder, m.Id);
                // the files as they are right now against the ones the user agreed to
                if (!List().TryGetValue(m.Id, out var e) || !e.Enabled || HashOf(dir) != e.Hash)
                {
                    job.Failed = true;
                    job.Title = L.T("{0} wasn't run", p.Name);
                    job.Summary = L.T("The plugin's files changed since you allowed it: look at it again in the panel");
                    return Task.CompletedTask;
                }
                string Own(string s) => s.Replace("{plugin}", dir);
                return Commands.Run(new CustomCommand
                {
                    Name = p.Name, Plugin = true, Timeout = p.Timeout, For = p.For,
                    Program = run.Program.StartsWith("{plugin}/") ? Path.GetFullPath(Path.Combine(dir, run.Program[9..])) : Find(run.Program) ?? run.Program,
                    Args = [.. run.Args.Select(Own)],
                    Output = p.Output == null ? null : $"{{name}} ({p.Name}).{p.Output}",
                }, job);
            },
        };
    }

    // ---------- command line ----------

    internal const string Usage = """
        usage: convertino plugin list
               convertino plugin search [words]                   the reviewed plugins on GitHub
               convertino plugin install <id> [--yes]             one of those
               convertino plugin install <plugin.zip | folder> [--yes]
               convertino plugin update [id] [--yes]              newer versions from the catalogue
               convertino plugin review <id> [--yes]              after its files changed
               convertino plugin enable | disable | remove <id>
        """;

    public static async Task<int> Command(string[] a, TextWriter o)
    {
        string verb = a.FirstOrDefault() ?? "", what = a.ElementAtOrDefault(1) ?? "";
        switch (verb)
        {
            case "list":
            {
                var all = All();
                if (all.Count == 0) o.WriteLine("no plugins installed - see docs/PLUGINS.md");
                foreach (var p in all)
                    o.WriteLine(p.Manifest is { } m
                        ? $"{p.Id,-20} {m.Version,-8} {p.State switch { State.On => "on", State.Off => "off", _ => "changed: off until you review it" }}   {m.Name}, by {m.Author} ({m.Licence}): {string.Join(", ", m.Petals.Select(x => $"plugin-{p.Id}.{x.Id}"))}"
                        : $"{p.Id,-20} can't be used: {p.Problem}");
                return 0;
            }
            case "install" or "review" when what.Length > 0:
            {
                if (verb == "review") { using var changed = Review(what); return Ask(changed, a, o) ? 0 : 1; }
                // a file or folder of that name goes first: that's what the command has always taken
                if (File.Exists(what) || Directory.Exists(what) || !IsId(what)) { using var own = Stage(what); return Ask(own, a, o) ? 0 : 1; }
                var (code, found) = await PluginCatalogue.InstallCommand(what, a, o);
                using (found) return found == null ? code : Ask(found, a, o) ? 0 : 1;
            }
            case "search":
                return await PluginCatalogue.SearchCommand(a, o);
            case "update":
                return await PluginCatalogue.UpdateCommand(a, o, s => Ask(s, a, o));
            case "check-index" when what.Length > 0: // tools/plugins-index.py, CI
                return PluginCatalogue.CheckCommand(what, o);
            case "enable" or "disable" when what.Length > 0:
                if (All().Find(p => p.Id == what) is not { } it) { o.WriteLine($"no plugin called {what}"); return 2; }
                if (it.State is State.Changed or State.Broken) { o.WriteLine($"{what} changed since you allowed it: convertino plugin review {what}"); return 1; }
                Enable(what, verb == "enable");
                o.WriteLine($"{what} is {(verb == "enable" ? "on" : "off")}");
                return 0;
            case "remove" when what.Length > 0:
                bool gone = Remove(what);
                o.WriteLine(gone ? $"removed {what}" : $"no plugin called {what}");
                return gone ? 0 : 2;
        }
        o.WriteLine(Usage);
        return 2;
    }

    /// <summary>The card in text, and the question under it.</summary>
    static bool Ask(Staged s, string[] a, TextWriter o)
    {
        var m = s.Manifest;
        o.WriteLine($"{m.Name} {m.Version}, by {m.Author} ({m.Licence}){(s.Replaces != null ? $", replaces {s.Replaces}" : "")}");
        if (m.Description is { Length: > 0 } d) o.WriteLine(d);
        if (s.From?.StartsWith("test") == true) o.WriteLine(PluginCatalogue.TestNote);
        if (s.Origin is { } origin) o.WriteLine(origin);
        if (s.Requires is { } needs) o.WriteLine(needs);
        if (m.Network is { } net) o.WriteLine($"goes online, it says: {net}");
        o.WriteLine();
        if (s.Difference is { } diff) o.WriteLine(diff);
        int i = 0;
        foreach (var (petal, spec, command) in s.Commands) o.WriteLine($"  {petal} (for {spec}) runs:{(s.Change(i++) is { } c ? $"   <- {c}" : "")}\n    {command}");
        if (s.Gone is { } gone) o.WriteLine($"  {gone}");
        o.WriteLine();
        o.WriteLine(s.From is "convertino" or "test" ? "This is a program. It runs with your rights: it can read, change and send any of your files."
            : "This is someone else's program. It runs with your rights: it can read, change and send any of your files. Only go on if you trust whoever made it.");
        if (!a.Contains("--yes"))
        {
            if (Console.IsInputRedirected) { o.WriteLine("nothing installed: add --yes to agree"); return false; }
            o.Write("Install it? Type yes: ");
            o.Flush();
            if (Console.ReadLine()?.Trim().ToLowerInvariant() != "yes") { o.WriteLine("nothing installed"); return false; }
        }
        s.Accept();
        o.WriteLine($"{m.Name} is on: its petals are on the Plugins ring");
        return true;
    }
}
