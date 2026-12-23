using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ImageMagick;

namespace Convertino.Services;

public enum NameCase { Keep, Lower, Upper, Title, Sentence }

public enum RenameOrder { Given, Name, Date }

/// <summary>What a batch rename does to the names. The pattern makes the name without its extension, which is always kept.</summary>
public sealed record RenameSpec
{
    /// <summary>Text with {name} {n} {n:3} {taken} {modified} {taken:yyyy-MM} {ext} {folder}.</summary>
    public string Pattern { get; init; } = "{name}";
    public int Start { get; init; } = 1;
    public int Step { get; init; } = 1;
    /// <summary>Digits of a plain {n}: 0 = as many as the last number needs.</summary>
    public int Digits { get; init; }
    public string Find { get; init; } = "";
    public string Replace { get; init; } = "";
    public bool MatchCase { get; init; }
    public NameCase Case { get; init; }
    /// <summary>Case of the extension; only Keep, Lower and Upper mean something.</summary>
    public NameCase ExtCase { get; init; }
    /// <summary>The order the counter goes in.</summary>
    public RenameOrder Order { get; init; }
}

/// <summary>One line of the before / after list.</summary>
public sealed record RenameRow(string Path, string NewName, string? Problem)
{
    public string OldName => System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Path));
    public string Target => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.TrimEndingDirectorySeparator(Path))!, NewName);
    public bool Changes => !string.Equals(OldName, NewName, StringComparison.Ordinal);
}

/// <summary>
/// Batch rename: the one tool that touches originals, and only their names. Nothing is renamed while a line has a problem
/// (a name that's taken, two files getting one name, a character the system refuses). The rename goes in two steps, every
/// file to a private name and from there to its new one, so names can be swapped; if any step fails, all of it is taken
/// back. What was done is written down first (rename.json beside the settings), for Undo and for a crash half-way.
/// </summary>
public static partial class Renames
{
    public const int MaxFiles = 10_000;

    // ---------- plan ----------

    [GeneratedRegex(@"\{(name|n|taken|modified|ext|folder)(?::([^{}]*))?\}", RegexOptions.IgnoreCase)]
    private static partial Regex Token();

    static readonly StringComparer NameCmp = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    // macOS treats é and e + accent as one name; harmless elsewhere
    static string Key(string path) => path.Normalize(NormalizationForm.FormC);

    static readonly Dictionary<string, (DateTime Stamp, DateTime? Taken)> TakenCache = [];

    /// <summary>When the picture was taken (EXIF), or null. Reads the header only, and remembers it.</summary>
    public static DateTime? Taken(string path)
    {
        try
        {
            if (Kinds.Of(path) != Kind.Image || Kinds.Ext(path) is "svg" or "ico" or "bmp" or "xcf") return null;
            var stamp = File.GetLastWriteTimeUtc(path);
            lock (TakenCache)
                if (TakenCache.TryGetValue(path, out var hit) && hit.Stamp == stamp) return hit.Taken;
            DateTime? taken = null;
            try
            {
                using var img = new MagickImage();
                img.Ping(path);
                var exif = img.GetExifProfile();
                foreach (var tag in new[] { ExifTag.DateTimeOriginal, ExifTag.DateTimeDigitized, ExifTag.DateTime })
                    if (exif?.GetValue(tag)?.Value is { } s && DateTime.TryParseExact(s.Trim('\0', ' '), "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Year > 1900)
                    {
                        taken = d;
                        break;
                    }
            }
            catch (MagickException) { }
            lock (TakenCache) TakenCache[path] = (stamp, taken);
            return taken;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    static DateTime Modified(string path) => Directory.Exists(path) ? Directory.GetLastWriteTime(path) : File.GetLastWriteTime(path);

    /// <summary>"photo.tar.gz" → ("photo", ".tar.gz"); a folder has no extension.</summary>
    static (string Stem, string Ext) SplitName(string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        if (Directory.Exists(path)) return (name, "");
        var ext = Path.GetExtension(name);
        var stem = name[..^ext.Length];
        if (stem.Length == 0) return (name, ""); // ".gitignore" is all name
        if (stem.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) && stem.Length > 4) { ext = stem[^4..] + ext; stem = stem[..^4]; }
        return (stem, ext);
    }

    static string Cased(string s, NameCase c)
    {
        var ci = CultureInfo.InvariantCulture; // a Turkish desktop shouldn't turn IMG into ımg
        switch (c)
        {
            case NameCase.Lower: return s.ToLower(ci);
            case NameCase.Upper: return s.ToUpper(ci);
            case NameCase.Title:
            {
                var sb = new StringBuilder(s.Length);
                bool start = true;
                foreach (var ch in s)
                {
                    sb.Append(start ? char.ToUpper(ch, ci) : char.ToLower(ch, ci));
                    start = !char.IsLetterOrDigit(ch) && ch is not ('\'' or '’');
                }
                return sb.ToString();
            }
            case NameCase.Sentence:
            {
                s = s.ToLower(ci);
                int at = 0;
                while (at < s.Length && !char.IsLetter(s[at])) at++;
                return at < s.Length ? s[..at] + char.ToUpper(s[at], ci) + s[(at + 1)..] : s;
            }
            default: return s;
        }
    }

    /// <summary>The new name of every file, in counter order, each with what's wrong with it (null: fine).</summary>
    public static List<RenameRow> Plan(IReadOnlyList<string> files, RenameSpec spec, CancellationToken ct = default)
    {
        var paths = files.Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f))).DistinctBy(Key, NameCmp).Take(MaxFiles + 1).ToList(); // one more, to say so instead of leaving some out quietly
        bool Uses(string token) => spec.Pattern.Contains("{" + token, StringComparison.OrdinalIgnoreCase);
        var taken = new Dictionary<string, DateTime?>();
        if (Uses("taken") || spec.Order == RenameOrder.Date)
            foreach (var p in paths) { ct.ThrowIfCancellationRequested(); taken[p] = Taken(p); }
        DateTime TakenOr(string p) => taken.GetValueOrDefault(p) ?? Modified(p);

        paths = spec.Order switch
        {
            RenameOrder.Name => [.. paths.OrderBy(p => Path.GetFileName(p), Docs.NaturalOrder.Instance).ThenBy(p => p, StringComparer.Ordinal)],
            RenameOrder.Date => [.. paths.OrderBy(TakenOr).ThenBy(p => Path.GetFileName(p), Docs.NaturalOrder.Instance)],
            _ => paths,
        };

        long last = spec.Start + (long)spec.Step * Math.Max(0, paths.Count - 1);
        int auto = Math.Max(Math.Abs(last).ToString(CultureInfo.InvariantCulture).Length, Math.Abs((long)spec.Start).ToString(CultureInfo.InvariantCulture).Length);
        var rows = new List<RenameRow>(paths.Count);
        for (int i = 0; i < paths.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var p = paths[i];
            if (i == MaxFiles) { rows.Add(new(p, Path.GetFileName(p), L.T("{0:N0} files at most in one go", MaxFiles))); continue; }
            if (!File.Exists(p) && !Directory.Exists(p)) { rows.Add(new(p, Path.GetFileName(p), L.T("it isn't there any more"))); continue; }
            if (Path.GetDirectoryName(p) is not { Length: > 0 }) { rows.Add(new(p, p, L.T("a whole drive can't be renamed"))); continue; }
            var (stem, ext) = SplitName(p);
            long n = spec.Start + (long)spec.Step * i;
            string? bad = null;
            string Date(DateTime d, string format)
            {
                try { return d.ToString(format.Length == 0 ? "yyyy-MM-dd" : format.Length == 1 ? "%" + format : format, CultureInfo.InvariantCulture); }
                catch (FormatException) { bad = L.T("\"{0}\" isn't a date format", format); return ""; }
            }
            // find / replace works on the old name, before the pattern puts dates and numbers around it
            if (spec.Find.Length > 0) stem = stem.Replace(spec.Find, spec.Replace, spec.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
            var name = Token().Replace(spec.Pattern, m =>
            {
                string arg = m.Groups[2].Value;
                switch (m.Groups[1].Value.ToLowerInvariant())
                {
                    case "name": return stem;
                    case "n":
                        int digits = int.TryParse(arg, NumberStyles.None, CultureInfo.InvariantCulture, out var w) ? Math.Clamp(w, 1, 12) : spec.Digits > 0 ? Math.Min(spec.Digits, 12) : auto;
                        return n.ToString("D" + digits, CultureInfo.InvariantCulture);
                    case "taken": return Date(TakenOr(p), arg);
                    case "modified": return Date(Modified(p), arg);
                    case "ext": return ext.TrimStart('.');
                    default: return Path.GetFileName(Path.GetDirectoryName(p)) ?? "";
                }
            });
            name = Cased(name, spec.Case).Trim();
            var newName = name + spec.ExtCase switch { NameCase.Lower => ext.ToLowerInvariant(), NameCase.Upper => ext.ToUpperInvariant(), _ => ext };
            rows.Add(new(p, newName, bad ?? (name.Length == 0 ? L.T("the name is empty") : BadName(newName))));
        }

        // names that meet: with each other, or with something that stays where it is
        var moving = rows.Select(r => Key(r.Path)).ToHashSet(NameCmp);
        var twice = rows.GroupBy(r => Key(r.Target), NameCmp).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(NameCmp);
        var folders = rows.Where(r => r.Changes && Directory.Exists(r.Path)).Select(r => Key(r.Path) + Path.DirectorySeparatorChar).ToList();
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.Problem != null) continue;
            string target = Key(r.Target);
            string? why = twice.Contains(target) ? L.T("two files would get this name")
                : r.Changes && !moving.Contains(target) && (File.Exists(r.Target) || Directory.Exists(r.Target)) ? L.T("there's already a file with this name")
                : folders.Any(d => Key(r.Path).StartsWith(d, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)) ? L.T("it's inside a folder that is being renamed too")
                : null;
            if (why != null) rows[i] = r with { Problem = why };
        }
        return rows;
    }

    static readonly HashSet<string> Devices = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>The rules of all three systems at once: the files may travel to another one.</summary>
    static string? BadName(string name)
    {
        foreach (var ch in name)
            if (ch < 0x20 || ch == 0x7f || ch is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*')
                return ch < 0x20 || ch == 0x7f ? L.T("a name can't have control characters") : L.T("a name can't have {0} in it", ch);
        if (name is "." or ".." || name.EndsWith('.') || name.EndsWith(' ')) return L.T("a name can't end with a dot or a space");
        if (Devices.Contains(name.Split('.')[0].TrimEnd())) return L.T("Windows keeps this name for itself");
        if (name.Length > 255 || Encoding.UTF8.GetByteCount(name) > 255) return L.T("the name is too long");
        return null;
    }

    // ---------- do ----------

    sealed class Move
    {
        public string From { get; set; } = "";
        public string Temp { get; set; } = "";
        public string To { get; set; } = "";
        /// <summary>What the file was like, to know it again before an undo.</summary>
        public string Mark { get; set; } = "";
    }

    /// <summary>Size and time, and on Windows the file's number on its drive: that one survives an edit.</summary>
    static string Marked(string p)
    {
        try
        {
            if (Directory.Exists(p)) return "dir";
            var f = new FileInfo(p);
            return $"{f.Length}-{f.LastWriteTimeUtc.Ticks}|{FileNumber(p)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>Is the file under the new name still the one that was renamed, and not another that came there since?</summary>
    static bool Still(Move m)
    {
        if (!Exists(m.To)) return false;
        string now = Marked(m.To);
        if (m.Mark == now) return true;
        string[] a = m.Mark.Split('|'), b = now.Split('|');
        return a.Length == 2 && b.Length == 2 && (a[0] == b[0] || a[1].Length > 0 && a[1] == b[1]);
    }

    static string FileNumber(string p)
    {
        if (!OperatingSystem.IsWindows()) return "";
        using var h = File.OpenHandle(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return GetFileInformationByHandle(h, out var i) ? $"{i.Volume:x}-{i.IndexHigh:x}-{i.IndexLow:x}" : "";
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct HandleInfo { public uint Attributes; public long Created, Accessed, Written; public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow; }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle, out HandleInfo info);

    sealed class Journal
    {
        /// <summary>False while the rename is going on: found like that later, it was cut short.</summary>
        public bool Done { get; set; }
        /// <summary>1: some are under private names, the rest hasn't moved. 2: whatever isn't under a private name has its new one.</summary>
        public int Step { get; set; } = 1;
        public DateTime When { get; set; }
        public List<Move> Moves { get; set; } = [];
        /// <summary>Everything is known to be back under its old name.</summary>
        [System.Text.Json.Serialization.JsonIgnore] public bool AllBack { get; set; }
        /// <summary>Where it is kept, if not in rename.json.</summary>
        [System.Text.Json.Serialization.JsonIgnore] public string? File { get; set; }
    }

    public static string JournalPath => Path.Combine(Paths.AppData, "rename.json");

    /// <summary>For the self-test: fail at this move of the second step.</summary>
    internal static int FailAt { get; set; } = -1;

    static void Write(Journal j)
    {
        var path = j.File ?? JournalPath;
        var tmp = path + ".tmp";
        using (var f = File.Create(tmp))
        {
            JsonSerializer.Serialize(f, j);
            f.Flush(true);
        }
        System.IO.File.Move(tmp, path, true);
    }

    static Journal? Read()
    {
        try { return ReadFrom(JournalPath); }
        catch (Exception ex) { Log.Error("rename journal", ex); return null; }
    }

    static Journal? ReadFrom(string path) => File.Exists(path) ? JsonSerializer.Deserialize<Journal>(File.ReadAllText(path)) : null;

    /// <summary>The drive or share the files are on isn't there now: "no such file" means nothing until it is.</summary>
    sealed class Away() : IOException(L.En("The drive or folder with these files isn't there right now"));

    static void Reachable(Journal j)
    {
        foreach (var dir in j.Moves.Select(m => Path.GetDirectoryName(m.From)!).Distinct(NameCmp))
            if (!Directory.Exists(dir)) throw new Away();
    }

    static FileStream Lock()
    {
        try { return new FileStream(JournalPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new InvalidOperationException(L.En("Another rename is still running")); }
    }

    static bool Exists(string p) => File.Exists(p) || Directory.Exists(p);

    /// <summary>Rename one file or folder within its folder; never onto something that's there.</summary>
    static void Shift(string from, string to)
    {
        if (Exists(to)) throw new IOException(L.En("There's already a file called {0}", Path.GetFileName(to)));
        if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to, overwrite: false);
    }

    /// <summary>Every move or none of them: From → Temp for all, then Temp → To; on a failure each one goes back where it was.</summary>
    static void Carry(Journal j)
    {
        try
        {
            foreach (var m in j.Moves) Shift(m.From, m.Temp);
            j.Step = 2;
            Write(j);
            for (int i = 0; i < j.Moves.Count; i++)
            {
                if (i == FailAt) throw new IOException("test failure");
                Shift(j.Moves[i].Temp, j.Moves[i].To);
            }
        }
        catch
        {
            try { Back(j); } catch (Exception ex) { Log.Error("rename back", ex); }
            throw;
        }
    }

    /// <summary>Everything back to its old name. The step written down says where each one is, so this too can be cut short and taken up again.</summary>
    static void Back(Journal j)
    {
        Reachable(j);
        if (j.Step == 2)
        {
            // off the new names first: they can be old names of others
            foreach (var m in j.Moves) if (!Exists(m.Temp) && Exists(m.To)) Shift(m.To, m.Temp);
            Reachable(j); // gone half-way through? then what was passed over wasn't looked at
            j.Step = 1;
            Write(j);
        }
        Exception? stuck = null;
        foreach (var m in j.Moves)
            if (Exists(m.Temp))
                try { Shift(m.Temp, m.From); } catch (Exception ex) { stuck = ex; Log.Error("rename back", ex); }
        if (stuck != null) throw new IOException(L.En("An interrupted rename couldn't be put back: see {0}", JournalPath), stuck);
        Reachable(j);
        j.AllBack = true;
    }

    static Move Between(string from, string to) => new()
    {
        From = from, To = to, Mark = Marked(from), Temp = Path.Combine(Path.GetDirectoryName(from)!, $".convertino-{Guid.NewGuid():N}.tmp"),
    };

    /// <summary>Rename by a plan (made now, or it may be out of date). Returns how many names changed; throws, with everything as it was, when it can't.</summary>
    public static int Apply(IReadOnlyList<RenameRow> plan)
    {
        if (plan.FirstOrDefault(r => r.Problem != null) is { } bad)
            throw new InvalidOperationException($"{bad.OldName}: {bad.Problem}");
        var moves = plan.Where(r => r.Changes).Select(r => Between(r.Path, r.Target)).ToList();
        if (moves.Count == 0) return 0;
        using var gate = Lock();
        RecoverLocked();
        Reachable(new Journal { Moves = moves });
        var before = File.Exists(JournalPath) ? File.ReadAllBytes(JournalPath) : null;
        var journal = new Journal { When = DateTime.Now, Moves = moves };
        Write(journal); // no journal, no rename: throws before anything is touched
        try { Carry(journal); }
        catch
        {
            // all back in place: the rename before this one can still be undone. If something is stuck half-way, or its drive went away, keep the notes
            if (journal.AllBack)
            {
                if (before != null) File.WriteAllBytes(JournalPath, before); else File.Delete(JournalPath);
            }
            throw;
        }
        journal.Done = true;
        Write(journal);
        Shelf.Renamed(moves.Select(m => (m.From, m.To)));
        Log.Info($"renamed {moves.Count} in {Path.GetDirectoryName(moves[0].From)}");
        return moves.Count;
    }

    /// <summary>The last rename that can still be taken back: how many files, when and one of the new names; null if there's none.</summary>
    public static (int Count, DateTime When, string Sample)? Last()
    {
        var j = Read();
        if (j is not { Done: true }) return null;
        var left = j.Moves.Where(Still).ToList();
        return left.Count == 0 ? null : (left.Count, j.When, Path.GetFileName(left[0].To));
    }

    /// <summary>The last rename as new path → old path, to follow files through an undo.</summary>
    public static Dictionary<string, string> Moved()
    {
        var map = new Dictionary<string, string>(NameCmp);
        if (Read() is { Done: true } j) foreach (var m in j.Moves) map[m.To] = m.From;
        return map;
    }

    /// <summary>Give the last renamed files their old names back. Files deleted or renamed since are passed over; an old name taken by something else stops all of it.</summary>
    public static (int Back, int Gone) Undo()
    {
        using var gate = Lock();
        RecoverLocked();
        var j = Read();
        if (j is not { Done: true }) throw new InvalidOperationException(L.En("There's no rename to undo"));
        var left = j.Moves.Where(Still).ToList();
        if (left.Count == 0) throw new InvalidOperationException(L.En("The renamed files aren't there any more"));
        var leaving = left.Select(m => Key(m.To)).ToHashSet(NameCmp);
        foreach (var m in left)
            if (Exists(m.From) && !leaving.Contains(Key(m.From)))
                throw new IOException(L.En("There's already a file called {0}", Path.GetFileName(m.From)));
        var back = left.Select(m => Between(m.To, m.From)).ToList();
        var undo = new Journal { When = j.When, Moves = back };
        Write(undo);
        try { Carry(undo); }
        catch { if (undo.AllBack) Write(j); throw; }
        File.Delete(JournalPath);
        Shelf.Renamed(back.Select(m => (m.From, m.To)));
        Log.Info($"rename undone: {back.Count}");
        return (back.Count, j.Moves.Count - left.Count);
    }

    /// <summary>A rename cut short (a crash, the power): files left under private names get their old ones back.</summary>
    public static void Recover()
    {
        try
        {
            if (Waiting().Length == 0 && (!File.Exists(JournalPath) || Read() is not { Done: false })) return;
            using var gate = Lock();
            RecoverLocked();
        }
        catch (Exception ex) { Log.Error("rename recover", ex); }
    }

    static void RecoverLocked()
    {
        foreach (var w in Waiting())
            try
            {
                if (ReadFrom(w) is { } old) { old.File = w; Back(old); Log.Info($"recovered an interrupted rename of {old.Moves.Count}"); }
                File.Delete(w);
            }
            catch (Away) { } // still not there
            catch (Exception ex) { Log.Error("rename recover", ex); }

        Journal? j;
        try { j = ReadFrom(JournalPath); }
        catch (JsonException ex) { Log.Error("rename journal", ex); File.Move(JournalPath, JournalPath + ".damaged", true); return; }
        if (j is not { Done: false }) return;
        try { Back(j); }
        catch (Away)
        {
            // the notes wait under a name of their own until the drive is back; other renames go on meanwhile
            Write(j);
            File.Move(JournalPath, Path.Combine(Paths.AppData, $"rename-waiting-{Guid.NewGuid():N}.json"));
            Log.Info("an interrupted rename waits for its drive");
            return;
        }
        File.Delete(JournalPath);
        Log.Info($"recovered an interrupted rename of {j.Moves.Count}");
    }

    static string[] Waiting() => Directory.Exists(Paths.AppData) ? Directory.GetFiles(Paths.AppData, "rename-waiting-*.json") : [];

    // ---------- command line ----------

    internal const string Usage = """
        usage: convertino rename <files…> [--pattern "{taken}_{n:3}"] [--find <text> --replace <text>] [--match-case]
                                 [--case keep|lower|upper|title|sentence] [--ext-case keep|lower|upper]
                                 [--start 1] [--step 1] [--order given|name|date] [--apply]
               convertino rename --undo
        {name} {n} {n:3} {taken} {modified} {taken:yyyy-MM-dd} {ext} {folder}; the extension is kept. Without --apply it only shows the new names.
        """;

    public static int Command(string[] a, TextWriter o)
    {
        if (a is ["--undo"])
        {
            var (back, gone) = Undo();
            o.WriteLine($"{back} renamed back" + (gone > 0 ? $", {gone} not there any more" : ""));
            return 0;
        }
        var spec = new RenameSpec();
        var files = new List<string>();
        bool apply = false;
        for (int i = 0; i < a.Length; i++)
        {
            string Next() => i + 1 < a.Length ? a[++i] : throw new ArgumentException($"{a[i]} needs a value");
            T Pick<T>() where T : struct, Enum => Next() is var v && !v.Any(char.IsDigit) && Enum.TryParse<T>(v, true, out var e) ? e : throw new ArgumentException($"\"{v}\" isn't one of {string.Join(", ", Enum.GetNames<T>()).ToLowerInvariant()}");
            int Number() => Next() is var v && int.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : throw new ArgumentException($"\"{v}\" isn't a number");
            switch (a[i])
            {
                case "--pattern": spec = spec with { Pattern = Next() }; break;
                case "--find": spec = spec with { Find = Next() }; break;
                case "--replace": spec = spec with { Replace = Next() }; break;
                case "--match-case": spec = spec with { MatchCase = true }; break;
                case "--case": spec = spec with { Case = Pick<NameCase>() }; break;
                case "--ext-case": spec = spec with { ExtCase = Pick<NameCase>() }; break;
                case "--start": spec = spec with { Start = Number() }; break;
                case "--step": spec = spec with { Step = Number() }; break;
                case "--order": spec = spec with { Order = Pick<RenameOrder>() }; break;
                case "--apply": apply = true; break;
                case var f when f.StartsWith("--"): o.WriteLine($"unknown option {f}"); o.WriteLine(Usage); return 2;
                case var f: files.Add(f); break;
            }
        }
        if (files.Count == 0) { o.WriteLine(Usage); return 2; }
        Recover();
        var plan = Plan(files, spec);
        foreach (var r in plan) o.WriteLine($"{r.OldName}  →  {r.NewName}{(r.Problem != null ? $"   [{r.Problem}]" : r.Changes ? "" : "   (same)")}");
        int bad = plan.Count(r => r.Problem != null);
        if (bad > 0) { o.WriteLine($"{bad} can't be renamed, so nothing was"); return 1; }
        if (!apply) { o.WriteLine("nothing renamed yet: add --apply"); return 0; }
        o.WriteLine($"{Apply(plan)} renamed; take it back with: convertino rename --undo");
        return 0;
    }

    /// <summary>What the crash and rollback paths do, on files made for it in <paramref name="dir"/>. Development only.</summary>
    public static int SelfTest(string dir, TextWriter o)
    {
        int bad = 0;
        void Check(string what, bool ok) { o.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) bad++; }
        dir = Path.Combine(Path.GetFullPath(dir), "rename-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        string P(string n) => Path.Combine(dir, n);
        string All() => string.Join(" ", Directory.EnumerateFileSystemEntries(dir).Select(p => Path.GetFileName(p) + "=" + (File.Exists(p) ? File.ReadAllText(p) : "dir")).Order(StringComparer.Ordinal));
        foreach (var n in new[] { "1", "2", "3" }) File.WriteAllText(P(n + ".txt"), n);
        var start = All();
        RenameRow R(string from, string to) => new(P(from), to, null);

        Apply([R("1.txt", "2.txt"), R("2.txt", "3.txt"), R("3.txt", "1.txt")]);
        Check("names swapped in a circle", All() == "1.txt=3 2.txt=1 3.txt=2");
        Undo();
        Check("undo of the circle", All() == start);

        FailAt = 1;
        try { Apply([R("1.txt", "2.txt"), R("2.txt", "3.txt"), R("3.txt", "1.txt")]); Check("failure is reported", false); }
        catch (IOException) { Check("failure is reported", true); }
        finally { FailAt = -1; }
        Check("a failed rename leaves every name as it was", All() == start);
        Check("and nothing to undo", Last() == null);

        // killed half-way: one at its new name, one under a private name, one untouched
        foreach (var (stage, label) in new[] { (0, "first step"), (1, "second step") })
        {
            var moves = new List<Move> { Between(P("1.txt"), P("2.txt")), Between(P("2.txt"), P("3.txt")), Between(P("3.txt"), P("4.txt")) };
            Write(new Journal { When = DateTime.Now, Moves = moves });
            foreach (var m in moves.Take(stage == 0 ? 2 : 3)) Shift(m.From, m.Temp);
            if (stage == 1)
            {
                Write(new Journal { When = DateTime.Now, Moves = moves, Step = 2 });
                foreach (var m in moves.Take(2)) Shift(m.Temp, m.To);
            }
            Recover();
            Check($"recovered after a crash in the {label}", All() == start && !File.Exists(JournalPath));
        }

        Directory.CreateDirectory(P("folder"));
        Apply([R("folder", "FOLDER"), R("1.txt", "ONE.txt")]);
        Check("folder and letter case", All() == "2.txt=2 3.txt=3 FOLDER=dir ONE.txt=1");
        File.WriteAllText(P("1.txt"), "new");
        try { Undo(); Check("undo stops when an old name is taken", false); }
        catch (IOException) { Check("undo stops when an old name is taken", All() == "1.txt=new 2.txt=2 3.txt=3 FOLDER=dir ONE.txt=1"); }
        File.Delete(P("1.txt"));
        Undo();
        Check("undo works once it's free", All() == "1.txt=1 2.txt=2 3.txt=3 folder=dir");

        Apply([R("1.txt", "a.txt"), R("2.txt", "b.txt")]);
        File.Delete(P("a.txt"));
        Check("undo passes over files that are gone", Undo() == (1, 1) && All() == "2.txt=2 3.txt=3 folder=dir");
        Directory.Delete(dir, true);
        return bad == 0 ? 0 : 1;
    }
}
