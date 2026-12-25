using System.Globalization;

namespace Convertino.Services;

/// <summary>
/// A file or a folder while it is being made: under a name of its own beside the place it will stand, hidden from nobody and
/// mistaken for nothing. Only when it is whole does it get its real name, the first that is free at that moment, so two jobs
/// that end together never write over each other and a file that was already there is never touched.
/// </summary>
public sealed class HalfMade : IDisposable
{
    const string Start = ".convertino-", End = ".part";
    static string List => System.IO.Path.Combine(Paths.AppData, "unfinished");

    readonly string _dir, _name, _ext, _note;
    readonly bool _folder;
    bool _done;
    HeldNote? _held;

    /// <summary>Write here. The name says nothing of the format, so ffmpeg has to be told.</summary>
    public string Path { get; }

    HalfMade(string dir, string name, string ext, bool folder)
    {
        (_dir, _name, _ext, _folder) = (dir, name, ext, folder);
        var id = Guid.NewGuid().ToString("N");
        Path = System.IO.Path.Combine(dir, Start + id + End);
        _note = System.IO.Path.Combine(List, id);
        // if the app is killed, the next start finds this note and clears away what it names, and nothing else
        try
        {
            Paths.Private(List);
            _held = HeldNote.New(_note);
            _held.Write([Environment.ProcessId.ToString(CultureInfo.InvariantCulture), Began(Environment.ProcessId) ?? "", Path]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Info("unfinished: " + e.Message); }
        if (folder) Directory.CreateDirectory(Path);
    }

    /// <param name="ext">With or without its dot.</param>
    public static HalfMade Of(string dir, string name, string ext) => new(dir, string.Concat(name.Split(System.IO.Path.GetInvalidFileNameChars())), "." + ext.TrimStart('.'), false);
    public static HalfMade Folder(string dir, string name) => new(dir, name, "", true);

    /// <summary>It's whole: gives it its name. The full path of it.</summary>
    public string Finish()
    {
        for (int i = 1; ; i++)
        {
            var to = System.IO.Path.Combine(_dir, i == 1 ? _name + _ext : $"{_name} ({i}){_ext}");
            if (File.Exists(to) || Directory.Exists(to)) continue;
            try
            {
                // neither replaces what somebody else put there a moment ago
                if (_folder) Directory.Move(Path, to); else File.Move(Path, to, overwrite: false);
                _done = true;
                Forget();
                return to;
            }
            catch (IOException) when (i < 10_000 && (File.Exists(to) || Directory.Exists(to))) { }
        }
    }

    /// <summary>Another file, made the same way, takes the place of what is here.</summary>
    public void Take(HalfMade better)
    {
        File.Move(better.Path, Path, overwrite: true);
        better._done = true;
        better.Forget();
    }

    void Forget() { _held?.Dispose(); try { File.Delete(_note); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

    static void Remove(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, true);
        else File.Delete(path);
    }

    public void Dispose()
    {
        if (_done) return;
        _done = true;
        try { Remove(Path); Forget(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _held?.Dispose(); Log.Info("unfinished: " + e.Message); } // the note stays, the next start tries again
    }

    /// <summary>When a program began, which tells it from a later one with the same number; null when it isn't running.</summary>
    internal static string? Began(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return p.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; }
        catch (System.ComponentModel.Win32Exception) { return "?"; }
    }

    /// <summary>
    /// Is the program that wrote these two still running? In doubt, yes. Only the second question: a clock that was set and a
    /// container with processes of its own make it say no, so <see cref="HeldNote"/> is asked first.
    /// </summary>
    internal static bool Runs(string pid, string began) => int.TryParse(pid, NumberStyles.None, CultureInfo.InvariantCulture, out var p) && Began(p) is { } now && (now == "?" || began.Length == 0 || Math.Abs(long.Parse(now) - (long.TryParse(began, out var b) ? b : 0)) < TimeSpan.TicksPerSecond * 2);

    /// <summary>Clears away what a killed app left half-made. Only paths it wrote down itself, only names it gives.</summary>
    public static void Sweep()
    {
        if (!Directory.Exists(List)) return;
        foreach (var note in Directory.GetFiles(List))
            try
            {
                // whoever still works holds it, on this computer or in a container that shares the folder
                using var held = HeldNote.Take(note);
                if (held == null) continue;
                var l = held.Read();
                if (l.Length < 3) { if (File.GetLastWriteTimeUtc(note) < DateTime.UtcNow.AddMinutes(-5)) held.Delete(); continue; }
                if (Runs(l[0], l[1])) continue;
                var name = System.IO.Path.GetFileName(l[2]);
                if (name == Start + System.IO.Path.GetFileName(note) + End && (File.Exists(l[2]) || Directory.Exists(l[2]))) { Remove(l[2]); Log.Info("cleared away a half-made file"); }
                held.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Info("unfinished: " + e.Message); }
    }
}

/// <summary>
/// A note about unfinished work, kept open and locked as long as somebody works on it. The system lets go of the lock when
/// the program ends, however it ends; no clock and no number of a process is needed to know that it did.
/// </summary>
sealed class HeldNote(FileStream file, string path) : IDisposable
{
    public static HeldNote New(string path) => new(new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None), path);

    /// <summary>Null while somebody else holds it, or when it's gone.</summary>
    public static HeldNote? Take(string path)
    {
        try { return new(new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None), path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Write(IEnumerable<string> lines)
    {
        file.SetLength(0);
        file.Write(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n"));
        file.Flush(true);
    }

    public string[] Read()
    {
        file.Position = 0;
        using var r = new StreamReader(file, System.Text.Encoding.UTF8, leaveOpen: true);
        return [.. r.ReadToEnd().TrimEnd('\n', '\r').Split('\n').Select(l => l.TrimEnd('\r'))];
    }

    public void Delete()
    {
        // elsewhere it goes while it is still held, so nobody can take it in between; Windows wants it closed first
        if (OperatingSystem.IsWindows()) { Dispose(); File.Delete(path); }
        else { File.Delete(path); Dispose(); }
    }

    public void Dispose() => file.Dispose();
}

/// <summary>For tests: makes one step fail that a computer in good health hardly ever fails at. CONVERTINO_FAULT=marks,join</summary>
static class Fault
{
    public static void At(string step)
    {
        if (Environment.GetEnvironmentVariable("CONVERTINO_FAULT") is { Length: > 0 } f && f.Split(',').Contains(step)) throw new IOException("There is not enough space on the disk. (test)");
    }
}
