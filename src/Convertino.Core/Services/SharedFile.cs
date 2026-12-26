using System.Diagnostics;

namespace Convertino.Services;

/// <summary>
/// Small files that several Convertinos (the app, commands in a terminal) read and write at the same time: a write is there
/// whole or not at all, and a lock keeps "read, change, write" of one from being lost in another's.
/// </summary>
static class SharedFile
{
    /// <summary>The text, or null when there's no such file. Never in the way of someone replacing it.</summary>
    public static string? Read(string path) => Again(() =>
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(f);
            return r.ReadToEnd();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    });

    public static void Write(string path, string text)
    {
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp"; // a name of its own: with a shared one, one process renames what another is still writing
        try
        {
            using (var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
            using (var w = new StreamWriter(f)) { w.Write(text); w.Flush(); f.Flush(true); }
            Again(() => { File.Move(tmp, path, true); return 0; });
        }
        catch { try { File.Delete(tmp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } throw; }
    }

    /// <summary>Windows refuses a rename while a virus scanner or indexer looks at what was just written.</summary>
    public static void MoveFolder(string from, string to) => Again(() => { Directory.Move(from, to); return 0; });

    /// <summary>
    /// Held until disposed, or until the process ends, however it ends. Null when someone else has it for longer than
    /// <paramref name="wait"/>. The file stays: deleting it would let two hold "it" at once.
    /// </summary>
    public static IDisposable? Lock(string path, TimeSpan wait)
    {
        for (var t = Stopwatch.StartNew(); ; Thread.Sleep(25))
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when (ex is not DirectoryNotFoundException) { if (t.Elapsed >= wait) return null; }
    }

    static T Again<T>(Func<T> what)
    {
        for (int i = 0; ; i++)
            try { return what(); }
            catch (Exception ex) when (i < 12 && OperatingSystem.IsWindows() && ex is (IOException or UnauthorizedAccessException) and not (FileNotFoundException or DirectoryNotFoundException or PathTooLongException)) { Thread.Sleep(20 + 20 * i); }
    }
}
