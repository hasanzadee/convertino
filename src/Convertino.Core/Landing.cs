using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Convertino;

/// <summary>
/// How a batch's results get to their folder, and how they are known again later. They are copied, not moved: a file made
/// there takes that folder's rights (its ACL, or its group on Linux), encryption and compression, as a petal's own does; one
/// moved in would keep those of our work folder. The name comes last, with a rename that never replaces anything.
/// </summary>
static class Landing
{
    public static bool Exists(string p) => File.Exists(p) || Directory.Exists(p) || IsLink(p);

    public static bool IsLink(string p)
    {
        try { return new FileInfo(p).LinkTarget != null || new DirectoryInfo(p).LinkTarget != null; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; } // can't tell: don't go in there
    }

    // ---------- copying ----------

    /// <summary>A copy of a file or folder under a new name that must be free. <paramref name="sure"/>: on the disk itself, also if the power goes.</summary>
    public static void Copy(string from, string to, bool sure, CancellationToken ct)
    {
        if (!Directory.Exists(from)) { CopyFile(from, to, sure, ct); return; }
        Directory.CreateDirectory(to);
        foreach (var e in Directory.EnumerateFileSystemEntries(from))
            if (!IsLink(e)) Copy(e, Path.Combine(to, Path.GetFileName(e)), sure, ct); // a link could point anywhere
    }

    static void CopyFile(string from, string to, bool sure, CancellationToken ct)
    {
        using (var i = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1))
        using (var o = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1))
        {
            var b = new byte[1 << 20];
            for (int n; (n = i.Read(b)) > 0;) { ct.ThrowIfCancellationRequested(); o.Write(b, 0, n); }
            if (sure) o.Flush(true);
        }
        // a petal that gave its result rights on purpose (a script stays executable)
        if (!OperatingSystem.IsWindows() && File.GetUnixFileMode(from) is var mode && mode != Usual.Value) File.SetUnixFileMode(to, mode);
    }

    /// <summary>What a new file gets here (the umask).</summary>
    static readonly Lazy<UnixFileMode> Usual = new(() =>
    {
        var f = Path.Combine(Paths.Temp, "mode-" + Guid.NewGuid().ToString("N")[..8]);
        try { File.WriteAllBytes(f, []); return File.GetUnixFileMode(f); }
        finally { try { File.Delete(f); } catch { } }
    });

    // ---------- knowing one again ----------

    /// <summary>
    /// What is in a file, or in every file of a folder with their names. Null when that can't be said: it's gone, can't be read, or
    /// has a link in it. Names and sizes alone would take somebody's edit for our own work.
    /// </summary>
    public static string? Print(string path)
    {
        try
        {
            if (IsLink(path)) return null;
            if (File.Exists(path)) return Of(path);
            if (!Directory.Exists(path)) return null;
            using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            return Folder(path, "", all) ? "d" + Convert.ToHexStringLower(all.GetHashAndReset()) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    static bool Folder(string dir, string at, IncrementalHash all)
    {
        foreach (var e in Directory.EnumerateFileSystemEntries(dir).Order(StringComparer.Ordinal))
        {
            if (IsLink(e)) return false;
            bool folder = Directory.Exists(e);
            var name = at + "/" + Path.GetFileName(e);
            all.AppendData(Encoding.UTF8.GetBytes((folder ? "d" : "f") + name + "\0" + (folder ? "" : Of(e)) + "\n"));
            if (folder && !Folder(e, name, all)) return false;
        }
        return true;
    }

    static string Of(string file)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var b = new byte[1 << 20];
        for (int n; (n = s.Read(b)) > 0;) sha.AppendData(b, 0, n);
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    /// <summary>When it was written; for a folder, the newest file in it (its own time says only when a name in it came or went). 0: can't tell.</summary>
    public static long TimeOf(string p)
    {
        try
        {
            if (!Directory.Exists(p)) return File.GetLastWriteTimeUtc(p).Ticks;
            long newest = 0;
            foreach (var e in Directory.EnumerateFileSystemEntries(p)) if (!IsLink(e)) newest = Math.Max(newest, TimeOf(e));
            return newest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>
    /// The same as it was made: the contents and the time, for a folder too, because the same petal run by hand gives the same
    /// contents. Two seconds more or less are the drive's doing; not so when it's to be deleted (<paramref name="exact"/>), unless the
    /// drive keeps whole seconds only.
    /// </summary>
    public static bool Is(string path, string print, long time, bool exact = false) =>
        print.Length > 0 && Exists(path) && TimeOf(path) is var now and not 0
        && (now == time || Math.Abs(now - time) <= 2 * TimeSpan.TicksPerSecond && (!exact || now % TimeSpan.TicksPerSecond == 0)) && Print(path) == print;

    // ---------- taking away ----------

    /// <summary>A file, a folder with everything in it, or a link itself, never what it points to.</summary>
    public static void Remove(string p)
    {
        for (int i = 0; ; i++)
            try
            {
                if (IsLink(p))
                {
                    if (OperatingSystem.IsWindows() && Directory.Exists(p)) Directory.Delete(p, false); else File.Delete(p);
                }
                else if (File.Exists(p)) File.Delete(p);
                else if (Directory.Exists(p)) Tree(p);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (i == 5) { Log.Error($"queue: remove {p}", ex); return; }
                Thread.Sleep(60); // a program that was just stopped can hold on for a moment
            }
    }

    static void Tree(string dir)
    {
        foreach (var e in Directory.EnumerateFileSystemEntries(dir).ToList())
            if (Directory.Exists(e) && !IsLink(e)) Tree(e);
            else if (OperatingSystem.IsWindows() && Directory.Exists(e)) Directory.Delete(e, false);
            else File.Delete(e);
        Directory.Delete(dir, false);
    }

    // ---------- the name ----------

    // tests: "link" and "reserve" are what file systems get that don't know the atomic rename
    static readonly string? Way = Environment.GetEnvironmentVariable("CONVERTINO_QUEUE_RENAME");

    /// <summary>
    /// Give a finished file or folder its name, in the same folder. False when the name is taken: looking first and renaming then
    /// would let two programs take the same one, and the later would wipe out the earlier's result.
    /// </summary>
    /// <param name="held">Told when an empty file of ours holds the name for a moment, before it's replaced.</param>
    public static bool Rename(string from, string to, Action? held = null)
    {
        if (OperatingSystem.IsWindows())
            for (int i = 0; ; i++)
                try
                {
                    if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to, overwrite: false);
                    return true;
                }
                catch (IOException) when (Exists(to) && Exists(from)) { return false; }
                catch (Exception ex) when (i < 5 && Exists(from) && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(60); } // a virus scanner looks at every new file

        if (Way == null)
            try
            {
                if ((OperatingSystem.IsMacOS() ? renamex_np(from, to, 4) : renameat2(-100, from, -100, to, 1)) == 0) return true;
                if (Marshal.GetLastPInvokeError() == EEXIST) return false;
            }
            catch (EntryPointNotFoundException) { } // an old C library
        // a network drive, a USB stick, an old kernel …: these can't, or something is wrong that shows again below
        if (Directory.Exists(from))
        {
            // a new empty folder can only be ours, and a rename may replace an empty one
            if (mkdir(to, 0x1C0) != 0) return Marshal.GetLastPInvokeError() == EEXIST ? false : throw Error(to);
            if (rename(from, to) == 0) return true;
            int why = Marshal.GetLastPInvokeError();
            if (why is EEXIST or 39 or 66) return false; // not empty any more (ENOTEMPTY on Linux and macOS)
            _ = rmdir(to);
            throw Error(to, why);
        }
        if (Way != "reserve")
        {
            // a second name for the same file, then the first one goes
            if (link(from, to) == 0) { File.Delete(from); return true; }
            if (Marshal.GetLastPInvokeError() == EEXIST) return false;
        }
        // FAT knows no links: an empty file takes the name, which only one can do, and is replaced
        try { new FileStream(to, FileMode.CreateNew, FileAccess.Write).Dispose(); }
        catch (IOException) when (Exists(to)) { return false; }
        try { held?.Invoke(); }
        catch { File.Delete(to); throw; } // ours, made just now
        if (rename(from, to) == 0) return true;
        var error = Error(to);
        if (new FileInfo(to) is { Exists: true, Length: 0 }) File.Delete(to);
        throw error;
    }

    const int EEXIST = 17;
    static IOException Error(string to, int? code = null) => new($"{Path.GetFileName(to)}: {Marshal.GetPInvokeErrorMessage(code ?? Marshal.GetLastPInvokeError())}");

    [DllImport("libc", SetLastError = true)] static extern int renameat2(int fromDir, [MarshalAs(UnmanagedType.LPUTF8Str)] string from, int toDir, [MarshalAs(UnmanagedType.LPUTF8Str)] string to, uint flags);
    [DllImport("libc", SetLastError = true)] static extern int renamex_np([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to, uint flags);
    [DllImport("libc", SetLastError = true)] static extern int rename([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to);
    [DllImport("libc", SetLastError = true)] static extern int link([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to);
    [DllImport("libc", SetLastError = true)] static extern int mkdir([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
    [DllImport("libc", SetLastError = true)] static extern int rmdir([MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    // ---------- for this user's eyes only ----------

    const UnixFileMode OwnFile = UnixFileMode.UserRead | UnixFileMode.UserWrite, OwnFolder = OwnFile | UnixFileMode.UserExecute;

    /// <summary>A folder nobody else can look into, from the moment it's there. (On Windows AppData and the temp folder are the user's own.)</summary>
    public static void PrivateFolder(string dir)
    {
        if (OperatingSystem.IsWindows()) { Directory.CreateDirectory(dir); return; }
        Directory.CreateDirectory(dir, OwnFolder);
        if (File.GetUnixFileMode(dir) != OwnFolder) File.SetUnixFileMode(dir, OwnFolder); // from an earlier version
    }

    public static FileStream PrivateFile(string file, FileMode mode, FileAccess access, FileShare share)
    {
        var o = new FileStreamOptions { Mode = mode, Access = access, Share = share, BufferSize = 0 };
        if (!OperatingSystem.IsWindows()) o.UnixCreateMode = OwnFile;
        return new FileStream(file, o);
    }

    public static void PrivateText(string file, string text)
    {
        File.Delete(file); // one that is there would keep its rights
        using var f = PrivateFile(file, FileMode.Create, FileAccess.Write, FileShare.Read);
        f.Write(Encoding.UTF8.GetBytes(text));
    }
}
