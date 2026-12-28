using System.Globalization;
using System.Text;

namespace Convertino.Services;

/// <summary>
/// The files of one recording that isn't finished, written down in the app's own folder. After a crash the next start finds
/// them by this note, never by what a file is called: a video of the user's own that looks like ours is left alone.
/// </summary>
public sealed class RecordingNote
{
    static string Folder => Path.Combine(Paths.AppData, "recordings");

    readonly HeldNote _file;
    readonly List<string> _parts = [];
    /// <summary>The program that records a part, by number and path, for when it outlives the app.</summary>
    readonly List<(int Pid, string Program)> _runs = [];
    public string Id { get; }
    /// <summary>What the finished file will be called, without its ending.</summary>
    public string Stem { get; }
    public IReadOnlyList<string> Parts => _parts;
    internal IReadOnlyList<(int Pid, string Program)> Runs => _runs;

    RecordingNote(HeldNote file, string id, string stem) => (_file, Id, Stem) = (file, id, stem);

    public static RecordingNote New(string stem)
    {
        var id = Guid.NewGuid().ToString("N");
        var n = new RecordingNote(HeldNote.New(Path.Combine(Paths.Private(Folder), id)), id, stem);
        n.Write();
        return n;
    }

    const string Run = "run ";
    void Write() => _file.Write([Environment.ProcessId.ToString(CultureInfo.InvariantCulture), HalfMade.Began(Environment.ProcessId) ?? "", Stem, .. _parts, .. _runs.Select(r => $"{Run}{r.Pid.ToString(CultureInfo.InvariantCulture)} {r.Program}")]);

    public void Began(int pid, string program) { _runs.Add((pid, program)); Write(); }

    /// <summary>A name nobody else has, in the folder of the recordings; the file is there afterwards, readable by its owner alone.</summary>
    public string Part(string ext)
    {
        var path = Path.Combine(Recordings.Folder, $"{Stem}.{Id[..12]}{(_parts.Count > 0 ? "-" + (_parts.Count + 1) : "")}{ext}");
        _parts.Add(path);
        Write();
        return path;
    }

    public void Drop()
    {
        try { _file.Delete(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException) { Log.Info("recording: " + e.Message); }
    }

    /// <summary>Those whose app is gone. Each is held open while it is worked on, so two starts never take the same one.</summary>
    internal static IEnumerable<RecordingNote> Left()
    {
        if (!Directory.Exists(Folder)) yield break;
        foreach (var f in Directory.GetFiles(Folder))
        {
            RecordingNote? n = null;
            // held by the app that records, if there is one
            var held = HeldNote.Take(f);
            if (held == null) continue;
            try
            {
                var l = held.Read();
                if (l.Length >= 3 && !HalfMade.Runs(l[0], l[1]))
                {
                    // from here on it is this app's
                    n = new(held, Path.GetFileName(f), l[2]);
                    n._parts.AddRange(l.Skip(3).Where(p => p.Length > 0 && Path.GetFileName(p).StartsWith($"{n.Stem}.{n.Id[..Math.Min(12, n.Id.Length)]}", StringComparison.Ordinal)));
                    n._runs.AddRange(l.Skip(3).Where(p => p.StartsWith(Run, StringComparison.Ordinal)).Select(p => p[Run.Length..].Split(' ', 2)).Where(p => p.Length == 2 && int.TryParse(p[0], out _)).Select(p => (int.Parse(p[0], CultureInfo.InvariantCulture), p[1])));
                    n.Write();
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("recordings", e); n = null; }
            if (n == null) held.Dispose();
            if (n != null) yield return n;
        }
    }
}

public static partial class Recordings
{
    /// <summary>An empty file only its owner may read, for a program that writes into what is there.</summary>
    internal static string Fresh(string path)
    {
        var o = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) o.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        new FileStream(path, o).Dispose();
        return path;
    }

    internal static void Shut(string path)
    {
        try { if (!OperatingSystem.IsWindows() && File.Exists(path)) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Info("recording: " + e.Message); }
    }

    /// <summary>
    /// At the start of the app: what a crash or a power cut left. A video that plays is kept under its own name, with its sound;
    /// <paramref name="say"/> gets a title and a text for a card, so that nobody has to look for it. Not for the thread of the windows.
    /// </summary>
    public static void Recover(Action<string, string>? say)
    {
        try
        {
            var left = RecordingNote.Left().ToList();
            CommandRecording.StopLeft(left);
            foreach (var n in left)
            {
                Settle(n.Parts);
                try
                {
                    if (n.Parts.Count == 0 || n.Parts.All(p => !File.Exists(p) || new FileInfo(p).Length == 0)) { foreach (var p in n.Parts) Remove(p); n.Drop(); continue; }
                    var (path, note) = Task.Run(() => n.Parts[0].EndsWith(PartExt, StringComparison.Ordinal) ? Complete(n, n.Parts[0], default) : Join(n, default)).GetAwaiter().GetResult();
                    Log.Info($"recording: kept an unfinished one as {path}");
                    say?.Invoke(L.T("A recording was recovered"), L.T("Convertino was closed before it was saved. It is here: {0}", path) + (note != null ? ". " + RecordSession.Said(note) : ""));
                }
                catch (NothingRecorded) { n.Drop(); }
                catch (Damaged e) { say?.Invoke(L.T("A recording couldn't be recovered"), L.Saved(e.Message)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { Log.Error("recording: recover", e); }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("recording: recover", e); }
    }

    public static void Recover() => Recover(null);

    /// <summary>The encoder outlives a killed app by a moment and still writes its last pictures.</summary>
    static void Settle(IReadOnlyList<string> parts)
    {
        long Size() => parts.Concat(parts.Select(SoundOf)).Sum(p => File.Exists(p) ? new FileInfo(p).Length : 0);
        long was = Size();
        for (int i = 0; i < 20; i++)
        {
            Thread.Sleep(500);
            long now = Size();
            if (now == was) return;
            was = now;
        }
    }

    /// <summary>What was cut off before the encoder wrote the table a player needs (Windows' and macOS' own do it at the end) is kept: a repair program may get something out of it.</summary>
    internal sealed class Damaged(string path) : IOException(L.En("The recording was cut off, so it doesn't play. What there is of it: {0}", path));

    /// <summary>The files with something in them, under a name that says what they are; the empty ones go.</summary>
    /// <param name="least">Below this it is only the head of a file.</param>
    static string? Broken(IEnumerable<string> parts, string stem, long least = 4_000)
    {
        string? all = null;
        foreach (var p in parts.Where(File.Exists))
            if (new FileInfo(p).Length > least) { var to = Claim(p, stem + " (damaged)", p.EndsWith(".mov", StringComparison.Ordinal) ? ".mov" : ".mp4"); Log.Info($"recording: kept a damaged one as {to}"); all = all == null ? to : $"{all}, {to}"; }
            else Media.TryDelete(p);
        return all;
    }

    internal sealed class NothingRecorded() : IOException(L.En("Nothing was recorded"));

    /// <summary>Gives a file the first name that is free, and never replaces one.</summary>
    static string Claim(string from, string stem, string ext)
    {
        for (int i = 1; ; i++)
        {
            var to = Path.Combine(Folder, i == 1 ? stem + ext : $"{stem} ({i}){ext}");
            if (File.Exists(to)) continue;
            try { File.Move(from, to, overwrite: false); return to; }
            catch (IOException) when (i < 10_000 && File.Exists(to)) { }
        }
    }

    /// <summary>
    /// The recorded pictures and their sound as one ordinary MP4, nothing encoded again but the sound. Both files stay until the
    /// new one is there and holds everything; if it can't be made, for whatever reason, they are kept as they are, and the note says so.
    /// </summary>
    internal static async Task<(string Path, string? Note)> Complete(RecordingNote n, string part, CancellationToken ct)
    {
        var wav = SoundOf(part);
        // half a second of sound is worth keeping
        bool sound = File.Exists(wav) && new FileInfo(wav).Length > 44 + Recorder.SoundRate * 2;
        if (!Whole(part))
        {
            if (!sound) { var broken = Broken([part], n.Stem); Remove(part); n.Drop(); throw broken != null ? new Damaged(broken) : new NothingRecorded(); }
            Header(wav);
            var only = Claim(wav, n.Stem, ".wav");
            Broken([part], n.Stem);
            n.Drop();
            return (only, L.En("The pictures couldn't be saved, only the sound"));
        }
        if (Media.Available)
            try
            {
                using var whole = HalfMade.Of(Folder, n.Stem, "mp4");
                string[] with = sound ? ["-ignore_length", "1", "-i", wav, "-map", "0:v:0", "-map", "1:a:0", "-c:a", "aac", "-b:a", "160k"] : ["-map", "0"];
                Fresh(whole.Path);
                Fault.At("join");
                await Media.Run(["-i", part, .. with, "-c:v", "copy", "-movflags", "+faststart", "-f", "mp4", whole.Path], 0, null, ct);
                Verify(whole.Path, [part], sound);
                var path = whole.Finish();
                Remove(part);
                n.Drop();
                return (path, null);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error("recording: join", ex); }
        // it plays as it is, in pieces and without its sound: that stays beside it. A new name needs no room on the disk
        var video = Claim(part, n.Stem, ".mp4");
        if (!sound) { Media.TryDelete(wav); n.Drop(); return (video, null); }
        Header(wav);
        var heard = Claim(wav, Path.GetFileNameWithoutExtension(video), ".wav");
        n.Drop();
        return (video, L.En("The picture and the sound couldn't be put into one file, so both are kept in {2}: {0} and {1}", Path.GetFileName(video), Path.GetFileName(heard), Folder));
    }

    /// <summary>The stretches of a recording that was paused, one after the other in one MP4. What can't be joined is kept as it is.</summary>
    internal static async Task<(string Path, string? Note)> Join(RecordingNote n, CancellationToken ct)
    {
        var good = n.Parts.Where(Whole).ToList();
        if (good.Count == 0) { var broken = Broken(n.Parts, n.Stem, 0); n.Drop(); throw broken != null ? new Damaged(broken) : new NothingRecorded(); }
        if (Media.Available)
        {
            var list = Path.Combine(Paths.Temp, $"recording-{Guid.NewGuid():N}.txt");
            try
            {
                using var whole = HalfMade.Of(Folder, n.Stem, "mp4");
                await File.WriteAllLinesAsync(list, good.Select(p => $"file '{p.Replace("'", @"'\''")}'"), ct);
                Fresh(whole.Path);
                Fault.At("join");
                await Media.Run(["-f", "concat", "-safe", "0", "-i", list, "-map", "0:v:0", "-map", "0:a?", "-c", "copy", "-movflags", "+faststart", "-f", "mp4", whole.Path], 0, null, ct);
                Verify(whole.Path, good, Media.FFprobe != null && good.Any(Media.HasAudio));
                var path = whole.Finish();
                foreach (var p in good) Media.TryDelete(p);
                var gone = Unread(n, good);
                n.Drop();
                return (path, gone);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error("recording: join", ex); }
            finally { Media.TryDelete(list); }
        }
        var kept = good.Select(p => Claim(p, n.Stem, Path.GetExtension(p))).ToList();
        var missing = Unread(n, good);
        n.Drop();
        return (kept[0], RecordSession.Both(missing, kept.Count > 1 ? L.En("Its parts couldn't be put into one file, so all are kept in {1}: {0}", string.Join(", ", kept.Select(Path.GetFileName)), Folder) : null));
    }

    /// <summary>The stretches that aren't in the video: which they are and where what there is of them is kept. None is ever deleted.</summary>
    static string? Unread(RecordingNote n, IReadOnlyCollection<string> good)
    {
        string? all = null;
        for (int i = 0; i < n.Parts.Count; i++)
        {
            var p = n.Parts[i];
            if (good.Contains(p)) continue;
            if (!File.Exists(p) || new FileInfo(p).Length == 0) { Media.TryDelete(p); all = RecordSession.Both(all, L.En("Part {0} of {1} is missing from the video: nothing of it was written", i + 1, n.Parts.Count)); continue; }
            var at = p;
            try { at = Claim(p, $"{n.Stem} (part {i + 1}, damaged)", Path.GetExtension(p)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("recording: a damaged part stays under its working name", e); }
            all = RecordSession.Both(all, L.En("Part {0} of {1} can't be read, so it isn't in the video. It is kept here: {2}", i + 1, n.Parts.Count, at));
        }
        return all;
    }

    /// <summary>Is everything in it? Only then may the files it was made of go.</summary>
    static void Verify(string made, IReadOnlyList<string> from, bool sound)
    {
        static IOException Bad(string why) => new("the joined file isn't whole: " + why);
        if (!Whole(made)) throw Bad("it has no pictures");
        // the pictures are copied as they are, but of a screen that stands still the wrapping is most of the file
        if (Media.FFprobe == null) { if (new FileInfo(made).Length < from.Sum(p => new FileInfo(p).Length) * .3) throw Bad("it is too small"); return; }
        if (sound && !Media.HasAudio(made)) throw Bad("it has no sound");
        double long_ = from.Sum(Media.Duration), is_ = Media.Duration(made);
        if (is_ < long_ - 1 - long_ * .01) throw Bad(FormattableString.Invariant($"{is_:0.0} of {long_:0.0} seconds"));
    }

    /// <summary>The sizes in the head of a WAV that was cut off: as long as the file is.</summary>
    static void Header(string wav)
    {
        try
        {
            using var f = new FileStream(wav, FileMode.Open, FileAccess.ReadWrite);
            uint bytes = (uint)Math.Min(f.Length - 44, uint.MaxValue - 36);
            f.Position = 4; f.Write(BitConverter.GetBytes(36 + bytes));
            f.Position = 40; f.Write(BitConverter.GetBytes(bytes));
        }
        catch (IOException ex) { Log.Info("recording: " + ex.Message); }
    }
}
