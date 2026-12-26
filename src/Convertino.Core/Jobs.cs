namespace Convertino;

/// <summary>Runs a petal's action in the background and drives its progress card.</summary>
public static class Jobs
{
    /// <param name="ready">The flower's run of this petal, if it already started one while the petal was hovered (<see cref="Preview"/>).</param>
    public static async Task Start(PetalAction action, IReadOnlyList<string> files, ScreenPoint where, Preview.Handoff? ready = null)
    {
        Interlocked.Increment(ref _running);
        try { await Work(action, files, where, ready); }
        finally { Interlocked.Decrement(ref _running); }
    }

    static int _running;

    /// <summary>A petal is at work, whether or not its card is still open: the app may not start itself again now.</summary>
    public static bool Working => Volatile.Read(ref _running) > 0;

    static async Task Work(PetalAction action, IReadOnlyList<string> files, ScreenPoint where, Preview.Handoff? ready)
    {
        if (ready == null && await JobQueue.Start(action, files, where)) return; // hundreds of files, each on its own: a batch
        var ui = Platform.Current.Ui;
        var cts = new CancellationTokenSource();
        IJobView? view = null;
        double lastProgress = 0;
        bool finished = false, fetching = false;   // fetching: an editor said yes to a model download, which deserves a card
        bool notify = Settings.Current.Notifications;
        files = files.Select(Path.GetFullPath).ToList();

        void EnsureView()
        {
            if (view != null || action.Interactive && !fetching && !finished) return; // an editor is its own window; what came out of it gets a card
            view = ui.Show(action, files, where);
            view.OnCancel = () => cts.Cancel();
            view.Progress(lastProgress);
        }

        bool asking = false;
        var job = new Job
        {
            Inputs = files,
            Action = action,
            Where = where,
            Ask = async (title, text, yes, no, tip) =>
            {
                var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                ui.Post(async () =>
                {
                    asking = true;
                    try { answer.TrySetResult(await ui.Ask(where, title, text, action.Icon, yes, no, tip)); }
                    catch (Exception ex) { answer.TrySetException(ex); }
                    asking = false;
                    if (answer.Task is { IsCompletedSuccessfully: true, Result: true } && !finished) { fetching = true; EnsureView(); }
                });
                return await answer.Task;
            },
            HideCard = () => ui.Post(() => { fetching = false; if (action.Interactive) { view?.Dismiss(); view = null; } }),
            Token = cts.Token,
            OnProgress = p => ui.Post(() => { lastProgress = p; view?.Progress(p); }),
            Place = Output.For(action),
        };

        // only show a progress card if the work is noticeable
        if (!action.Quick && !action.Interactive)
            _ = Task.Delay(450).ContinueWith(_ => ui.Post(() => { if (!finished && !asking) EnsureView(); }));

        Exception? error = null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (ready != null && await ready.Into(job)) { }
            else if (action.Interactive) await action.Run(job);
            else await Task.Run(() => action.Run(job), cts.Token);
        }
        catch (OperationCanceledException) { job.Silent = true; }
        catch (Exception ex) { error = ex; Log.Error($"job {action.Id}", ex); }
        // "Save results": into a subfolder or a fixed folder instead of beside the original
        if (error == null && !cts.IsCancellationRequested) await Task.Run(() => Output.Place(job));
        finished = true;
        Log.Info($"job {action.Id} {(error == null ? "ok" : "failed")} in {sw.ElapsedMilliseconds} ms → {string.Join(" | ", job.Outputs)}");

        if (cts.IsCancellationRequested)
        {
            foreach (var o in job.Outputs) TryDelete(o);
            view?.Dismiss();
            return;
        }
        if (error == null && job.Outputs.Count == 0 && (job.Silent || action.Interactive && !job.Failed && job.Summary == null && job.Title == null)) { view?.Dismiss(); return; }

        if (job.Outputs.Count > 0) Settings.Current.AddRecent(job.Outputs[0], action.EnglishVerb);
        if (error == null) _ = Task.Run(() => Stats.Record(job));
        if (!notify && error == null && !job.Failed) { view?.Dismiss(); return; }

        EnsureView();
        if (view == null) return;
        if (error != null)
        {
            view.Failed(L.T("Couldn't {0:l}", action.Verb), Friendly(error), action.Icon);
            return;
        }
        if (job.Failed)
        {
            view.Failed(job.Title ?? L.T("Couldn't {0:l}", action.Verb), job.Summary ?? "", action.Icon);
            return;
        }
        if (job.Summary == null && job.Outputs.Count > 0) job.Summary = Services.Images.SizeSummary(job);
        string title = job.Title ?? (job.Outputs.Count == 1 ? Path.GetFileName(job.Outputs[0]) : L.N(job.Outputs.Count, "{0} file ready", "{0} files ready"));
        view.Done(title, job.Summary ?? "", job.Outputs, action.Icon);
    }

    /// <summary>Headless run for the command line. Returns the job (outputs / summary) or throws.</summary>
    public static async Task<Job> RunHeadless(PetalAction action, IReadOnlyList<string> files, Action<double>? progress = null, string? place = null, CancellationToken ct = default)
    {
        var job = new Job { Inputs = files.Select(Path.GetFullPath).ToList(), Action = action, Token = ct, OnProgress = progress, Place = place };
        await Task.Run(() => action.Run(job));
        if (job.Summary == null && job.Outputs.Count > 0) job.Summary = Services.Images.SizeSummary(job);
        return job;
    }

    /// <summary>What went wrong, for the person, in the UI language.</summary>
    public static string Friendly(Exception ex) => Cut(L.Saved(Reason(ex)));

    static string Cut(string msg) => msg.Length > 140 ? msg[..140] + "…" : msg;

    /// <summary>The same in English, for a list that is kept (shown through <see cref="L.Saved"/>). Exceptions carry English: it's what the log gets.</summary>
    internal static string Reason(Exception ex)
    {
        var e = ex is AggregateException ae && ae.InnerException != null ? ae.InnerException : ex;
        var msg = e.Message;
        if (e is UnauthorizedAccessException) return L.En("No permission to write next to the file");
        if (e is IOException && msg.Contains("being used")) return L.En("The file is open in another app");
        if (msg.Contains("NoDecodeDelegate") || msg.Contains("no decode delegate")) return L.En("This image format isn't supported");
        if (e is ImageMagick.MagickCorruptImageErrorException) return L.En("The picture is damaged, or it isn't a picture");
        if (e.HResult == unchecked((int)0x800401D0)) return L.En("The clipboard is locked (another app, or the screen is locked)");   // CLIPBRD_E_CANT_OPEN
        return msg;
    }

    static void TryDelete(string p)
    {
        try
        {
            if (File.Exists(p)) File.Delete(p);
            else if (Directory.Exists(p)) Directory.Delete(p, true);
        }
        catch { }
    }
}
