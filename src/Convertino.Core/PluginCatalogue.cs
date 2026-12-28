using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Convertino.Services;

namespace Convertino;

/// <summary>
/// The list of reviewed plugins in Convertino's repository (<c>plugins/index.json</c>) and the way from it to the card.
/// It's asked for only when the user opens it, the first time after a yes, and never in the background. The index is as
/// good as the repository and TLS: it comes from one fixed address, redirects aren't followed, every field is checked as if
/// an attacker had written it, and a list older than the one seen before isn't taken. A package is only fetched on a click
/// and has to match the size and SHA-256 in the index; then it goes through <see cref="Plugins.Stage"/> and the same card,
/// commands and hash as a .zip the user picked. Nothing here installs anything.
/// </summary>
public static partial class PluginCatalogue
{
    const string Home = "https://raw.githubusercontent.com/hasanzadee/convertino/main/plugins/";
    const int Format = 1, MaxPlugins = 500;
    const long MaxIndex = 1 << 20, MaxPackage = 20 << 20;
    static readonly TimeSpan Quiet = TimeSpan.FromSeconds(20), Fresh = TimeSpan.FromMinutes(10);

    /// <summary>A plugin as the index describes it. Every string is one plain line, every address and number checked.</summary>
    /// <param name="Ours">Made by the Convertino project (its source is in plugins/convertino), not by someone else.</param>
    /// <param name="Network">What it says about going online; null = it doesn't.</param>
    /// <param name="Needs">Programs it takes from PATH on this system.</param>
    public sealed record Listed(string Id, string Name, Version Version, string Author, string Licence, string Description, bool Ours, string? Network,
        IReadOnlyList<string> Systems, IReadOnlyList<string> Needs, IReadOnlyList<(string Name, IReadOnlyList<string> For)> Petals, long Size, string Url, string Sha256)
    {
        public bool ForThisSystem => Systems.Contains(Plugins.Os);
        public string Petal => string.Join(", ", Petals.Select(p => p.Name));
    }

    /// <param name="Problem">Why this isn't a fresh list: then it's the one from <paramref name="Fetched"/>, or empty.</param>
    public sealed record View(IReadOnlyList<Listed> Plugins, DateTime Fetched, string? Problem);

    /// <summary>Someone who packages Convertino where plugins aren't welcome can switch the catalogue off with an empty file beside the program.</summary>
    public static bool Offered { get; } = !File.Exists(Path.Combine(AppContext.BaseDirectory, "no-plugin-catalogue"));

    // ---------- where from ----------

    readonly record struct Source(string Base, bool Test, string? Problem);

    /// <summary>
    /// The repository, except in a test: CONVERTINO_PLUGIN_INDEX=http://127.0.0.1:port/index.json counts only together with a
    /// settings folder of the test's own, only for this computer, and every list and card then says so. Anything else in
    /// the variable stops the catalogue rather than being ignored, so no one is led to another list without noticing.
    /// </summary>
    static Source Where()
    {
        var over = Environment.GetEnvironmentVariable("CONVERTINO_PLUGIN_INDEX");
        if (string.IsNullOrEmpty(over)) return new(Home, false, null);
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CONVERTINO_APPDATA"))
            && Uri.TryCreate(over, UriKind.Absolute, out var u) && u.Scheme == "http" && u.UserInfo.Length == 0 && u.Query.Length == 0 && u.Fragment.Length == 0
            && IPAddress.TryParse(u.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip) && u.AbsolutePath.EndsWith("/index.json", StringComparison.Ordinal))
            return new(u.AbsoluteUri[..^"index.json".Length], true, null);
        return new("", true, L.En("CONVERTINO_PLUGIN_INDEX is for Convertino's own tests: it takes http://127.0.0.1 only, and only with CONVERTINO_APPDATA. Nothing was asked for."));
    }

    /// <summary>Shown over every list and card while a test's own index is in use.</summary>
    public static string? TestNote => Where() is { Test: true } w ? L.T("TEST catalogue ({0}), not the real one", w.Problem == null ? w.Base : "-") : null;

    // ---------- what is remembered ----------

    sealed class Memory
    {
        /// <summary>The user said yes to asking GitHub.</summary>
        public bool Allowed { get; set; }
        public string? From { get; set; }
        /// <summary>The highest serial seen: an older list isn't taken instead.</summary>
        public long Serial { get; set; }
        public DateTime Fetched { get; set; }
        /// <summary>The list itself, for when there's no network; read as strictly as a fresh one.</summary>
        public string? Index { get; set; }
    }

    static string MemoryPath => Path.Combine(Paths.AppData, "plugin-catalogue.json");
    static readonly object Gate = new();
    static (DateTime Stamp, Memory Memory, View? View)? _memory;

    static (Memory Memory, View? View) Remembered()
    {
        lock (Gate)
        {
            var f = new FileInfo(MemoryPath);
            var stamp = f.Exists ? f.LastWriteTimeUtc : default;
            if (_memory is { } c && c.Stamp == stamp) return (c.Memory, c.View);
            Memory m = new();
            View? view = null;
            try
            {
                if (f.Exists && f.Length < 4 * MaxIndex && SharedFile.Read(f.FullName) is { } text) m = JsonSerializer.Deserialize<Memory>(text) ?? new();
                // one that came from somewhere else (a test's) says nothing about this one
                if (m.From != Where().Base) { m.Index = null; m.Serial = 0; }
                if (m.Index != null) view = new(Read(Encoding.UTF8.GetBytes(m.Index), Where().Base).Plugins, m.Fetched, null);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidDataException) { Log.Error("plugin catalogue memory", ex); }
            _memory = (stamp, m, view);
            return (m, view);
        }
    }

    static void Remember(Action<Memory> change)
    {
        using var only = SharedFile.Lock(MemoryPath + ".lock", TimeSpan.FromSeconds(10)); // before the gate: the panel needs that one to draw itself
        lock (Gate)
        {
            _memory = null;
            var m = Remembered().Memory;
            change(m);
            SharedFile.Write(MemoryPath, JsonSerializer.Serialize(m));
            _memory = null;
        }
    }

    /// <summary>False until the user agreed to ask GitHub; nothing is sent before.</summary>
    public static bool Allowed => Remembered().Memory.Allowed;
    public static void Allow() => Remember(m => m.Allowed = true);

    /// <summary>What was listed when the catalogue was last open; no request.</summary>
    public static View? Last => Remembered().View;

    // the same words in both panels and on the command line
    public static string AskText => L.T("The list and the plugins are on GitHub. It sees your network address, Convertino's version and what you ask for; nothing else is sent. Convertino asks only when you open or refresh the catalogue, or install from it.");
    public static string AboutText => L.T("Plugins are programs. Someone looked at each one before it was listed, which is no guarantee: every plugin still shows you its commands and waits for your yes.");

    // ---------- the list ----------

    /// <summary>The list from GitHub, or the one from last time with the reason why not. Only call it when the user opened the catalogue.</summary>
    public static async Task<View> Load(bool refresh = false, CancellationToken ct = default)
    {
        var (memory, last) = Remembered();
        if (!memory.Allowed) throw new InvalidOperationException(L.En("The catalogue asks GitHub: it needs your yes first"));
        if (!refresh && last != null && DateTime.UtcNow - last.Fetched is var age && age >= TimeSpan.Zero && age < Fresh) return last;
        try
        {
            var from = Where();
            if (from.Problem != null) return new([], default, from.Problem);
            using var buffer = new MemoryStream();
            await Download(new Uri(from.Base + "index.json"), buffer, MaxIndex, null, ct);
            var bytes = buffer.ToArray();
            var (serial, plugins) = Read(bytes, from.Base);
            var text = Encoding.UTF8.GetString(bytes);
            // GitHub's caches can be some minutes behind each other, so this isn't an alarm: the newer list simply stays
            if (serial < memory.Serial || serial == memory.Serial && memory.Index != null && memory.Index != text)
            {
                Log.Error($"plugin catalogue: got serial {serial}, had {memory.Serial}");
                return new(last?.Plugins ?? [], last?.Fetched ?? default, L.En("GitHub sent an older list than the one from last time: it wasn't used"));
            }
            var now = DateTime.UtcNow;
            Remember(m => { m.From = from.Base; m.Serial = serial; m.Fetched = now; m.Index = text; });
            Log.Info($"plugin catalogue: serial {serial}, {plugins.Count} plugins from {from.Base}");
            return new(plugins, now, null);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Error("plugin catalogue", ex);
            return new(last?.Plugins ?? [], last?.Fetched ?? default, ex.Message);
        }
    }

    public static List<Listed> Search(IEnumerable<Listed> list, string words)
    {
        var w = words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return [.. list.Where(p =>
        {
            var all = string.Join('\n', [p.Id, p.Name, p.Author, p.Description, .. p.Petals.SelectMany(x => x.For.Append(x.Name).Append(Recipes.ForText(x.For)))]);
            return w.All(x => all.Contains(x, StringComparison.OrdinalIgnoreCase));
        })];
    }

    [GeneratedRegex(@"^(0|[1-9]\d{0,4})\.(0|[1-9]\d{0,4})\.(0|[1-9]\d{0,4})\z")]
    private static partial Regex VersionShape();

    [GeneratedRegex(@"^[0-9a-f]{64}\z")]
    private static partial Regex HashShape();

    /// <summary>x.y.z and nothing else, so "newer" has one meaning.</summary>
    internal static Version? VersionOf(string? s) => s != null && VersionShape().IsMatch(s) ? Version.Parse(s) : null;

    /// <summary>
    /// The index, or an InvalidDataException. One bad entry spoils all of it: the file is generated and checked before it's
    /// published, so anything odd in it means it isn't that file.
    /// </summary>
    static (long Serial, List<Listed> Plugins) Read(ReadOnlyMemory<byte> json, string home)
    {
        static InvalidDataException Bad(string what) => new(L.En("The plugin catalogue is damaged ({0}): nothing was taken from it", what));
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (root.GetProperty("format").GetInt32() is var format && format != Format)
                throw format > Format ? new InvalidDataException(L.En("The plugin catalogue is for a newer Convertino")) : Bad("format");
            var serial = root.GetProperty("serial").GetInt64();
            if (serial is < 1 or > 1_000_000_000) throw Bad("serial");
            var list = new List<Listed>();
            var ids = new HashSet<string>();
            foreach (var e in root.GetProperty("plugins").EnumerateArray())
            {
                if (list.Count == MaxPlugins) throw Bad("plugins");
                string Text(JsonElement from, string name, int max)
                {
                    var s = from.GetProperty(name).GetString() ?? "";
                    return s.Length > 0 && s.Length <= max && s == s.Trim() && !Plugins.Invisible(s) ? s : throw Bad(name);
                }
                List<string> Words(JsonElement a, string name, int max, Func<string, bool> sound)
                {
                    List<string> words = [.. a.EnumerateArray().Select(x => x.GetString() ?? "")];
                    return words.Count <= max && words.Distinct().Count() == words.Count && words.All(sound) ? words : throw Bad(name);
                }
                var id = Text(e, "id", 40);
                if (!Plugins.IsId(id) || !ids.Add(id)) throw Bad("id");
                var version = VersionOf(Text(e, "version", 20)) ?? throw Bad("version");
                var systems = Words(e.GetProperty("systems"), "systems", 3, s => s is "windows" or "linux" or "mac");
                if (systems.Count == 0) throw Bad("systems");
                List<string> needs = [];
                foreach (var n in e.GetProperty("needs").EnumerateObject())
                {
                    if (!systems.Contains(n.Name)) throw Bad("needs");
                    var programs = Words(n.Value, "needs", 10, Plugins.IsProgram);
                    if (n.Name == Plugins.Os) needs = programs;
                }
                List<(string, IReadOnlyList<string>)> petals = [.. e.GetProperty("petals").EnumerateArray().Select(p =>
                    (Text(p, "name", 30), (IReadOnlyList<string>)Words(p.GetProperty("for"), "for", 100, f => f.Length is > 0 and <= 20 && !Plugins.Invisible(f))))];
                if (petals.Count is 0 or > 20) throw Bad("petals");
                var size = e.GetProperty("size").GetInt64();
                if (size is < 1 or > MaxPackage) throw Bad("size");
                var hash = Text(e, "sha256", 64);
                if (!HashShape().IsMatch(hash)) throw Bad("sha256");
                // the address is spelled out for people, but there's only one it can be
                var url = Text(e, "url", 300);
                if (url != $"{home}packages/{id}-{version}.zip") throw Bad("url");
                list.Add(new(id, Text(e, "name", 40), version, Text(e, "author", 60), Text(e, "licence", 40), Text(e, "description", 200),
                    Text(e, "madeBy", 20) switch { "convertino" => true, "other" => false, _ => throw Bad("madeBy") },
                    e.TryGetProperty("network", out _) ? Text(e, "network", 200) : null, systems, needs, petals, size, url, hash));
            }
            return (serial, list);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or DecoderFallbackException) { throw Bad(ex is JsonException ? "JSON" : ex.GetType().Name); }
    }

    // ---------- one plugin ----------

    public enum Here { New, NotForThisSystem, UpToDate, Update, Newer, FromFile, Changed }

    /// <summary>What this computer has of it. A lower version is never an update, whatever the list says.</summary>
    public static Here StateOf(Listed p, IReadOnlyList<Plugins.Installed>? installed = null)
    {
        if ((installed ?? Plugins.All()).FirstOrDefault(i => i.Id == p.Id) is not { } have) return p.ForThisSystem ? Here.New : Here.NotForThisSystem;
        if (!p.ForThisSystem) return Here.UpToDate;
        if (have.State is Plugins.State.Changed or Plugins.State.Broken) return Here.Changed;
        if (have.From == null) return Here.FromFile;
        return VersionOf(have.Manifest?.Version) is not { } v ? Here.Changed : p.Version > v ? Here.Update : p.Version < v ? Here.Newer : Here.UpToDate;
    }

    /// <summary>The update for an installed plugin that the list from last time already named; no request.</summary>
    public static Listed? UpdateFor(Plugins.Installed have) =>
        have.From != null && Last?.Plugins.FirstOrDefault(p => p.Id == have.Id) is { } p && StateOf(p, [have]) == Here.Update ? p : null;

    /// <summary>It came from the catalogue, which doesn't list it any more: taken out, perhaps for a reason.</summary>
    public static bool Withdrawn(Plugins.Installed have) => have.From != null && Last is { Plugins.Count: > 0 } l && l.Plugins.All(p => p.Id != have.Id);

    /// <summary>Fetch it, check it against the list and lay it out for the card; the caller shows that and calls Accept on a yes.</summary>
    public static async Task<Plugins.Staged> Get(Listed p, Action<double>? progress = null, CancellationToken ct = default)
    {
        if (!Allowed) throw new InvalidOperationException(L.En("The catalogue asks GitHub: it needs your yes first"));
        var from = Where();
        if (from.Problem != null || !p.Url.StartsWith(from.Base, StringComparison.Ordinal)) throw new InvalidOperationException(from.Problem ?? "url");
        if (StateOf(p) == Here.NotForThisSystem) throw new ArgumentException(L.En("{0} isn't made for this system", p.Name));
        if (StateOf(p) == Here.Newer) throw new ArgumentException(L.En("You have a newer {0} than the catalogue", p.Name));
        // in the settings folder: in a shared /tmp someone else could swap the file after it was checked
        var dir = Path.Combine(Plugins.Folder, $".get-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var zip = Path.Combine(dir, p.Id + ".zip");
            await using (var f = new FileStream(zip, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                await Download(new Uri(p.Url), f, p.Size, progress, ct);
                f.Position = 0;
                if (f.Length != p.Size || System.Convert.ToHexString(await SHA256.HashDataAsync(f, ct)).ToLowerInvariant() != p.Sha256)
                    throw new InvalidDataException(L.En("What GitHub sent isn't the plugin the catalogue describes: thrown away"));
            }
            var staged = await Task.Run(() => Plugins.Stage(zip), ct);
            var m = staged.Manifest;
            // the list is what the user chose from: the package has to be that plugin, by its own account
            if (m.Id != p.Id || m.Version != p.Version.ToString() || m.Name != p.Name || m.Author != p.Author || m.Licence != p.Licence || (m.Network ?? "") != (p.Network ?? ""))
            {
                staged.Dispose();
                throw new InvalidDataException(L.En("What GitHub sent isn't the plugin the catalogue describes: thrown away"));
            }
            staged.From = from.Test ? p.Ours ? "test" : "test-other" : p.Ours ? "convertino" : "other";
            return staged;
        }
        finally { try { Directory.Delete(dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("plugin catalogue cleanup", ex); } }
    }

    /// <summary>One GET of exactly this address: no redirects, no cookies, no more bytes than expected, no endless silence.</summary>
    static async Task Download(Uri url, Stream to, long cap, Action<double>? progress, CancellationToken ct)
    {
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = Quiet, UseProxy = !url.IsLoopback };
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"Convertino/{Cli.Version}");
        using var still = CancellationTokenSource.CreateLinkedTokenSource(ct);
        still.CancelAfter(Quiet);
        try
        {
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, still.Token);
            if (resp.StatusCode != HttpStatusCode.OK) throw new IOException(L.En("{0} answered {1} instead of the file", url.Host, (int)resp.StatusCode));
            if (resp.Content.Headers.ContentLength > cap) throw new InvalidDataException(L.En("{0} sent more than expected: stopped", url.Host));
            await using var from = await resp.Content.ReadAsStreamAsync(still.Token);
            var buf = new byte[1 << 16];
            long got = 0;
            for (int n; (n = await from.ReadAsync(buf, still.Token)) > 0;)
            {
                still.CancelAfter(Quiet);
                if ((got += n) > cap) throw new InvalidDataException(L.En("{0} sent more than expected: stopped", url.Host));
                await to.WriteAsync(buf.AsMemory(0, n), ct);
                progress?.Invoke((double)got / cap);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException(L.En("{0} didn't answer: is this computer online?", url.Host)); }
        catch (HttpRequestException ex)
        {
            Log.Info($"plugin catalogue: {url} {ex.Message}");
            throw new IOException(L.En("{0} didn't answer: is this computer online?", url.Host));
        }
    }

    // ---------- command line ----------

    static bool Yes(string[] a, TextWriter o, string question)
    {
        if (a.Contains("--yes")) return true;
        if (Console.IsInputRedirected) { o.WriteLine("nothing done: add --yes to agree"); return false; }
        o.Write($"{question} Type yes: ");
        o.Flush();
        return Console.ReadLine()?.Trim().ToLowerInvariant() == "yes";
    }

    /// <summary>The list for the command line, after the same question as in the panel; null = there's none.</summary>
    static async Task<View?> Open(string[] a, TextWriter o)
    {
        if (!Offered) { o.WriteLine("this copy of Convertino comes without the plugin catalogue"); return null; }
        if (Where().Problem is { } wrong) { o.WriteLine($"error: {wrong}"); return null; }
        if (TestNote is { } t) o.WriteLine(t);
        if (!Allowed)
        {
            o.WriteLine(AskText);
            if (!Yes(a, o, "Ask GitHub for the list?")) return null;
            Allow();
        }
        var v = await Load(refresh: true);
        if (v.Problem != null) o.WriteLine(v.Plugins.Count > 0 ? $"{v.Problem}\nthis is the list from {v.Fetched.ToLocalTime():yyyy-MM-dd HH:mm}" : $"error: {v.Problem}");
        return v.Problem != null && v.Plugins.Count == 0 ? null : v;
    }

    static string Requires(Listed p) => p.Needs.Count == 0 ? "needs nothing else"
        : $"needs {string.Join(", ", p.Needs)}{(Plugins.Missing(p.Needs) is { Count: > 0 } m ? $" (missing here: {string.Join(", ", m)})" : "")}";

    internal static async Task<int> SearchCommand(string[] a, TextWriter o)
    {
        if (await Open(a, o) is not { } v) return 1;
        var found = Search(v.Plugins, string.Join(' ', a.Skip(1).Where(x => !x.StartsWith("--"))));
        if (found.Count == 0) o.WriteLine("nothing in the catalogue matches");
        var installed = Plugins.All();
        foreach (var p in found)
        {
            var state = StateOf(p, installed) switch
            {
                Here.NotForThisSystem => "   [not for this system]", Here.UpToDate => "   [installed]", Here.Newer => "   [installed, newer]", Here.FromFile => "   [you have one from a file]",
                Here.Changed => "   [installed, but its files changed]", Here.Update => $"   [update: you have {installed.First(i => i.Id == p.Id).Manifest!.Version}]", _ => "",
            };
            o.WriteLine($"{p.Id} {p.Version}{state}\n    {p.Name}: {p.Description}\n    by {p.Author}, {(p.Ours ? "made by the Convertino project" : "not by the Convertino project")} · {p.Licence} · {Paths.HumanSize(p.Size)} · {string.Join(", ", p.Systems)} · {Requires(p)}{(p.Network != null ? $"\n    goes online: {p.Network}" : "")}");
        }
        return 0;
    }

    /// <summary><c>plugin install &lt;id&gt;</c>: null when there's no such id.</summary>
    internal static async Task<(int Code, Plugins.Staged? Staged)> InstallCommand(string id, string[] a, TextWriter o)
    {
        if (await Open(a, o) is not { } v) return (1, null);
        if (v.Plugins.FirstOrDefault(p => p.Id == id) is not { } p) { o.WriteLine($"no plugin called {id} in the catalogue, and no such file or folder here"); return (2, null); }
        if (StateOf(p) == Here.UpToDate) { o.WriteLine($"{p.Name} {p.Version} is already installed"); return (0, null); }
        o.WriteLine($"{Requires(p)}; fetching {p.Url}");
        return (0, await Get(p));
    }

    internal static async Task<int> UpdateCommand(string[] a, TextWriter o, Func<Plugins.Staged, bool> ask)
    {
        var only = a.Skip(1).FirstOrDefault(x => !x.StartsWith("--"));
        if (only != null && Plugins.All().All(p => p.Id != only)) { o.WriteLine($"no plugin called {only}"); return 2; }
        if (Plugins.All().All(p => p.From == null)) { o.WriteLine("nothing here came from the catalogue"); return 0; }
        if (await Open(a, o) is not { } v) return 1;
        int fine = 0, left = 0, wrong = 0, done = 0;
        foreach (var have in Plugins.All().Where(p => only == null ? p.From != null : p.Id == only))
        {
            if (have.From == null) { o.WriteLine($"{have.Id} came from a file or folder of yours, not from the catalogue: there are no updates for it"); wrong++; continue; }
            if (v.Plugins.FirstOrDefault(p => p.Id == have.Id) is not { } p) { o.WriteLine($"{have.Id} isn't in the catalogue any more: look whether you still trust it"); if (only != null) wrong++; continue; }
            switch (StateOf(p, [have]))
            {
                case Here.Changed:
                    o.WriteLine($"{have.Id}: its files changed on this computer, so it's off and wasn't updated. Look at it (convertino plugin review {have.Id}) or put {p.Version} in its place (convertino plugin install {have.Id})");
                    wrong++;
                    break;
                case Here.Update:
                    try
                    {
                        using var s = await Get(p);
                        if (ask(s)) done++; else left++;
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException or UnauthorizedAccessException) { Log.Error("plugin update", ex); o.WriteLine($"{have.Id} wasn't updated: {ex.Message}"); wrong++; }
                    o.WriteLine();
                    break;
                default: fine++; break;
            }
        }
        if (v.Problem != null) o.WriteLine("couldn't look for updates: there may be newer versions than in this list");
        else if (fine > 0 && done + left + wrong == 0) o.WriteLine(only == null ? "all plugins from the catalogue are up to date" : $"{only} is up to date");
        else if (fine > 0) o.WriteLine($"up to date: {fine}");
        return left + wrong > 0 || v.Problem != null ? 1 : 0;
    }

    /// <summary>For tools/plugins-index.py and CI: does the app itself accept this index as the real one?</summary>
    internal static int CheckCommand(string file, TextWriter o)
    {
        try
        {
            if (new FileInfo(file).Length > MaxIndex) throw new InvalidDataException("too big");
            var (serial, plugins) = Read(File.ReadAllBytes(file), Home);
            o.WriteLine($"sound: serial {serial}, {plugins.Count} plugins");
            return 0;
        }
        catch (InvalidDataException ex) { o.WriteLine($"error: {ex.Message}"); return 1; }
    }
}
