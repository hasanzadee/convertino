using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Convertino.Services;
using ImageMagick;

namespace Convertino;

public enum BatchState
{
    /// <summary>Behind another batch.</summary>
    Waiting,
    Running,
    /// <summary>Asked to pause; the files at work are finished first.</summary>
    Pausing,
    Paused,
    /// <summary>Every file has had its turn (some may have failed).</summary>
    Finished,
    Cancelled,
    /// <summary>Found on disk without anybody working on it: the app was closed, or it crashed.</summary>
    Interrupted,
}

/// <summary>What a batch is, written once when it's made: AppData/queue/&lt;id&gt;.json.</summary>
public sealed class BatchInfo
{
    public string Id { get; set; } = "";
    public string Action { get; set; } = "";
    /// <summary>A recipe's steps as they were: with other ones the rest of the files would come out differently.</summary>
    public string? Steps { get; set; }
    public string EnglishVerb { get; set; } = "";
    public string? Icon { get; set; }
    /// <summary>"Save results" as it was at the drop (<see cref="Output"/>).</summary>
    public string Place { get; set; } = Output.Beside;
    /// <summary>"app" or "cli": the app only asks about its own.</summary>
    public string From { get; set; } = "app";
    public DateTime Created { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public List<Source> Files { get; set; } = [];

    public sealed class Source
    {
        public string Path { get; set; } = "";
        public long Size { get; set; }
        public long Time { get; set; }
    }
}

public enum FileState { Waiting, Working, Done, Nothing, Failed }

public sealed record Made(string Path, long Size, long Time);

/// <summary>One file of a batch.</summary>
public sealed class BatchFile
{
    public required int Index { get; init; }
    public required string Path { get; init; }
    public long Size { get; internal set; }
    internal long Time;
    public FileState State { get; internal set; }
    /// <summary>Why it failed, or why there was nothing to do; English, shown through <see cref="L.Saved"/>.</summary>
    public string? Why { get; internal set; }
    public List<Made> Outs { get; internal set; } = [];
    internal long OutBytes => Outs.Sum(o => o.Size);
    internal double Fraction;
    internal bool Counted;
    /// <summary>An earlier file whose result would have the same name ("a.png" and "a.jpg" to WEBP): that one goes first, so the " (2)" lands on the same one every time.</summary>
    internal BatchFile? After;
    /// <summary>The move into place that was under way when the last run ended.</summary>
    internal List<Move>? Moving;
}

/// <summary>From its hidden name in the target folder to its own one.</summary>
sealed record Move(string Part, string To, long Size);

/// <summary>
/// One petal over many files, each a job of its own. Files are read where they are; what a job makes goes to a private
/// folder first (<see cref="Paths.Into"/>) and moves into place whole. A journal says what became of each file before and
/// after that move, so a run that was cut anywhere goes on without doing a file twice or leaving half of one.
/// </summary>
public sealed class Batch
{
    public BatchInfo Info { get; }
    public string Id => Info.Id;
    public List<BatchFile> Files { get; }
    public BatchState State { get; internal set; }
    internal Action? Changed;
    /// <summary>A file has had its turn (the command line prints it).</summary>
    internal Action<BatchFile>? Turned;
    internal BatchCard? Card;

    public int Done => Files.Count(f => f.State is FileState.Done or FileState.Nothing);
    public int Failed => Files.Count(f => f.State == FileState.Failed);
    public int Left => Files.Count(f => f.State is FileState.Waiting or FileState.Working);
    public ScreenPoint Where => new(Info.X, Info.Y);
    public bool IsHeavy { get; }
    /// <summary>What's running it is another process (the command line, or the app seen from there).</summary>
    public bool Elsewhere { get; private set; }
    /// <summary>The results were taken away with the cancel.</summary>
    internal bool ResultsGone { get; private set; }

    PetalAction? _action;
    readonly Kind _kind;
    readonly string _work;
    readonly bool _kept; // on disk; a handful of files on the command line isn't
    FileStream? _lock, _journal;
    CancellationTokenSource _cts = new();
    volatile bool _pause, _quit, _deleteResults;
    readonly object _gate = new();
    readonly SemaphoreSlim _placing = new(1, 1), _asking = new(1, 1);
    readonly Dictionary<string, bool> _answers = [];
    // time left: only while it runs
    long _since;
    double _sinceDone;

    internal PetalAction Action => _action ??= Find();

    PetalAction Find()
    {
        var files = Files.Select(f => f.Path).ToList();
        var a = JobQueue.Resolve(Info.Action, files) ?? throw new InvalidOperationException(L.En("This petal isn't there any more, or it doesn't take these files"));
        if (StepsOf(Info.Action) != Info.Steps) throw new InvalidOperationException(L.En("The recipe has changed since: drop the remaining files on it again"));
        return a;
    }

    static string? StepsOf(string id) => id.StartsWith("recipe-", StringComparison.Ordinal) && Recipes.Load().Recipes.Find(r => Recipes.IdOf(r) == id) is { } r ? string.Join(",", r.Steps) + "→" + r.Out : null;

    Batch(BatchInfo info, bool kept)
    {
        Info = info;
        _kept = kept;
        _work = Path.Combine(JobQueue.WorkRoot, info.Id);
        _kind = Kinds.Of(info.Files[0].Path);
        IsHeavy = JobQueue.IsHeavy(_kind, info.Action);
        Files = [.. info.Files.Select((f, i) => new BatchFile { Index = i, Path = f.Path, Size = f.Size, Time = f.Time })];
        var last = new Dictionary<string, BatchFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Files)
        {
            // a fixed folder brings files of different folders together
            var key = Path.Combine(Output.DirFor(info.Place, Path.GetDirectoryName(f.Path)!), Path.GetFileNameWithoutExtension(f.Path));
            f.After = last.GetValueOrDefault(key);
            last[key] = f;
        }
        Ended = Task.CompletedTask;
    }

    static string FileOf(string id, string ext) => Path.Combine(JobQueue.Folder, id + ext);

    /// <summary>A new batch, on disk before anything runs; held by this process until it ends.</summary>
    internal static Batch Create(PetalAction action, IReadOnlyList<string> files, string place, string from, ScreenPoint where = default, bool kept = true)
    {
        var info = new BatchInfo
        {
            Id = DateTime.Now.ToString("yyMMdd-HHmmss-", System.Globalization.CultureInfo.InvariantCulture) + Guid.NewGuid().ToString("N")[..4],
            Action = action.Id, Steps = StepsOf(action.Id), EnglishVerb = action.EnglishVerb, Icon = action.Icon, Place = place, From = from, Created = DateTime.Now, X = where.X, Y = where.Y,
        };
        foreach (var f in files.Select(Path.GetFullPath).Distinct())
        {
            var fi = new FileInfo(f);
            info.Files.Add(new() { Path = f, Size = fi.Exists ? fi.Length : 0, Time = fi.Exists ? fi.LastWriteTimeUtc.Ticks : 0 });
        }
        var b = new Batch(info, kept) { _action = action };
        if (!kept) return b;
        Directory.CreateDirectory(JobQueue.Folder);
        b._lock = TryLock(FileOf(info.Id, ".lock")) ?? throw new IOException("the new batch is locked");
        var tmp = FileOf(info.Id, ".tmp");
        File.WriteAllText(tmp, JsonSerializer.Serialize(info));
        File.Move(tmp, FileOf(info.Id, ".json"));
        return b;
    }

    /// <summary>The ids of the batches on disk.</summary>
    internal static List<string> Stored() => Directory.Exists(JobQueue.Folder)
        ? [.. Directory.EnumerateFiles(JobQueue.Folder, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!)] : [];

    /// <summary>Read a batch back: what it is, and from the journal what became of each file. Null when it can't be read.</summary>
    internal static Batch? Open(string id)
    {
        try
        {
            if (id.AsSpan().IndexOfAnyExcept("0123456789abcdef-") >= 0 || !File.Exists(FileOf(id, ".json"))) return null;
            var info = JsonSerializer.Deserialize<BatchInfo>(File.ReadAllText(FileOf(id, ".json")));
            if (info == null || info.Id != id || info.Files.Count == 0 || info.Files.Any(f => !Path.IsPathFullyQualified(f.Path)) || Output.Valid(info.Place) == null) return null;
            var b = new Batch(info, kept: true) { State = BatchState.Interrupted };
            b.Replay();
            using var free = TryLock(FileOf(id, ".lock"));
            b.Elsewhere = free == null;
            if (b.Left == 0) b.State = BatchState.Finished;
            else if (b.Elsewhere) b.State = b._pause ? BatchState.Paused : BatchState.Running;
            b._pause = false;
            return b;
        }
        catch (Exception ex) { Log.Error($"queue: {id}.json", ex); return null; }
    }

    /// <summary>Held open for as long as somebody works on it; the system lets go when that process dies, however it dies.</summary>
    internal static FileStream? TryLock(string file)
    {
        try { return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Make it ours. False when another process has it.</summary>
    internal bool Take()
    {
        if (!_kept || _lock != null) return true;
        // somebody listing the batches holds it for a moment
        for (int i = 0; i < 10 && (_lock = TryLock(FileOf(Id, ".lock"))) == null; i++) Thread.Sleep(50);
        if (_lock == null) return false;
        Elsewhere = false;
        Replay(); // it may have gone on since we looked
        return true;
    }

    // ---------- the journal ----------

    sealed class Entry
    {
        [JsonPropertyName("s")] public string Say { get; set; } = "";
        [JsonPropertyName("i")] public int? Index { get; set; }
        [JsonPropertyName("why"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Why { get; set; }
        [JsonPropertyName("out"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<Made>? Out { get; set; }
        [JsonPropertyName("to"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<Move>? To { get; set; }
        [JsonPropertyName("size"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? Size { get; set; }
        [JsonPropertyName("time"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? Time { get; set; }
    }

    static readonly JsonSerializerOptions Line = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>One line; <paramref name="sure"/>: on the disk itself before going on, also if the power goes.</summary>
    void Write(Entry e, bool sure = false)
    {
        if (!_kept) return;
        var line = JsonSerializer.SerializeToUtf8Bytes(e, Line);
        try { Append(line, sure); }
        catch (Exception ex) when (!sure && ex is IOException or UnauthorizedAccessException) { Log.Error($"queue {Id}: journal", ex); }
    }

    void Append(byte[] line, bool sure)
    {
        lock (_gate)
        {
            if (_journal == null)
            {
                _journal = new FileStream(FileOf(Id, ".log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                _journal.WriteByte((byte)'\n'); // the last line of a run that was cut may have no end
            }
            _journal.Write(line);
            _journal.WriteByte((byte)'\n');
            _journal.Flush(sure);
        }
    }

    void Replay()
    {
        foreach (var f in Files) { f.State = FileState.Waiting; f.Outs = []; f.Why = null; f.Moving = null; f.Counted = false; }
        _pause = false;
        var log = FileOf(Id, ".log");
        if (!_kept || !File.Exists(log)) return;
        using var r = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        while (r.ReadLine() is { } line)
        {
            if (line.Length == 0) continue;
            Entry? e;
            try { e = JsonSerializer.Deserialize<Entry>(line); } catch (JsonException) { continue; } // cut short: the file it was about counts as not done
            if (e == null) continue;
            if (e.Index is not { } i)
            {
                if (e.Say == "counted") foreach (var f in Files) f.Counted |= f.State == FileState.Done;
                else _pause = e.Say == "paused";
                continue;
            }
            if (i < 0 || i >= Files.Count) continue;
            var file = Files[i];
            file.Moving = e.Say == "moving" ? e.To : null;
            switch (e.Say)
            {
                case "done": file.State = FileState.Done; file.Outs = e.Out ?? []; break;
                case "nothing": file.State = FileState.Nothing; file.Why = e.Why; break;
                case "failed": file.State = FileState.Failed; file.Why = e.Why; break;
                case "again": file.State = FileState.Waiting; file.Why = null; if (e.Size is { } s) file.Size = s; if (e.Time is { } t) file.Time = t; break;
            }
        }
    }

    /// <summary>A move the last run didn't live to report: either everything is in its place, or what did arrive goes and the file is done again.</summary>
    void Recover()
    {
        foreach (var f in Files.Where(f => f.Moving != null))
        {
            bool There(Move m) => !Exists(m.Part) && Exists(m.To) && Paths.SizeOf(m.To) == m.Size;
            if (f.Moving!.All(There))
            {
                f.Outs = [.. f.Moving!.Select(m => Stamp(m.To))];
                f.State = FileState.Done;
                Write(new() { Say = "done", Index = f.Index, Out = f.Outs });
            }
            else foreach (var m in f.Moving!) { if (There(m)) Remove(m.To); Remove(m.Part); }
            f.Moving = null;
        }
        Remove(_work);
    }

    static bool Exists(string p) => File.Exists(p) || Directory.Exists(p);
    static Made Stamp(string p) => new(p, Paths.SizeOf(p), (Directory.Exists(p) ? Directory.GetLastWriteTimeUtc(p) : File.GetLastWriteTimeUtc(p)).Ticks);

    static void Remove(string p)
    {
        for (int i = 0; ; i++)
            try
            {
                if (File.Exists(p)) File.Delete(p);
                else if (Directory.Exists(p)) Directory.Delete(p, true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (i == 5) { Log.Error($"queue: remove {p}", ex); return; }
                Thread.Sleep(60); // a program that was just stopped can hold on for a moment
            }
    }

    // ---------- running ----------

    internal Task Ended { get; private set; }

    /// <summary>Work through the files until all had their turn, or somebody pauses, cancels or quits.</summary>
    /// <param name="ask">Asks the person; null on the command line.</param>
    internal Task Run(Func<string, string, string, string, string?, Task<bool>>? ask) => Ended = RunAll(ask);

    async Task RunAll(Func<string, string, string, string, string?, Task<bool>>? ask)
    {
        using var poll = _kept ? new Timer(_ => Requests(), null, 700, 700) : null;
        var action = Action;
        Problem = null;
        if (_quit) { Close(); return; }
        if (_cts.IsCancellationRequested) { End(); return; }
        if (State != BatchState.Pausing) { _pause = false; State = BatchState.Running; } // a pause can come before the petal is found
        Write(new() { Say = "running" });
        if (_kept) Recover();
        Changed?.Invoke();
        Log.Info($"queue {Id}: {Info.Action}, {Left} of {Files.Count} to do");

        int slots = JobQueue.Slots(_kind, Info.Action), together = JobQueue.Together(_kind, Info.Action);
        long room = Math.Max(256L << 20, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 4), used = 0;
        _since = System.Diagnostics.Stopwatch.GetTimestamp();
        _sinceDone = DoneWeight();
        var running = new List<(Task Task, long Room)>();
        bool first = true;
        while (true)
        {
            foreach (var t in running.Where(t => t.Task.IsCompleted).ToList()) { running.Remove(t); used -= t.Room; await t.Task; }
            // the first one alone: a question it raises (a model to download) is answered before the others get there
            if (!_pause && !_cts.IsCancellationRequested && running.Count < (first ? 1 : slots) && Pick(together) is { Count: > 0 } next)
            {
                long need = slots > 1 && _kind == Kind.Image ? next.Sum(f => Memory(f.Path)) : 0;
                if (running.Count == 0 || used + need <= room)
                {
                    foreach (var f in next) f.State = FileState.Working;
                    used += need;
                    running.Add((Task.Run(() => Turn(action, next, ask)), need));
                    if (first) { await running[0].Task; first = false; }
                    continue;
                }
            }
            if (running.Count == 0) break;
            await Task.WhenAny(running.Select(t => t.Task));
        }
        foreach (var f in Files.Where(f => f.State == FileState.Working)) f.State = FileState.Waiting;
        await Task.Run(() => Remove(_work));
        _since = 0;
        if (_quit) { Close(); return; }
        if (_cts.IsCancellationRequested) End();
        else if (Left > 0) { State = BatchState.Paused; Write(new() { Say = "paused" }); }
        else State = BatchState.Finished;
        Log.Info($"queue {Id}: {State}, {Done} done, {Failed} failed, {Left} left");
        Changed?.Invoke();
    }

    /// <summary>The next file, or a handful for a program that is slow to start (names all different: their results share a folder).</summary>
    List<BatchFile> Pick(int together)
    {
        var list = new List<BatchFile>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Files)
        {
            if (f.State != FileState.Waiting || f.After is { State: FileState.Waiting or FileState.Working }) continue;
            if (!names.Add(Path.GetFileNameWithoutExtension(f.Path))) continue;
            list.Add(f);
            if (list.Count >= together) break;
        }
        return list;
    }

    /// <summary>Roughly what a picture takes in memory while it's converted: a few of 100 megapixels at once would fill a small computer.</summary>
    static long Memory(string path)
    {
        try
        {
            if (Kinds.Ext(path) is "jpg" or "jpeg" or "png" or "webp" or "tif" or "tiff" or "bmp" or "gif")
            {
                var i = new MagickImageInfo(path);
                return (long)i.Width * i.Height * 12;
            }
        }
        catch (Exception ex) when (ex is MagickException or IOException or UnauthorizedAccessException) { }
        return Paths.SizeOf(path) * 12;
    }

    async Task Turn(PetalAction action, List<BatchFile> files, Func<string, string, string, string, string?, Task<bool>>? ask)
    {
        var go = new List<BatchFile>();
        foreach (var f in files)
            if (Missing(f) is { } why) Fail(f, why);
            // a mixed drop: Data leaves out what is that format already, and one file at a time has to as well
            else if (_kind is Kind.Data or Kind.Excel && Info.Action == "to-" + Services.Data.Canon(Kinds.Ext(f.Path))) Nothing(f, L.En("Already in this format"));
            else go.Add(f);
        if (go.Count == 0) return;

        var dir = Path.Combine(_work, go[0].Index.ToString());
        var job = new Job
        {
            Inputs = [.. go.Select(f => f.Path)], Action = action, Where = Where, Token = _cts.Token,
            Ask = ask == null ? null : (title, text, yes, no, tip) => Once(ask, title, text, yes, no, tip),
            OnProgress = p => { for (int k = 0; k < go.Count; k++) go[k].Fraction = Math.Clamp(p * go.Count - k, 0, 1); },
        };
        Exception? error = null;
        try
        {
            Directory.CreateDirectory(dir);
            Paths.Into = dir; // flows into everything the petal starts, and ends with this turn
            await action.Run(job);
        }
        catch (Exception ex) { error = ex; }
        finally { Paths.Into = null; }
        try
        {
            if (_cts.IsCancellationRequested) return; // half-done or whole, it goes with the work folder
            if (error is OperationCanceledException) { _cts.Cancel(); return; } // "No" to a question: the petal can't work without it
            if (error != null) Log.Error($"queue {Id}: {Info.Action} {string.Join(" | ", job.Inputs)}", error);
            if (go.Count == 1) { await Settle(go[0], job, error, [.. job.Outputs]); return; }

            // several in one go: results come in order, one each; the first without one is what it stopped at
            int ok = 0;
            while (ok < job.Outputs.Count && ok < go.Count && string.Equals(Path.GetFileNameWithoutExtension(job.Outputs[ok]), Path.GetFileNameWithoutExtension(go[ok].Path), StringComparison.OrdinalIgnoreCase)) ok++;
            for (int k = 0; k < ok; k++) await Settle(go[k], null, null, [job.Outputs[k]]);
            if (ok == go.Count) return;
            if (error == null) error = new IOException(L.En("No result came out"));
            await Settle(go[ok], null, error, []);
            foreach (var f in go.Skip(ok + 1)) f.State = FileState.Waiting;
        }
        catch (Exception ex)
        {
            // the disk is full, the folder is read-only …: these files' failure, not the batch's
            Log.Error($"queue {Id}: results", ex);
            foreach (var f in go.Where(f => f.State == FileState.Working)) Fail(f, Jobs.Reason(ex));
        }
        finally
        {
            foreach (var f in go) f.Fraction = 0;
            Remove(dir);
        }
    }

    async Task Settle(BatchFile f, Job? job, Exception? error, List<string> made)
    {
        if (error != null) { Fail(f, Jobs.Reason(error)); return; }
        if (job is { Failed: true }) { Fail(f, L.English(string.Join(": ", new[] { job.Title, job.Summary }.Where(s => !string.IsNullOrEmpty(s))))); return; }
        // the source was being written while we read it: the result may be made of halves
        if (Missing(f) is { } why) { Fail(f, why); return; }
        if (made.Count == 0) { Nothing(f, job?.Title is { } t ? L.English(t) : null); return; }
        await Place(f, made);
    }

    static string? Missing(BatchFile f)
    {
        var fi = new FileInfo(f.Path);
        if (!fi.Exists) return L.En("The file is gone");
        return fi.Length != f.Size || fi.LastWriteTimeUtc.Ticks != f.Time ? L.En("The file has changed since the drop") : null;
    }

    /// <summary>
    /// Into place: first under a hidden name in the target folder (which may be another drive), then renamed there, which
    /// either happens or doesn't. An existing file is never replaced.
    /// </summary>
    async Task Place(BatchFile f, List<string> made)
    {
        await _placing.WaitAsync();
        try
        {
            var target = Output.DirFor(Info.Place, Path.GetDirectoryName(f.Path)!);
            Directory.CreateDirectory(target);
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var moves = new List<Move>();
            foreach (var m in made)
            {
                // a result that isn't in our folder was put where it is on purpose (a recipe's own results folder)
                if (!m.StartsWith(_work + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) { moves.Add(new("", m, 0)); continue; }
                moves.Add(new(Path.Combine(target, $".convertino-{Id}-{f.Index}-{moves.Count}.part"), Free(target, m, taken), Paths.SizeOf(m)));
            }
            var ours = moves.Where(m => m.Part.Length > 0).ToList();
            Write(new() { Say = "moving", Index = f.Index, To = ours }, sure: true);
            Crash("moving");
            try
            {
                for (int k = 0; k < moves.Count; k++)
                {
                    if (moves[k].Part.Length == 0) continue;
                    Output.MoveInto(made[k], target, Path.GetFileName(moves[k].Part));
                    if (_kept && File.Exists(moves[k].Part)) ToDisk(moves[k].Part);
                }
                Crash("staged");
                for (int k = 0; k < moves.Count; k++)
                {
                    var m = moves[k];
                    if (m.Part.Length == 0) continue;
                    for (int tries = 0; ; tries++)
                        try
                        {
                            if (Directory.Exists(m.Part)) Directory.Move(m.Part, m.To); else File.Move(m.Part, m.To, overwrite: false);
                            break;
                        }
                        catch (IOException) when (tries < 20 && Exists(m.To) && Exists(m.Part))
                        {
                            // somebody else took the name in between
                            m = moves[k] = m with { To = Free(target, m.To, taken) };
                            Write(new() { Say = "moving", Index = f.Index, To = [.. moves.Where(x => x.Part.Length > 0)] }, sure: true);
                        }
                    Crash("half");
                }
            }
            catch
            {
                foreach (var m in moves.Where(m => m.Part.Length > 0)) { if (!Exists(m.Part)) continue; Remove(m.Part); }
                throw;
            }
            Crash("moved");
            Write(new() { Say = "done", Index = f.Index, Out = f.Outs = [.. moves.Select(m => Stamp(m.To))] });
        }
        finally { _placing.Release(); }
        Turn_(f, FileState.Done, null);
    }

    static string Free(string dir, string made, HashSet<string> taken)
    {
        var name = Path.GetFileName(made);
        bool folder = Directory.Exists(made);
        string ext = folder ? "" : Path.GetExtension(name), stem = folder ? name : Path.GetFileNameWithoutExtension(name);
        for (int n = 1; ; n++)
        {
            var p = Path.Combine(dir, n == 1 ? stem + ext : $"{stem} ({n}){ext}");
            if (!Exists(p) && taken.Add(p)) return p;
        }
    }

    /// <summary>Its bytes too, not only its name: after a power cut a renamed file could else be there but empty.</summary>
    static void ToDisk(string file)
    {
        try { using var h = File.OpenHandle(file, FileMode.Open, FileAccess.ReadWrite, FileShare.Read); RandomAccess.FlushToDisk(h); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Info($"queue: flush {file}: {ex.Message}"); }
    }

    static readonly string? CrashAt = Environment.GetEnvironmentVariable("CONVERTINO_QUEUE_CRASH");
    static int _crashes;

    /// <summary>Tests: CONVERTINO_QUEUE_CRASH=staged:3 ends the process on the spot the third time it gets there.</summary>
    static void Crash(string at)
    {
        if (CrashAt?.Split(':') is [var where, var n] && where == at && Interlocked.Increment(ref _crashes) >= int.Parse(n)) System.Diagnostics.Process.GetCurrentProcess().Kill();
    }

    void Fail(BatchFile f, string why) { Write(new() { Say = "failed", Index = f.Index, Why = why }); Turn_(f, FileState.Failed, why); }
    void Nothing(BatchFile f, string? why) { Write(new() { Say = "nothing", Index = f.Index, Why = why }); Turn_(f, FileState.Nothing, why); }

    void Turn_(BatchFile f, FileState state, string? why)
    {
        f.Why = why;
        f.State = state;
        Turned?.Invoke(f);
    }

    /// <summary>The same question once per batch: one download, one yes, whatever many files need it.</summary>
    async Task<bool> Once(Func<string, string, string, string, string?, Task<bool>> ask, string title, string text, string yes, string no, string? tip)
    {
        await _asking.WaitAsync(_cts.Token);
        try
        {
            var key = title + "\n" + text;
            if (!_answers.TryGetValue(key, out var a)) _answers[key] = a = await ask(title, text, yes, no, tip).WaitAsync(_cts.Token);
            return a;
        }
        finally { _asking.Release(); }
    }

    // ---------- control ----------

    void Requests()
    {
        switch (JobQueue.TakeRequest(Id))
        {
            case "pause": Pause(); break;
            case "resume": Unpause(); break;
            case "retry": Again(); break;
            case "cancel": Stop(false); break;
            case "cancel-results": Stop(true); break;
        }
    }

    internal void Pause()
    {
        if (State is not (BatchState.Running or BatchState.Waiting)) return;
        _pause = true;
        if (State == BatchState.Waiting) { State = BatchState.Paused; Write(new() { Say = "paused" }); } else State = BatchState.Pausing;
        Changed?.Invoke();
    }

    internal void Unpause()
    {
        if (State != BatchState.Pausing) return;
        _pause = false;
        State = BatchState.Running;
        Changed?.Invoke();
    }

    /// <summary>The failed ones once more, as they are now.</summary>
    internal void Again()
    {
        if (!Take()) return;
        foreach (var f in Files.Where(f => f.State == FileState.Failed))
        {
            var fi = new FileInfo(f.Path);
            if (fi.Exists) (f.Size, f.Time) = (fi.Length, fi.LastWriteTimeUtc.Ticks);
            Write(new() { Say = "again", Index = f.Index, Size = f.Size, Time = f.Time });
            (f.Why, f.State) = (null, FileState.Waiting);
        }
        Changed?.Invoke();
    }

    internal void Stop(bool results)
    {
        _deleteResults |= results;
        _cts.Cancel();
    }

    /// <summary>After a cancel: nothing left of it but the results, if they may stay.</summary>
    internal void End()
    {
        if (_kept) Recover(); // cut in the middle of a move and never gone on with
        State = BatchState.Cancelled;
        if (_deleteResults) DeleteResults();
        Remove(_work);
    }

    /// <summary>The app is closing: like a crash, only tidier. The journal already says what is done.</summary>
    internal void Quit() { _quit = true; _cts.Cancel(); if (Ended.IsCompleted) Close(); }

    internal void Close()
    {
        lock (_gate) { _journal?.Dispose(); _journal = null; }
        _lock?.Dispose();
        _lock = null;
    }

    /// <summary>Something that isn't about one file (the recipe has changed): the batch waits in the list, and the card says why.</summary>
    internal void Trouble(Exception ex)
    {
        Problem = Jobs.Reason(ex);
        State = BatchState.Paused;
        Changed?.Invoke();
    }

    /// <summary>Why it can't go on, in English.</summary>
    public string? Problem { get; private set; }

    /// <summary>Take back what the batch made, but only what is still exactly as it was made.</summary>
    internal void DeleteResults()
    {
        foreach (var o in Files.SelectMany(f => f.Outs))
            if (Exists(o.Path) && Stamp(o.Path) == o) Remove(o.Path);
        ResultsGone = true;
    }

    /// <summary>Off the list and off the disk.</summary>
    internal void Delete()
    {
        Remove(_work);
        Close();
        if (_kept) foreach (var ext in new[] { ".json", ".log", ".ask", ".lock" }) Remove(FileOf(Id, ext));
    }

    /// <summary>Results not in the activity yet. They are from now on.</summary>
    internal List<BatchFile> TakeUncounted()
    {
        if (State is not (BatchState.Finished or BatchState.Cancelled) || ResultsGone) return [];
        var fresh = Files.Where(f => f.State == FileState.Done && !f.Counted).ToList();
        if (fresh.Count == 0) return fresh;
        foreach (var f in fresh) f.Counted = true;
        Write(new() { Say = "counted" });
        return fresh;
    }

    /// <summary>Work folders nobody works in, and batches that ended two weeks ago with failures nobody retried.</summary>
    internal static void Sweep()
    {
        foreach (var id in Stored())
            if (Open(id) is { Elsewhere: false, State: BatchState.Finished } b && (b.Failed == 0 || File.GetLastWriteTimeUtc(FileOf(id, File.Exists(FileOf(id, ".log")) ? ".log" : ".json")) < DateTime.UtcNow.AddDays(-14))) b.Delete();
        if (!Directory.Exists(JobQueue.WorkRoot)) return;
        foreach (var d in Directory.EnumerateDirectories(JobQueue.WorkRoot))
        {
            // the command line's small runs have no list on disk: theirs go when they're a day old
            var id = Path.GetFileName(d);
            if (File.Exists(FileOf(id, ".json"))) { using var free = TryLock(FileOf(id, ".lock")); if (free != null) Remove(d); }
            else if (Directory.GetLastWriteTimeUtc(d) < DateTime.UtcNow.AddDays(-1)) Remove(d);
        }
    }

    // ---------- what it looks like ----------

    // a file is worth its size, plus something for being a file at all
    static double Weight(BatchFile f) => f.Size + 200_000;
    double DoneWeight() => Files.Sum(f => f.State is FileState.Done or FileState.Nothing or FileState.Failed ? Weight(f) : f.State == FileState.Working ? Weight(f) * f.Fraction : 0);

    public double Progress => DoneWeight() / Files.Sum(Weight);

    /// <summary>From the pace of this run; null until there's enough to go by.</summary>
    public TimeSpan? TimeLeft
    {
        get
        {
            if (_since == 0 || State != BatchState.Running) return null;
            var spent = System.Diagnostics.Stopwatch.GetElapsedTime(_since);
            double now = DoneWeight(), done = now - _sinceDone, all = Files.Sum(Weight);
            return spent.TotalSeconds < 4 || done < all * .01 ? null : TimeSpan.FromSeconds(Math.Min(spent.TotalSeconds * (all - now) / done, 999 * 3600));
        }
    }

    static string Left_(TimeSpan t) => t.TotalSeconds < 60 ? L.T("under a minute left") : t.TotalMinutes < 60 ? L.T("{0} min left", (int)Math.Ceiling(t.TotalMinutes)) : L.T("{0} h {1} min left", (int)t.TotalHours, t.Minutes);

    public string Title => L.Saved(Info.EnglishVerb);

    /// <summary>"123/500 · 4 min left · failed: 2 · IMG_0123.jpg".</summary>
    public string Status(bool file = true)
    {
        var parts = new List<string> { $"{Done + Failed}/{Files.Count}" };
        void Bad() { if (Failed > 0) parts.Add(L.T("failed: {0}", Failed)); }
        if (State != BatchState.Running) Bad();
        if (Problem != null && State == BatchState.Paused) parts.Add(L.Saved(Problem));
        else
            switch (State)
            {
                case BatchState.Waiting: parts.Add(L.T("waiting its turn")); break;
                case BatchState.Pausing: parts.Add(L.T("pausing…")); break;
                case BatchState.Paused: parts.Add(L.T("paused")); break;
                case BatchState.Interrupted: parts.Add(L.T("interrupted")); break;
                case BatchState.Running:
                    if (TimeLeft is { } t) parts.Add(Left_(t));
                    Bad();
                    if (file && Files.Find(f => f.State == FileState.Working) is { } now) parts.Add(Path.GetFileName(now.Path));
                    break;
            }
        return string.Join(" · ", parts);
    }

    internal BatchLook Look() => new(Title, Status(), Progress, State is BatchState.Pausing or BatchState.Paused);

    /// <summary>The card at the end: how many, and which failed and why.</summary>
    internal (string Title, string Text) Verdict()
    {
        if (Failed > 0)
        {
            var bad = Files.Where(f => f.State == FileState.Failed).ToList();
            var text = string.Join("; ", bad.Take(3).Select(f => $"{Path.GetFileName(f.Path)}: {L.Saved(f.Why ?? "")}")) + (bad.Count > 3 ? " " + L.N(bad.Count - 3, "and {0} more", "and {0} more") : "");
            return ($"{L.T("failed: {0}", Failed)}/{Files.Count}", text);
        }
        var done = Files.Where(f => f.State == FileState.Done).ToList();
        int nothing = Files.Count - done.Count, outs = done.Sum(f => f.Outs.Count);
        if (outs == 0) return (Files.Find(f => f.Why != null)?.Why is { } why ? L.Saved(why) : L.T("Nothing to do"), L.N(Files.Count, "{0} file", "{0} files"));
        long before = done.Sum(f => f.Size), after = done.Sum(f => f.OutBytes);
        return (L.N(outs, "{0} file ready", "{0} files ready"), $"{Paths.HumanSize(before)} → {Paths.HumanSize(after)}" + (nothing > 0 ? " · " + L.N(nothing, "{0} left as it was", "{0} left as they were") : ""));
    }
}
