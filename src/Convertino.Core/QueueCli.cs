using System.Runtime.InteropServices;

namespace Convertino;

/// <summary>Many files on the command line, one by one under the hood (<see cref="Batch"/>), and <c>convertino queue</c>.</summary>
static class QueueCli
{
    public const string Usage = """
        usage: convertino queue list [<id>]                      batches that are running, paused, cut short or have failures
               convertino queue pause | resume | retry [<id>]    retry: the failed files once more
               convertino queue cancel [<id>] [--delete-results] results stay unless you say otherwise
        without an id: the only batch there is
        """;

    /// <summary>
    /// Every file gets its turn whatever happens to the others; results are printed in the order of the files, a failure as
    /// "error: name: why". Exit code 0, 1 when something failed, 130 after Ctrl+C. From the size on where a drop becomes a
    /// batch it is also kept on disk: Ctrl+C, a crash or a reboot leave a list that "convertino queue resume" goes on with.
    /// </summary>
    public static Task<int> Run(PetalAction action, List<string> files, TextWriter o, string place) =>
        Work(Batch.Create(action, files, place, "cli", kept: JobQueue.Takes(action, files)), o);

    static async Task<int> Work(Batch b, TextWriter o)
    {
        bool kept = File.Exists(Path.Combine(JobQueue.Folder, b.Id + ".json")), stopped = false;
        var fresh = b.Files.Where(f => f.State is FileState.Waiting || f.GivenUp).ToList();
        ConsoleCancelEventHandler h = (_, e) => { e.Cancel = !stopped; stopped = true; b.Quit(); };
        int next = 0;
        void Say()
        {
            lock (fresh)
                for (; next < fresh.Count && fresh[next].State is FileState.Done or FileState.Nothing or FileState.Failed; next++)
                {
                    var f = fresh[next];
                    foreach (var x in f.Outs) o.WriteLine(x.Path);
                    if (f.State == FileState.Failed) o.WriteLine($"error: {Path.GetFileName(f.Path)}: {f.Why}");
                }
        }
        b.Turned = _ => Say();
        Console.CancelKeyPress += h;
        // the terminal is closed, the computer shuts down
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Leave);
        using var hup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, Leave);
        void Leave(PosixSignalContext c) { c.Cancel = !stopped; stopped = true; b.Quit(); }
        try { await b.Run(null); }
        catch { b.Close(); if (!kept) b.Delete(); throw; }
        finally { Console.CancelKeyPress -= h; }
        if (stopped)
        {
            if (kept) o.WriteLine($"stopped: {b.Done + b.Failed} of {b.Files.Count} done. Go on with: convertino queue resume {b.Id}, or let it go with: convertino queue cancel {b.Id}");
            else b.Delete();
            return 130;
        }
        switch (b.State)
        {
            case BatchState.Paused:
                o.WriteLine($"paused: {b.Done + b.Failed} of {b.Files.Count} done. Go on with: convertino queue resume {b.Id}");
                b.Close();
                return 0;
            case BatchState.Cancelled:
                o.WriteLine($"cancelled: {b.Done} of {b.Files.Count} were done");
                b.Delete();
                return 1;
        }
        int failed = b.Failed;
        o.WriteLine(failed > 0 ? $"{b.Done} of {b.Files.Count} done, {failed} failed" + (kept ? $". Try those again with: convertino queue retry {b.Id}" : "") : Summary(b));
        if (failed > 0 && kept) b.Close(); else b.Delete();
        return failed > 0 ? 1 : 0;
    }

    static string Summary(Batch b)
    {
        var done = b.Files.Where(f => f.State == FileState.Done).ToList();
        if (done.Count == 0) return b.Files.Find(f => f.Why != null)?.Why ?? "nothing to do";
        // a petal about size answers with the sizes
        if (b.Info.Action is not ("compress" or "vcompress" or "messenger") && !b.Info.Action.StartsWith("fit-", StringComparison.Ordinal)) return L.N(done.Sum(f => f.Outs.Count), "{0} file", "{0} files");
        long before = b.Files.Sum(f => f.Size), after = before - done.Sum(f => f.Size - f.OutBytes);
        return $"{Paths.HumanSize(before)} → {Paths.HumanSize(after)}  (−{Math.Max(0, 100 - after * 100.0 / Math.Max(1, before)):0}%)";
    }

    public static async Task<int> Command(string[] a, TextWriter o)
    {
        bool results = a.Contains("--delete-results");
        a = [.. a.Where(x => x != "--delete-results")];
        if (a.Length is 0 or > 2 || a[0] is not ("list" or "pause" or "resume" or "retry" or "cancel") || results && a[0] != "cancel") { o.WriteLine(Usage); return 2; }
        Batch.SweepAway();
        var all = JobQueue.All();
        if (a.Length == 2 && all.All(b => b.Id != a[1])) { o.WriteLine($"no batch called {a[1]} - see: convertino queue list"); return 2; }
        if (a.Length == 2) all.RemoveAll(b => b.Id != a[1]);
        if (all.Count == 0) { o.WriteLine("the queue is empty"); return a[0] == "list" ? 0 : 2; }
        if (a[0] == "list")
        {
            foreach (var b in all)
            {
                o.WriteLine($"{b.Id}  {b.Title}  {b.Status(file: false)}");
                foreach (var f in b.Files.Where(f => f.State == FileState.Failed).Take(a.Length == 2 ? int.MaxValue : 5)) o.WriteLine($"    {f.Path}: {f.Why}");
                if (a.Length == 1 && b.Failed > 5) o.WriteLine($"    and {b.Failed - 5} more: convertino queue list {b.Id}");
            }
            return 0;
        }
        if (all.Count > 1) { o.WriteLine($"which one? {string.Join("  ", all.Select(b => b.Id))}"); return 2; }
        var it = all[0];
        // somebody works on it, or the desktop app is there to: a request, and a short wait until it's taken
        if (it.Elsewhere || a[0] is "resume" or "retry" && it.Info.From == "app" && JobQueue.AppRuns())
        {
            JobQueue.Request(it.Id, results ? "cancel-results" : a[0]);
            var ask = Path.Combine(JobQueue.Folder, it.Id + ".ask");
            for (int i = 0; i < 100 && File.Exists(ask); i++) await Task.Delay(100);
            if (File.Exists(ask)) { File.Delete(ask); o.WriteLine("error: nobody answered; the batch may be busy with a long file"); return 1; }
            o.WriteLine($"{a[0]}: {it.Id}");
            return 0;
        }
        switch (a[0])
        {
            case "pause": o.WriteLine("it isn't running"); return 1;
            case "cancel":
                if (!it.Take()) { o.WriteLine("error: another Convertino has just taken it"); return 1; }
                it.Stop(results);
                it.End();
                it.Delete();
                o.WriteLine($"cancelled: {it.Done} of {it.Files.Count} were done{(results ? ", and their results are gone again" : "")}");
                foreach (var k in it.Kept) o.WriteLine($"kept, it isn't as it was made: {k}");
                return 0;
            default:
                if (!it.Take()) { o.WriteLine("error: another Convertino has just taken it"); return 1; }
                if (a[0] == "retry") it.Again();
                if (it.Left == 0) { it.Close(); o.WriteLine(it.Failed > 0 ? $"nothing left to do; {it.Failed} failed: convertino queue retry {it.Id}" : "nothing left to do"); return it.Failed > 0 ? 1 : 0; }
                return await Work(it, o);
        }
    }
}
