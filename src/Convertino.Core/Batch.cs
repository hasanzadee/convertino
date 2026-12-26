using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Convertino.Services;
using ImageMagick;
using Microsoft.Win32.SafeHandles;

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

/// <param name="Print">What's in it (<see cref="Landing.Print"/>); empty for a result that isn't ours to take away.</param>
public sealed record Made(string Path, long Size, long Time, string Print = "");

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
    /// <summary>How often it was at work when the program died. Once: it's tried again, alone. Twice: it's to blame.</summary>
    internal int Deaths;
    internal bool Begun;
    /// <summary>Given up when the list was read, not in a run.</summary>
    internal bool GivenUp;
    /// <summary>What it takes in memory, once looked up.</summary>
    internal long? Room;
}

/// <summary>From its hidden name in the target folder to its own one; written down when it's whole under the first, with what's in it.</summary>
/// <param name="Held">The time of the empty file we put under the name, on a drive that needs one (<see cref="Landing.Rename"/>); 0: none.</param>
sealed record Move(string Part, string To, string Print, long Time, long Held = 0);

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
    readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase); // chosen for results that are on their way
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
        Landing.PrivateFolder(JobQueue.Folder);
        b._lock = TryLock(FileOf(info.Id, ".lock")) ?? throw new IOException("the new batch is locked");
        var tmp = FileOf(info.Id, ".tmp");
        Landing.PrivateText(tmp, JsonSerializer.Serialize(info));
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
        try { return Landing.PrivateFile(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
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

    readonly object _flushing = new();
    long _written, _flushed, _lost; // lines
    SafeFileHandle? _disk;

    void Append(byte[] line, bool sure)
    {
        long mine;
        SafeFileHandle disk;
        lock (_gate)
        {
            if (_journal == null)
            {
                _journal = Landing.PrivateFile(FileOf(Id, ".log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                _disk = _journal.SafeFileHandle;
            }
            // in one piece, and an end before it too: the line before may have been cut, by a crash or a full disk
            _journal.Write([(byte)'\n', .. line, (byte)'\n']);
            mine = ++_written;
            disk = _disk!;
        }
        if (!sure) return;
        // files that get here together share one: whoever comes first flushes for all that is written by then, the others find it done
        lock (_flushing)
        {
            if (_flushed >= mine) return;
            if (_lost >= mine) throw new IOException("the journal couldn't be written"); // Linux reports a failed flush once, to whoever asked
            long upTo;
            lock (_gate) upTo = _written;
            try { RandomAccess.FlushToDisk(disk); }
            catch { _lost = upTo; throw; }
            _flushed = upTo;
        }
    }

    void Replay()
    {
        foreach (var f in Files) { f.State = FileState.Waiting; f.Outs = []; f.Why = null; f.Moving = null; f.Counted = f.Begun = f.GivenUp = false; f.Deaths = 0; }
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
                if (e.Say == "counted") { foreach (var f in Files) f.Counted |= f.State == FileState.Done; continue; }
                _pause = e.Say == "paused";
                // whoever stopped in good order hadn't died of what it was doing
                foreach (var f in Files) { if (f.Begun && e.Say is "paused" or "stopped") f.Deaths--; f.Begun = false; }
                continue;
            }
            if (i < 0 || i >= Files.Count) continue;
            var file = Files[i];
            file.Moving = e.Say == "moving" && e.To?.TrueForAll(m => m is { Print: not null } && Sane(m.Part) && Sane(m.To)) == true ? e.To : null;
            if (e.Say == "start") { if (!file.Begun) file.Deaths++; file.Begun = true; continue; }
            if (e.Say == "back") { if (file.Begun) file.Deaths--; file.Begun = false; continue; }
            if (e.Say != "moving") { file.Deaths = 0; file.Begun = false; }
            switch (e.Say)
            {
                case "done": file.State = FileState.Done; file.Outs = [.. (e.Out ?? []).Where(o => o is { Print: not null } && Sane(o.Path))]; break;
                case "nothing": file.State = FileState.Nothing; file.Why = e.Why; break;
                case "failed": file.State = FileState.Failed; file.Why = e.Why; break;
                case "again": file.State = FileState.Waiting; file.Why = null; if (e.Size is { } s) file.Size = s; if (e.Time is { } t) file.Time = t; break;
            }
        }
        foreach (var f in Files.Where(f => f.State == FileState.Waiting && f.Deaths > 1 && f.Moving == null))
            (f.State, f.Why, f.GivenUp) = (FileState.Failed, L.En("Convertino closed twice while working on this file"), true);
    }

    // ---------- what is ours ----------

    static readonly StringComparison Names = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    string TargetOf(BatchFile f) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(Output.DirFor(Info.Place, Path.GetDirectoryName(f.Path)!)));
    string PartOf(BatchFile f, int n) => Path.Combine(TargetOf(f), $".convertino-{Id}-{f.Index}-{n}.part");

    /// <summary>
    /// Right in that folder. The list on disk is only a file, it can say anything; what it names is touched only where this
    /// file's results go. The folder being the same one by name, links on the way to it lead to the same place; the last part may
    /// itself be a link, which <see cref="Landing"/> never follows.
    /// </summary>
    static bool In(string folder, string path) => Path.IsPathFullyQualified(path) && string.Equals(Path.GetFullPath(path), path, Names) && Path.GetDirectoryName(path) is { } dir && string.Equals(dir, folder, Names);

    /// <summary>A path the system can be asked about at all.</summary>
    static bool Sane(string? path) => Path.IsPathFullyQualified(path ?? "") && !path!.Contains('\0');

    /// <summary>One of the files the batch was given, or a folder one is in: never ours, whatever the list says.</summary>
    bool IsSource(string path) => Files.Exists(f => string.Equals(f.Path, path, Names) || f.Path.StartsWith(path + Path.DirectorySeparatorChar, Names));

    bool Ours(BatchFile f, Move m)
    {
        var target = TargetOf(f);
        return In(target, m.Part) && In(target, m.To) && HalfOf(Path.GetFileName(m.Part), Id) == f.Index && HalfOf(Path.GetFileName(m.To), Id) == null && !IsSource(m.To);
    }

    /// <summary>The file a hidden half belongs to, by its name: ".convertino-&lt;id&gt;-&lt;file&gt;-&lt;number&gt;.part".</summary>
    static int? HalfOf(string name, string id) =>
        System.Text.RegularExpressions.Regex.Match(name, $@"^\.convertino-{System.Text.RegularExpressions.Regex.Escape(id)}-([0-9]{{1,9}})-[0-9]{{1,9}}\.part\z") is { Success: true } m ? int.Parse(m.Groups[1].ValueSpan) : null;

    /// <summary>A move the last run didn't live to report: it's brought to its end if every piece is there and whole. Otherwise the pieces go and the file is done again.</summary>
    void Recover()
    {
        foreach (var f in Files.Where(f => f.Moving is { Count: > 0 }))
        {
            var moves = f.Moving!;
            f.Moving = null;
            if (!moves.All(m => Ours(f, m))) { Log.Error($"queue {Id}: the list names files that aren't ours: {f.Path}"); continue; }
            try
            {
                foreach (var m in moves.Where(m => File.Exists(m.To) && Landing.Is(m.Part, m.Print, m.Time)))
                    // both names there: a drive without the atomic rename takes two steps (Landing.Rename), and was cut between them
                    if (Landing.Is(m.To, m.Print, m.Time, exact: true)) Landing.Remove(m.Part);
                    else if (m.Held != 0 && new FileInfo(m.To) is { Length: 0, LinkTarget: null } && Landing.TimeOf(m.To) == m.Held) Landing.Remove(m.To); // an empty one of somebody else's stays
                var here = moves.Where(m => !Landing.Exists(m.Part) && Landing.Is(m.To, m.Print, m.Time)).ToList();
                if (moves.All(m => here.Contains(m) || Landing.Is(m.Part, m.Print, m.Time)))
                {
                    Finish(f, moves, here);
                    f.State = FileState.Done;
                }
                else foreach (var m in here) if (Landing.Is(m.To, m.Print, m.Time, exact: true)) Landing.Remove(m.To);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error($"queue {Id}: {f.Path}", ex); }
        }
        SweepHalves();
        Landing.Remove(_work);
    }

    /// <summary>Hidden halves of this batch that nobody will finish. A drive that isn't there now is remembered and looked at again later.</summary>
    void SweepHalves()
    {
        var away = new List<string>();
        foreach (var g in Files.GroupBy(TargetOf, OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase))
            if (Directory.Exists(g.Key)) SweepHalves(Id, g.Key, [.. g.Select(f => f.Index)]);
            else if (g.Any(f => f.Deaths > 0 || f.GivenUp)) away.Add(g.Key);
        if (away.Count == 0) return;
        try { Landing.PrivateText(FileOf(Id, ".halves"), JsonSerializer.Serialize(away)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error($"queue {Id}: halves", ex); }
    }

    static void SweepHalves(string id, string dir, HashSet<int>? only)
    {
        try
        {
            foreach (var p in Directory.EnumerateFileSystemEntries(dir, $".convertino-{id}-*").ToList())
                if (HalfOf(Path.GetFileName(p), id) is { } i && only?.Contains(i) != false) Landing.Remove(p);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error($"queue {id}: {dir}", ex); }
    }

    /// <summary>The halves on drives that were away: gone once the drive is back, forgotten after two months.</summary>
    internal static void SweepAway()
    {
        if (!Directory.Exists(JobQueue.Folder)) return;
        foreach (var file in Directory.EnumerateFiles(JobQueue.Folder, "*.halves"))
            try
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (id.AsSpan().IndexOfAnyExcept("0123456789abcdef-") >= 0) continue;
                using var free = File.Exists(FileOf(id, ".json")) ? TryLock(FileOf(id, ".lock")) : null;
                if (free == null && File.Exists(FileOf(id, ".json"))) continue; // somebody works on it, and may be in the middle of a move
                var dirs = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(file)) ?? [];
                var back = dirs.Where(d => d != null && Path.IsPathFullyQualified(d) && Directory.Exists(d)).ToList();
                // a batch that goes on may still finish them
                if (File.Exists(FileOf(id, ".json"))) continue;
                foreach (var d in back) SweepHalves(id, d, null);
                if (back.Count == dirs.Count || File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-60)) File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { Log.Error($"queue: {file}", ex); }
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
        foreach (var f in Files) f.Begun = false;
        Changed?.Invoke();
        Log.Info($"queue {Id}: {Info.Action}, {Left} of {Files.Count} to do");

        int slots = JobQueue.Slots(_kind, Info.Action, Files), together = JobQueue.Together(_kind, Info.Action);
        long room = Room, used = 0;
        int most = 0;
        bool alone = false;
        _since = System.Diagnostics.Stopwatch.GetTimestamp();
        _sinceDone = DoneWeight();
        var running = new List<(Task Task, long Room)>();
        bool first = true;
        while (true)
        {
            foreach (var t in running.Where(t => t.Task.IsCompleted).ToList()) { running.Remove(t); used -= t.Room; await t.Task; }
            if (running.Count == 0) alone = false;
            // what was at work when the program died goes by itself: if it dies again, it's clear of what
            var suspect = Files.Find(f => f.State == FileState.Waiting && f.Deaths > 0);
            // the first one alone: a question it raises (a model to download) is answered before the others get there
            if (!_pause && !_cts.IsCancellationRequested && !alone && running.Count < (first || suspect != null ? 1 : slots) && (suspect != null ? [suspect] : Pick(together)) is { Count: > 0 } next)
            {
                foreach (var f in next) Begin(f); // before its picture is looked into: that can go wrong already
                long need = slots > 1 && _kind == Kind.Image ? Math.Min(room, next.Sum(f => Math.Min(room, f.Room ??= Memory(f.Path, Info.Action)))) : 0;
                if (running.Count == 0 || used + need <= room)
                {
                    alone = suspect != null;
                    foreach (var f in next) f.State = FileState.Working;
                    used += need;
                    running.Add((Task.Run(() => Turn(action, next, ask)), need));
                    most = Math.Max(most, running.Count);
                    if (first) { await running[0].Task; first = false; }
                    continue;
                }
            }
            if (running.Count == 0) break;
            await Task.WhenAny(running.Select(t => t.Task));
        }
        foreach (var f in Files.Where(f => f.State == FileState.Working)) f.State = FileState.Waiting;
        await Task.Run(() => Landing.Remove(_work));
        _since = 0;
        if (_quit) { Close(); return; }
        if (_cts.IsCancellationRequested) End();
        else if (Left > 0) { State = BatchState.Paused; Write(new() { Say = "paused" }); }
        else State = BatchState.Finished;
        Log.Info($"queue {Id}: {State}, {Done} done, {Failed} failed, {Left} left, at most {most} at once");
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

    /// <summary>Memory for pictures that are converted side by side: a quarter of what there is (tests: CONVERTINO_QUEUE_ROOM in MB).</summary>
    static long Room => int.TryParse(Environment.GetEnvironmentVariable("CONVERTINO_QUEUE_ROOM"), out var mb) && mb > 0 ? (long)mb << 20 : Math.Max(256L << 20, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 4);

    /// <summary>
    /// Roughly what a picture takes in memory while it's converted, from its size in pixels and the number of its frames (an animation
    /// is unpacked whole). One whose header doesn't say, or that nobody here can read, counts as all there is: it runs by itself.
    /// </summary>
    static long Memory(string path, string id)
    {
        try
        {
            if (Kinds.Ext(path) is "jpg" or "jpeg" or "jfif" or "png" or "webp" or "tif" or "tiff" or "bmp" or "gif" or "avif" or "heic" or "heif" or "jxl" or "jp2" or "tga" or "qoi" or "ico")
            {
                long w = 0, h = 0, frames = 0;
                foreach (var i in MagickImageInfo.ReadCollection(path)) { w = Math.Max(w, i.Width); h = Math.Max(h, i.Height); frames++; }
                if (Kinds.Ext(path) == "gif")
                {
                    // its frames are often only the piece that changed, but become whole pictures
                    var head = new byte[10];
                    using var s = File.OpenRead(path);
                    s.ReadExactly(head);
                    w = Math.Max(w, head[6] | head[7] << 8);
                    h = Math.Max(h, head[8] | head[9] << 8);
                }
                // measured: these encoders take twice what the others do
                var to = id.StartsWith("to-", StringComparison.Ordinal) ? id[3..] : Kinds.Ext(path);
                if (w > 0 && h > 0 && frames > 0) return checked(w * h * frames * (to is "avif" or "heic" or "heif" or "jxl" ? 34 : 16));
            }
        }
        catch (Exception ex) when (ex is MagickException or IOException or UnauthorizedAccessException or OverflowException) { }
        return long.MaxValue;
    }

    /// <summary>Write down that it's being worked on: if that is the last thing we do, the next run knows of what.</summary>
    void Begin(BatchFile f)
    {
        if (f.Begun) return;
        f.Begun = true;
        Write(new() { Say = "start", Index = f.Index });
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
        bool refused = false;
        var job = new Job
        {
            Inputs = [.. go.Select(f => f.Path)], Action = action, Where = Where, Token = _cts.Token,
            Ask = ask == null ? null : async (title, text, yes, no, tip) => { bool a = await Once(ask, title, text, yes, no, tip); refused = !a; return a; },
            OnProgress = p => { for (int k = 0; k < go.Count; k++) go[k].Fraction = Math.Clamp(p * go.Count - k, 0, 1); },
        };
        Exception? error = null;
        try
        {
            Landing.PrivateFolder(JobQueue.WorkRoot);
            Landing.PrivateFolder(_work);
            Directory.CreateDirectory(dir);
            Paths.Into = dir; // flows into everything the petal starts, and ends with this turn
            if (CrashAt?.StartsWith("file:") == true && go.Exists(f => Path.GetFileName(f.Path) == CrashAt[5..])) System.Diagnostics.Process.GetCurrentProcess().Kill();
            await action.Run(job);
        }
        catch (Exception ex) { error = ex; }
        finally { Paths.Into = null; }
        try
        {
            if (_cts.IsCancellationRequested) return; // half-done or whole, it goes with the work folder
            if (error is OperationCanceledException)
            {
                if (refused) { _cts.Cancel(); return; } // "No" to a question: the petal can't work without it
                error = new TimeoutException(L.En("It took too long, so it was stopped"), error); // a program that hung; that's this file's trouble only
            }
            if (error != null) Log.Error($"queue {Id}: {Info.Action} {string.Join(" | ", job.Inputs)}", error);
            if (go.Count == 1) { await Settle(go[0], job, error, [.. job.Outputs]); return; }

            // several in one go: results come in order, one each; the first without one is what it stopped at
            int ok = 0;
            while (ok < job.Outputs.Count && ok < go.Count && string.Equals(Path.GetFileNameWithoutExtension(job.Outputs[ok]), Path.GetFileNameWithoutExtension(go[ok].Path), StringComparison.OrdinalIgnoreCase)) ok++;
            for (int k = 0; k < ok; k++) await Settle(go[k], null, null, [job.Outputs[k]]);
            if (ok == go.Count) return;
            if (error == null) error = new IOException(L.En("No result came out"));
            await Settle(go[ok], null, error, []);
            foreach (var f in go.Skip(ok + 1)) { Write(new() { Say = "back", Index = f.Index }); f.Begun = false; f.State = FileState.Waiting; }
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
            Landing.Remove(dir);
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
    /// Into place: first whole under a hidden name in the target folder (which may be another drive), then renamed there, which
    /// either happens or doesn't. An existing file is never replaced.
    /// </summary>
    async Task Place(BatchFile f, List<string> made)
    {
        var target = TargetOf(f);
        Directory.CreateDirectory(target);
        Crash("moving");
        var others = new List<Made>();
        var parts = new List<string>();
        var moves = new List<Move>();
        var names = new List<string>();
        try
        {
            foreach (var m in made)
            {
                // a result that isn't in our folder was put where it is on purpose; it's listed, but not ours to take away
                if (!m.StartsWith(_work + Path.DirectorySeparatorChar, Names)) { others.Add(new(m, Paths.SizeOf(m), Landing.TimeOf(m))); continue; }
                var part = PartOf(f, parts.Count);
                parts.Add(part);
                Landing.Copy(m, part, _kept, _cts.Token);
                moves.Add(new(part, m, Landing.Print(part) ?? throw new IOException(L.En("No result came out")), Landing.TimeOf(part)));
                Landing.Remove(m);
            }
            Crash("copied");
            lock (_names)
                for (int k = 0; k < moves.Count; k++) moves[k] = moves[k] with { To = Free(target, moves[k].To, Directory.Exists(moves[k].Part), _names) };
            names.AddRange(moves.Select(m => m.To));
            if (moves.Count > 0) Write(new() { Say = "moving", Index = f.Index, To = moves }, sure: true);
            Crash("staged");
            await _placing.WaitAsync();
            try
            {
                var here = new List<Move>();
                try { Finish(f, moves, here, others); }
                catch { foreach (var m in here) Landing.Remove(m.To); throw; } // a result in pieces is none
            }
            finally { _placing.Release(); }
        }
        catch (Exception ex)
        {
            foreach (var p in parts) Landing.Remove(p);
            if (ex is OperationCanceledException && _cts.IsCancellationRequested) return;
            throw;
        }
        finally { lock (_names) _names.ExceptWith(names); }
        Turn_(f, FileState.Done, null);
    }

    /// <summary>Give the pieces their names; <paramref name="here"/> has the ones that have it already, and gets the others.</summary>
    void Finish(BatchFile f, List<Move> moves, List<Move> here, List<Made>? others = null)
    {
        for (int k = 0; k < moves.Count; k++)
        {
            if (here.Contains(moves[k])) continue;
            int at = k;
            void Held()
            {
                moves[at] = moves[at] with { Held = Landing.TimeOf(moves[at].To) };
                Write(new() { Say = "moving", Index = f.Index, To = moves }, sure: true);
                Crash("held");
            }
            while (!Landing.Rename(moves[k].Part, moves[k].To, Held))
            {
                // somebody else took the name in between
                lock (_names)
                {
                    var next = Free(TargetOf(f), moves[k].To, Directory.Exists(moves[k].Part), _names);
                    moves[k] = moves[k] with { To = next, Held = 0 };
                    // stays taken until the batch ends: only a number is lost
                }
                Write(new() { Say = "moving", Index = f.Index, To = moves }, sure: true);
            }
            here.Add(moves[k]);
            Crash("half");
        }
        Crash("moved");
        Write(new() { Say = "done", Index = f.Index, Out = f.Outs = [.. others ?? [], .. moves.Select(m => new Made(m.To, Paths.SizeOf(m.To), m.Time, m.Print))] });
    }

    static string Free(string dir, string made, bool folder, HashSet<string> taken)
    {
        var name = Path.GetFileName(made);
        string ext = folder ? "" : Path.GetExtension(name), stem = folder ? name : Path.GetFileNameWithoutExtension(name);
        for (int n = 1; ; n++)
        {
            var p = Path.Combine(dir, n == 1 ? stem + ext : $"{stem} ({n}){ext}");
            if (!Landing.Exists(p) && taken.Add(p)) return p;
        }
    }

    static readonly string? CrashAt = Environment.GetEnvironmentVariable("CONVERTINO_QUEUE_CRASH");
    static int _crashes;

    /// <summary>Tests: CONVERTINO_QUEUE_CRASH=staged:3 ends the process on the spot the third time it gets there.</summary>
    static void Crash(string at)
    {
        if (CrashAt?.Split(':') is not [var where, var n] || where != at || Interlocked.Increment(ref _crashes) < int.Parse(n)) return;
        System.Diagnostics.Process.GetCurrentProcess().Kill();
        Thread.Sleep(Timeout.Infinite); // a Mac takes a moment, and nothing may happen in it
    }

    void Fail(BatchFile f, string why) { Write(new() { Say = "failed", Index = f.Index, Why = why }); Turn_(f, FileState.Failed, why); }
    void Nothing(BatchFile f, string? why) { Write(new() { Say = "nothing", Index = f.Index, Why = why }); Turn_(f, FileState.Nothing, why); }

    void Turn_(BatchFile f, FileState state, string? why)
    {
        f.Why = why;
        f.State = state;
        (f.Deaths, f.Begun) = (0, false);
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
            (f.Why, f.State, f.Room, f.GivenUp, f.Deaths) = (null, FileState.Waiting, null, false, 0);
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
        Landing.Remove(_work);
    }

    /// <summary>The app is closing: like a crash, only tidier. The journal already says what is done.</summary>
    internal void Quit()
    {
        // first of all: a computer that shuts down may not wait for the rest, and what was at work isn't to blame for that
        if (_lock != null) Write(new() { Say = "stopped" });
        _quit = true;
        _cts.Cancel();
        if (Ended.IsCompleted) Close();
    }

    internal void Close()
    {
        lock (_gate)
        {
            try { _journal?.Dispose(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error($"queue {Id}: closing the journal", ex); } // a full disk must not keep the app from closing
            _journal = null;
        }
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

    /// <summary>Take back what the batch made, but only what is still exactly as it was made, down to every file in a folder. The rest is in <see cref="Kept"/>.</summary>
    internal void DeleteResults()
    {
        foreach (var f in Files)
            foreach (var o in f.Outs)
                if (In(TargetOf(f), o.Path) && !IsSource(o.Path) && Landing.Is(o.Path, o.Print, o.Time, exact: true)) Landing.Remove(o.Path);
                else if (Landing.Exists(o.Path)) Kept.Add(o.Path);
        ResultsGone = true;
    }

    /// <summary>Results that stayed although they were to go: somebody has worked on them since, or it can't be told.</summary>
    internal List<string> Kept { get; } = [];

    /// <summary>Off the list and off the disk.</summary>
    internal void Delete()
    {
        Landing.Remove(_work);
        Close();
        if (_kept) foreach (var ext in new[] { ".json", ".log", ".ask", ".lock" }) Landing.Remove(FileOf(Id, ext));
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
        SweepAway();
        foreach (var id in Stored())
            if (Open(id) is { Elsewhere: false, State: BatchState.Finished } b && (b.Failed == 0 || File.GetLastWriteTimeUtc(FileOf(id, File.Exists(FileOf(id, ".log")) ? ".log" : ".json")) < DateTime.UtcNow.AddDays(-14))) b.Delete();
        if (!Directory.Exists(JobQueue.WorkRoot)) return;
        foreach (var d in Directory.EnumerateDirectories(JobQueue.WorkRoot))
        {
            // the command line's small runs have no list on disk: theirs go when they're a day old
            var id = Path.GetFileName(d);
            if (File.Exists(FileOf(id, ".json"))) { using var free = TryLock(FileOf(id, ".lock")); if (free != null) Landing.Remove(d); }
            else if (Directory.GetLastWriteTimeUtc(d) < DateTime.UtcNow.AddDays(-1)) Landing.Remove(d);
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
