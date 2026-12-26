using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Convertino.Services;

namespace Convertino;

/// <summary>
/// Hundreds of files on one petal. Petals that treat every file on its own (<see cref="PerFile"/>) run as a batch: one
/// job per file, a few at once where that helps, with a list on disk (AppData/queue) that outlives a crash or a restart.
/// Small drops, and petals that need all files together (one PDF, a ZIP, a contact sheet), go the old way (<see cref="Jobs"/>).
/// This class is the app's side: which batches there are, whose turn it is, the cards and the question at the start.
/// </summary>
public static class JobQueue
{
    public static string Folder => Path.Combine(Paths.AppData, "queue");

    /// <summary>
    /// Where batches work before their results move into place: the temp folder, or on Linux beside the list, because /tmp
    /// is often held in memory there and a batch of videos would fill it.
    /// </summary>
    internal static string WorkRoot => OperatingSystem.IsLinux() ? Path.Combine(Folder, "work") : Path.Combine(Paths.Temp, "batches");

    // ---------- which petals ----------

    static readonly HashSet<string> Pictures = ["compress", "meta", "half", "fithd", "gray", "messenger", "square", "rounded", "cutout", "upscale2", "upscale4", "blurfaces", "scanauto"];
    static readonly HashSet<string> OfPdf = ["compress", "searchable", "pdfimages", "pagenum", "cover", "split", "rotate", "clean"];
    static readonly HashSet<string> OfVideo = ["vcompress", "720p", "mute", "frame", "subtitles", "reels", "reelsblur", "denoise", "cleanvoice", "vocals"];
    static readonly HashSet<string> OfAudio = ["normalize", "trim", "denoise", "cleanvoice", "vocals"];
    static readonly HashSet<string> OfText = ["utf8", "lf", "crlf", "pretty", "minify", "attachments"];

    /// <summary>
    /// The list of petals that may be split into one job per file; anything not named here never is. Left out on purpose:
    /// zip, to-7z, to-tar.gz, merge, mergepdf, sheet, slideshow, cbz, compare, comparedocs, dupes, verify, join, joinvideos,
    /// burnsubs, and "PDF" / "Searchable PDF" of pictures, which bind all files into one; extract, whose archive may go on in
    /// files beside it; your own commands and plugins, which may do things a second try would repeat (upload, print);
    /// everything that ends in the clipboard or opens a window.
    /// </summary>
    static bool PerFile(Kind kind, string id)
    {
        if (id is "to-7z" or "to-tar.gz") return false;
        bool to = id.StartsWith("to-", StringComparison.Ordinal), fit = id.StartsWith("fit-", StringComparison.Ordinal);
        return kind switch
        {
            Kind.Image => to && id != "to-pdf" || fit || Pictures.Contains(id) || OfText.Contains(id), // an SVG is text too
            Kind.Pdf => to || fit || OfPdf.Contains(id),
            Kind.Video => to || fit || OfVideo.Contains(id),
            Kind.Audio => to || OfAudio.Contains(id),
            Kind.Word or Kind.Excel or Kind.Slides or Kind.Text or Kind.Markdown or Kind.Data or Kind.Web or Kind.Book or Kind.Comic or Kind.Mail or Kind.Font
                or Kind.Drawing or Kind.Model or Kind.Map or Kind.Contact or Kind.Notebook or Kind.Code or Kind.Subtitles => to || OfText.Contains(id),
            _ => false,
        };
    }

    /// <summary>
    /// The catalogue's last step: set <see cref="PetalAction.PerFile"/>. Petals made elsewhere (from a browser drop, the
    /// clipboard, an editor) or wrapped into new ones don't carry the mark, so they are never split.
    /// </summary>
    internal static Pages Mark(IReadOnlyList<string> files, Pages p)
    {
        if (files.Count == 0) return p;
        var kind = Kinds.Of(files[0]);
        if (files.Any(f => Kinds.Of(f) != kind)) return p;
        foreach (var a in p.Convert.Concat(p.Tools).Concat(p.More).Concat(p.MoreFormats)) a.PerFile = !a.Interactive && !a.Quick && PerFile(kind, a.Id);
        if (p.Recipes.Count > 0)
            foreach (var r in Recipes.Load().Recipes)
                if (p.Recipes.Find(a => a.Id == Recipes.IdOf(r)) is { } a) a.PerFile = Splits(files, r);
        return p;
    }

    /// <summary>A recipe is per file only if every one of its steps is, for whatever kind the step before leaves behind.</summary>
    internal static bool Splits(IReadOnlyList<string> files, Recipe r)
    {
        var kind = Kinds.Of(files[0]);
        if (files.Any(f => Kinds.Of(f) != kind)) return false;
        foreach (var id in r.Steps)
        {
            if (!PerFile(kind, id)) return false;
            if (id.StartsWith("to-", StringComparison.Ordinal) && Kinds.Of("x." + id[3..]) is var k and not Kind.Other) kind = k;
        }
        return r.Steps.Count > 0;
    }

    /// <summary>AI, video, office suites and the browser: one at a time, and worth a batch sooner.</summary>
    static bool Heavy(Kind kind, string id) =>
        kind is Kind.Video or Kind.Word or Kind.Slides || id is "cutout" or "upscale2" or "upscale4" or "blurfaces" or "searchable" or "denoise" or "cleanvoice" or "vocals" or "to-srt" or "to-vtt"
        || id == "to-pdf" || kind is Kind.Audio && id == "to-txt" || id.StartsWith("recipe-", StringComparison.Ordinal);

    /// <summary>
    /// Small texts turned into other texts by our own code. The conversion is nothing; what takes time is waiting for the disk to
    /// say that each result is really there, and many can wait at once.
    /// </summary>
    static bool Light(Kind kind, string id, IReadOnlyList<BatchFile> files) =>
        (id is "utf8" or "lf" or "crlf" or "pretty" or "minify" || id is "to-json" or "to-jsonl" or "to-yaml" or "to-toml" or "to-xml" or "to-csv" && files.All(f => kind == Kind.Data || Kinds.Ext(f.Path) is "csv" or "tsv"))
        && files.All(f => f.Size <= 1 << 20);

    /// <summary>How many files of this petal run at once: pictures on half the processor, sound a few, the rest one by one.</summary>
    internal static int Slots(Kind kind, string id, IReadOnlyList<BatchFile> files)
    {
        if (int.TryParse(Environment.GetEnvironmentVariable("CONVERTINO_QUEUE_SLOTS"), out var n) && n > 0) return n;
        if (Heavy(kind, id)) return 1;
        if (Light(kind, id, files)) return Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
        // these encoders use many threads (and much memory) for one picture already
        if (kind == Kind.Image && id is "to-avif" or "to-heic" or "to-jxl") return Math.Clamp(Environment.ProcessorCount / 5, 1, 3);
        return kind switch { Kind.Image => Math.Clamp(Environment.ProcessorCount / 2, 1, 8), Kind.Audio => Math.Clamp(Environment.ProcessorCount / 4, 1, 4), _ => 1 };
    }

    /// <summary>
    /// Microsoft Office takes seconds to start, so it is handed ten documents at a time. Only where each gives exactly
    /// one result, in order: that is how a failure is pinned on its file.
    /// </summary>
    internal static int Together(Kind kind, string id)
    {
        if (int.TryParse(Environment.GetEnvironmentVariable("CONVERTINO_QUEUE_TOGETHER"), out var n) && n > 0) return n; // tests
        if (kind is not (Kind.Word or Kind.Slides or Kind.Excel or Kind.Text or Kind.Pdf) || Environment.GetEnvironmentVariable("CONVERTINO_NO_OFFICE") == "1") return 1;
        if (Platform.Current.Office is not { Name: "Microsoft Office" } office || !office.Supports(kind)) return 1;
        return id is "to-pdf" or "to-docx" or "to-doc" or "to-rtf" or "to-odt" or "to-ods" or "to-pptx" or "to-odp" || kind == Kind.Word && id is "to-txt" or "to-html" ? 10 : 1;
    }

    /// <summary>From how many files a drop becomes a batch. Above 24 the flower prepares nothing ahead (<see cref="Preview"/>), so there is no ready result to lose.</summary>
    static int From(Kind kind, string id) =>
        int.TryParse(Environment.GetEnvironmentVariable("CONVERTINO_QUEUE_FROM"), out var n) && n > 0 ? n : Heavy(kind, id) ? 10 : 25;

    /// <summary>Whether this drop is a batch: a marked petal, enough files, all of them the user's own (nothing in our temp folder, which goes after the drop).</summary>
    public static bool Takes(PetalAction a, IReadOnlyList<string> files) =>
        a.PerFile && files.Count >= From(Kinds.Of(files[0]), a.Id) && files.All(File.Exists) && !files.Any(InTemp);

    static bool InTemp(string f) => Path.GetFullPath(f).StartsWith(Path.GetFullPath(Paths.Temp) + Path.DirectorySeparatorChar, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    /// <summary>The petal a stored id stands for, for the same files: the way it is found when a batch goes on after a restart.</summary>
    internal static PetalAction? Resolve(string id, IReadOnlyList<string> files)
    {
        if (Catalog.All(files).FirstOrDefault(a => a.Id == id) is { } a) return a.PerFile ? a : null;
        if (FitSize.ById(id, files) is not { } own) return null; // a size typed by hand isn't in the catalogue
        own.PerFile = files.Select(Kinds.Of).Distinct().Count() == 1 && PerFile(Kinds.Of(files[0]), id);
        return own.PerFile ? own : null;
    }

    // ---------- the app's batches ----------

    static readonly object Gate = new();
    static readonly List<Batch> Mine = [];
    static FileStream? _app;
    static FileSystemWatcher? _requests;
    static bool _closing;

    /// <summary>A batch came, went or changed its state (not every step of progress). Any thread.</summary>
    public static event Action? Changed;

    /// <summary>A drop on a petal. False: not one for the queue, run it the usual way.</summary>
    internal static async Task<bool> Start(PetalAction action, IReadOnlyList<string> files, ScreenPoint where)
    {
        if (!action.PerFile || files.Count < 2) return false;
        Batch? b = await Task.Run(() =>
        {
            try
            {
                if (!Takes(action, files) || Resolve(action.Id, files) is not { } again) return null;
                return Batch.Create(again, files, Output.For(action), "app", where);
            }
            catch (Exception ex) { Log.Error("queue: start", ex); return null; } // no list on disk is no reason to refuse the drop
        });
        if (b == null) return false;
        Run(b);
        return true;
    }

    /// <summary>Put a batch in line: one light and one heavy at a time, in the order they came.</summary>
    static void Run(Batch b)
    {
        lock (Gate) if (!Mine.Contains(b)) Mine.Add(b);
        b.Changed = () => Changed?.Invoke();
        b.State = BatchState.Waiting;
        _ = Next();
        Changed?.Invoke();
        if (b.Card is not { Open: true }) (b.Card = new BatchCard(b)).Show(); // one that was paused still has its card
    }

    static async Task Next()
    {
        List<Batch> start = [];
        lock (Gate)
        {
            if (_closing) return;
            foreach (bool heavy in new[] { false, true })
                if (!Mine.Any(b => b.IsHeavy == heavy && b.State is BatchState.Running) && Mine.Find(b => b.IsHeavy == heavy && b.State == BatchState.Waiting) is { } next)
                {
                    next.State = BatchState.Running; // taken, before anybody else looks
                    start.Add(next);
                }
        }
        await Task.WhenAll(start.Select(b => Task.Run(async () =>
        {
            try { await b.Run(Ask(b)); }
            catch (Exception ex) { Log.Error($"queue {b.Id}", ex); b.Trouble(ex); }
            Ended(b);
            OnRequest(b.Id); // one that came while it was stopping
            _ = Next();
        })));
    }

    /// <summary>Is a batch of this petal's kind that is Heavy ahead of others? See <see cref="Batch.IsHeavy"/>.</summary>
    internal static bool IsHeavy(Kind kind, string id) => Heavy(kind, id);

    static Func<string, string, string, string, string?, Task<bool>> Ask(Batch b) => (title, text, yes, no, tip) =>
    {
        var ui = Platform.Current.Ui;
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.Post(async () =>
        {
            try { answer.TrySetResult(await ui.Ask(b.Where, title, text, b.Info.Icon, yes, no, tip)); }
            catch (Exception ex) { answer.TrySetException(ex); }
        });
        return answer.Task;
    };

    /// <summary>What a batch leaves in Recent and the activity: one action, as many files as it did. Again after a retry, for the new ones only.</summary>
    static void Ended(Batch b)
    {
        if (b.TakeUncounted() is { Count: > 0 } fresh)
        {
            var job = new Job { Inputs = [.. fresh.Select(f => f.Path)], Action = b.Action, Saved = Math.Max(0, fresh.Sum(f => f.Outs.Count > 0 && f.OutBytes > 0 ? f.Size - f.OutBytes : 0)) };
            job.Outputs.AddRange(fresh.SelectMany(f => f.Outs).Select(o => o.Path));
            _ = Task.Run(() => Stats.Record(job));
            if (job.Outputs.Count > 0) Platform.Current.Ui.Post(() => Settings.Current.AddRecent(job.Outputs[0], b.Action.EnglishVerb));
        }
        if (b.State == BatchState.Cancelled || b.State == BatchState.Finished && b.Failed == 0) Forget(b); // failures stay in the list, to be tried again
        Changed?.Invoke();
    }

    static void Forget(Batch b)
    {
        lock (Gate) Mine.Remove(b);
        b.Delete();
    }

    /// <summary>Every batch there is, the command line's included, newest last.</summary>
    public static List<Batch> All()
    {
        List<Batch> list;
        lock (Gate) list = [.. Mine];
        list.AddRange(Batch.Stored().Where(id => list.All(b => b.Id != id)).Select(Batch.Open).OfType<Batch>());
        return [.. list.OrderBy(b => b.Info.Created)];
    }

    // ---------- buttons (and the command line) ----------

    public static void Pause(Batch b) => Do(b, "pause");
    public static void Resume(Batch b) => Do(b, "resume");
    public static void Retry(Batch b) => Do(b, "retry");
    /// <summary>Stop for good. The files that are ready stay; <paramref name="results"/>: take them away too. A batch that has ended leaves the list.</summary>
    public static void Cancel(Batch b, bool results = false) => Do(b, results ? "cancel-results" : "cancel");

    static void Do(Batch b, string verb)
    {
        bool mine;
        lock (Gate) mine = Mine.Contains(b);
        // somebody else's run (convertino in a terminal): it reads its requests itself
        if (!mine && b.Elsewhere) { Request(b.Id, verb); return; }
        _ = Task.Run(() =>
        {
            try
            {
                switch (verb)
                {
                    case "pause": b.Pause(); break;
                    case "resume" or "retry":
                        if (verb == "retry") b.Again();
                        if (b.State is BatchState.Running or BatchState.Pausing) b.Unpause();
                        else if (b.State != BatchState.Waiting && b.Take()) { Run(b); return; }
                        break;
                    default:
                        b.Stop(verb == "cancel-results");
                        if (b.State is not (BatchState.Running or BatchState.Pausing)) { if (b.Take()) { b.End(); Ended(b); } _ = Next(); }
                        break;
                }
            }
            catch (Exception ex) { Log.Error($"queue {verb} {b.Id}", ex); }
            Changed?.Invoke();
        });
    }

    internal static void Request(string id, string verb)
    {
        var f = Path.Combine(Folder, id + ".ask");
        Landing.PrivateText(f + ".tmp", verb);
        File.Move(f + ".tmp", f, true);
    }

    /// <summary>What another process asked of a batch, once.</summary>
    internal static string? TakeRequest(string id)
    {
        var f = Path.Combine(Folder, id + ".ask");
        try
        {
            if (!File.Exists(f)) return null;
            var verb = File.ReadAllText(f).Trim();
            File.Delete(f);
            return verb is "pause" or "resume" or "retry" or "cancel" or "cancel-results" ? verb : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    // ---------- start and end of the app ----------

    /// <summary>The desktop app is up: look for batches a crash, a restart or Quit cut short, and ask about them. Nothing starts by itself.</summary>
    public static void AppStarted() => Task.Run(async () =>
    {
        try
        {
            Landing.PrivateFolder(Folder);
            _app = Batch.TryLock(Path.Combine(Folder, "app.lock"));
            Batch.Sweep();
            _requests = new FileSystemWatcher(Folder, "*.ask") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            FileSystemEventHandler h = (_, e) => OnRequest(Path.GetFileNameWithoutExtension(e.FullPath));
            _requests.Created += h;
            _requests.Renamed += (_, e) => OnRequest(Path.GetFileNameWithoutExtension(e.FullPath));
            _requests.EnableRaisingEvents = true;
            // what the command line left is its own business: it stays in the list, without a question
            var cut = All().Where(b => !b.Elsewhere && b.Info.From == "app" && b.State == BatchState.Interrupted && b.Left > 0).ToList();
            if (cut.Count == 0) return;
            lock (Gate) Mine.AddRange(cut);
            Changed?.Invoke();
            var ui = Platform.Current.Ui;
            ui.Post(async () =>
            {
                // answered elsewhere meanwhile (the panel, a terminal): the card goes, or asks about the rest
                while (cut.Where(b => b.State == BatchState.Interrupted).ToList() is { Count: > 0 } open)
                {
                    var gone = new CancellationTokenSource();
                    void Look() { if (open.Exists(b => b.State != BatchState.Interrupted)) gone.Cancel(); }
                    Changed += Look;
                    bool go;
                    try
                    {
                        Look();
                        go = await ui.Ask(new ScreenPoint(0, 0), L.T("Queue"), L.N(open.Sum(b => b.Left), "Go on with {0} file?", "Go on with {0} files?"),
                            open[0].Info.Icon, L.T("Continue"), L.T("Not now"), string.Join("\n", open.Select(b => L.Saved(b.Info.EnglishVerb))), gone.Token);
                    }
                    finally { Changed -= Look; }
                    if (go) foreach (var b in open.Where(b => b.State == BatchState.Interrupted)) Resume(b);
                    if (go || !gone.IsCancellationRequested) return;
                }
            });
        }
        catch (Exception ex) { Log.Error("queue: at start", ex); }
    });

    static void OnRequest(string id)
    {
        Batch? b;
        lock (Gate) b = Mine.Find(x => x.Id == id);
        if (b is { State: BatchState.Running or BatchState.Pausing }) return; // a batch at work looks for itself
        b ??= Batch.Open(id);
        if (b == null || b.Elsewhere || TakeRequest(id) is not { } verb) return;
        lock (Gate) if (Mine.All(x => x.Id != id)) Mine.Add(b);
        Do(b, verb);
    }

    /// <summary>A batch is at work or in line.</summary>
    public static bool Working { get { lock (Gate) return Mine.Any(b => b.State is BatchState.Waiting or BatchState.Running or BatchState.Pausing); } }

    /// <summary>The app is closing: stop where we are. Files in the works are dropped, the list stays for the next start.</summary>
    public static void Shutdown()
    {
        List<Batch> all;
        lock (Gate) { _closing = true; all = [.. Mine]; }
        foreach (var b in all) b.Quit();
        // the work folders are ours alone; what still holds on to one is swept at the next start
        Task.WaitAll([.. all.Select(b => b.Ended)], 3000);
        _requests?.Dispose();
        _app?.Dispose();
    }

    /// <summary>Is the desktop app running? Then it takes the requests.</summary>
    internal static bool AppRuns()
    {
        var f = Path.Combine(Folder, "app.lock");
        if (!File.Exists(f)) return false;
        using var l = Batch.TryLock(f);
        return l == null;
    }
}

/// <summary>What a batch's card shows while it runs.</summary>
/// <param name="Line">Count, time left and the file at work, the parts that matter most first: what doesn't fit is cut off at its end.</param>
public sealed record BatchLook(string Title, string Line, double Progress, bool Paused);

/// <summary>The card of one batch. Made by the UI (<see cref="IJobUi.Batch"/>); all calls on the UI thread.</summary>
public interface IBatchView
{
    void Update(BatchLook look);
    void Done(string title, string text, IReadOnlyList<string> outputs, string? icon, bool error, string? button, Action? onButton);
    void Dismiss();
}

/// <summary>Keeps a batch's card up to date: progress a few times a second, and at the end what came of it.</summary>
sealed class BatchCard(Batch b)
{
    IBatchView? _view;
    Timer? _tick;

    public bool Open => _tick != null;

    public void Show()
    {
        var ui = Platform.Current.Ui;
        ui.Post(() =>
        {
            _view = ui.Batch(b.Where, b.Info.Icon,
                () => { if (b.State is BatchState.Pausing or BatchState.Paused) JobQueue.Resume(b); else JobQueue.Pause(b); },
                () => JobQueue.Cancel(b));
            _view?.Update(b.Look());
        });
        _tick = new Timer(_ => ui.Post(Tick), null, 300, 300);
    }

    void Tick()
    {
        if (_tick == null) return;
        if (b.State is BatchState.Running or BatchState.Pausing or BatchState.Waiting or BatchState.Paused) { _view?.Update(b.Look()); return; }
        _tick.Dispose();
        _tick = null;
        switch (b.State)
        {
            case BatchState.Cancelled: Cancelled(); break;
            case BatchState.Finished: Finished(); break;
            default: _view?.Dismiss(); break;
        }
    }

    async void Cancelled()
    {
        _view?.Dismiss();
        var made = b.Files.Where(f => f.Outs.Count > 0).ToList();
        if (b.ResultsGone) { Kept(); return; }
        if (made.Count == 0 || _view == null) return;
        try
        {
            bool keep = await Platform.Current.Ui.Ask(b.Where, L.T("Stopped"), L.N(made.Count, "Keep the {0} file that is ready?", "Keep the {0} files that are ready?"), b.Info.Icon, L.T("Keep"), L.T("Delete"), null);
            if (!keep) { await Task.Run(b.DeleteResults); Kept(); }
        }
        catch (Exception ex) { Log.Error("queue: keep results", ex); }
    }

    /// <summary>What was to be deleted and wasn't, because it's no longer what the batch made; a click shows it.</summary>
    void Kept()
    {
        if (b.Kept.Count == 0) return;
        var names = string.Join(", ", b.Kept.Take(3).Select(Path.GetFileName)) + (b.Kept.Count > 3 ? ", …" : "");
        Platform.Current.Ui.Batch(b.Where, b.Info.Icon, () => { }, () => { })?.Done(L.N(b.Kept.Count, "{0} file kept", "{0} files kept"), L.T("Changed since: {0}", names), b.Kept, b.Info.Icon, false, null, null);
    }

    void Finished()
    {
        if (b.Failed == 0 && !Settings.Current.Notifications) { _view?.Dismiss(); return; }
        var outs = b.Files.SelectMany(f => f.Outs).Select(o => o.Path).ToList();
        var (title, text) = b.Verdict();
        _view?.Done(title, text, outs, b.Info.Icon, b.Failed > 0, b.Failed > 0 ? L.T("Retry") : null, () => JobQueue.Retry(b));
    }
}
