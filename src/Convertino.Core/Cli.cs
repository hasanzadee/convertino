using Convertino.Services;

namespace Convertino;

/// <summary>
/// Command-line front end, shared by every platform:
/// <code>
///   convertino convert photo.heic --to jpg
///   convertino run compress *.png
///   convertino actions report.pdf
/// </code>
/// </summary>
public static class Cli
{
    public static readonly string Version = typeof(Cli).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public static bool IsCommand(string[] args) =>
        args.Length > 0 && args[0] is "convert" or "run" or "pdf" or "actions" or "model" or "watch" or "preview" or "recipe" or "fetch" or "clip" or "rename" or "send" or "receive" or "plugin" or "petals" or "queue" or "lang-check" or "media" or "translate" or "speak" or "do" or "ask" or "photo-selftest" or "record-selftest" or "update" or "--help" or "-h" or "help" or "--version" or "-v" || AsksHelp(args);

    /// <summary>--help after a command explains it and does nothing else, whatever else is there.</summary>
    static bool AsksHelp(string[] args) => args.Skip(1).Any(a => a is "--help" or "-h");

    static void HelpFor(string command, TextWriter o)
    {
        string? usage = command switch
        {
            "pdf" => PdfCli.Usage + PdfPagesCli.Usage, "media" => MediaCli.Usage, "translate" => TranslateCli.Usage, "speak" => SpeakCli.Usage, "do" => AssistCli.DoUsage, "ask" => AssistCli.AskUsage, "recipe" => RecipeUsage, "watch" => WatchUsage,
            "clip" => ClipUsage, "fetch" => FetchUsage, "queue" => QueueCli.Usage, "petals" => Layouts.Usage, "plugin" => Plugins.Usage, "send" or "receive" => Services.PhoneShare.Usage,
            "rename" => Services.Renames.Usage, "update" => "usage: convertino update [--check]   install the latest release (--check: only look)" + (Package.HowToUpdate is { } how ? "\n" + how : ""), _ => null,
        };
        if (usage != null) o.WriteLine(usage); else Help(o);
    }

    public static async Task<int> Run(string[] args, TextWriter? output = null)
    {
        var o = output ?? Console.Out;
        L.Reset(); // the command line speaks English, whatever the desktop app is set to
        try
        {
            if (AsksHelp(args)) { HelpFor(args[0], o); return 0; }
            // --out <place> for convert, run and recipe run: where results go (default: next to the original)
            string? outPlace = null;
            if (args[0] is "convert" or "run" or "pdf" or "translate" or "speak" or "do" || args is ["recipe", "run", ..])
            {
                int at = Array.IndexOf(args, "--out");
                if (at > 0)
                {
                    if (at == args.Length - 1 || Output.Valid(args[at + 1]) is not { } valid)
                    {
                        o.WriteLine("--out takes beside, a subfolder name (Converted) or a full folder path");
                        return 2;
                    }
                    outPlace = valid;
                    args = [.. args.Take(at), .. args.Skip(at + 2)];
                }
            }
            switch (args[0])
            {
                case "update":
                {
                    if (Packaged.Is) { Console.WriteLine(Updates.StoreText); return 0; }
                    var r = await Updates.Latest();
                    if (r == null) { Console.Error.WriteLine("error: couldn't reach GitHub"); return 1; }
                    if (r.Version <= Updates.Current) { Console.WriteLine($"{Version} is the latest version"); return 0; }
                    Console.WriteLine($"{r.Version} is out (this is {Version}): {r.Url}");
                    if (args.Contains("--check")) return 0;
                    if (Package.HowToUpdate is { } how) { Console.WriteLine(how); return 0; }
                    if (!Updates.CanInstall(r)) { Console.Error.WriteLine("error: this copy wasn't put here by Convertino's installer, so it can't replace itself; get the new version from the link"); return 1; }
                    await Updates.Install(r);
                    Console.WriteLine("checksum ok, installing; Convertino starts again in a moment");
                    return 0;
                }
                case "lang-check":
                    return LangCheck.Run(args.Length > 1 ? args[1] : null, o);
                case "photo-selftest": // dev
                    return await Services.PhotoSelfTest.Run(args.Length > 1 ? args[1] : Path.Combine(Paths.Temp, "photo-selftest"), o);
                case "--version" or "-v":
                    o.WriteLine($"Convertino {Version}");
                    return 0;
                case "--help" or "-h" or "help":
                    Help(o);
                    return 0;
                case "actions":
                {
                    var files = Files(args.Skip(1), o);
                    if (files == null) return 2;
                    var p = Catalog.For(files);
                    o.WriteLine($"{p.Title}");
                    o.WriteLine("  convert: " + string.Join("  ", p.Convert.Select(a => $"{a.Id}")));
                    if (p.Recipes.Count > 0) o.WriteLine("  recipes: " + string.Join("  ", p.Recipes.Select(a => a.Id)));
                    if (p.Plugins.Count > 0) o.WriteLine("  plugins: " + string.Join("  ", p.Plugins.Select(a => a.Id)));
                    if (p.Tools.Count > 0) o.WriteLine("  tools:   " + string.Join("  ", p.Tools.Select(a => a.Interactive ? $"({a.Id})" : a.Id)));
                    if (p.More.Count > 0) o.WriteLine("  more:    " + string.Join("  ", p.More.Select(a => a.Interactive ? $"({a.Id})" : a.Id)));
                    if (p.MoreFormats.Count > 0) o.WriteLine("  formats: " + string.Join("  ", p.MoreFormats.Select(a => a.Id)));
                    o.WriteLine("  (ids in parentheses open an editor and need the desktop app)");
                    return 0;
                }
                case "convert":
                {
                    int to = Array.IndexOf(args, "--to");
                    if (to < 0 || to == args.Length - 1) { o.WriteLine("usage: convertino convert <files…> --to <format>"); return 2; }
                    var fmt = args[to + 1].TrimStart('.').ToLowerInvariant();
                    var rest = args.Skip(1).Where((_, i) => i + 1 != to && i + 1 != to + 1);
                    return await RunAction("to-" + fmt, rest, o, outPlace);
                }
                case "model":
                    return await Model(args.Skip(1).ToArray(), o);
                case "run":
                    if (args.Length < 3) { o.WriteLine("usage: convertino run <action-id> <files…>"); return 2; }
                    return await RunAction(args[1], args.Skip(2), o, outPlace);
                case "pdf":
                    return await PdfCli.Run(args.Skip(1).ToArray(), o, p => Files(p, o), (action, files) => RunJob(action, files, o, outPlace));
                case "media":
                    return await MediaCli.Run(args.Skip(1).ToArray(), o);
                case "translate":
                    return await TranslateCli.Run(args[1..], o, outPlace);
                case "do":
                    return await AssistCli.Do(args[1..], o, outPlace);
                case "ask":
                    return await AssistCli.Ask(args[1..], o);
                case "record-selftest": return await RecordTest.Run(args[1..]);
                case "speak":
                    return await SpeakCli.Run(args[1..], o, outPlace);
                case "watch":
                    return await Watch(args.Skip(1).ToArray(), o);
                case "preview":
                    return await PreviewCmd(args.Skip(1).ToArray(), o);
                case "recipe":
                    return await Recipe(args.Skip(1).ToArray(), o, outPlace);
                case "fetch":
                    return await FetchUrl(args.Skip(1).ToArray(), o);
                case "clip":
                    return await Clip(args.Skip(1).ToArray(), o);
                case "queue":
                    return await QueueCli.Command(args[1..], o);
                case "petals":
                    return Layouts.Command(args[1..], o);
                case "plugin":
                    return await Plugins.Command(args[1..], o);
                case "send" or "receive":
                    return await Services.PhoneShare.Command(args, o);
                case "rename":
                    return args is [_, "--selftest", var at] ? Services.Renames.SelfTest(at, o) : Services.Renames.Command(args[1..], o);
            }
        }
        catch (Exception ex)
        {
            o.WriteLine("error: " + Jobs.Friendly(ex));
            Log.Error("cli", ex);
            return 1;
        }
        return 2;
    }

    static async Task<int> RunAction(string id, IEnumerable<string> paths, TextWriter o, string? outPlace = null)
    {
        var files = Files(paths, o);
        if (files == null) return 2;
        var action = Catalog.All(files).FirstOrDefault(a => a.Id == id) ?? Services.FitSize.ById(id, files);
        if (action == null)
        {
            if (PdfCli.Instead(id) is { } instead) { o.WriteLine(instead); return 2; }
            o.WriteLine($"'{id}' isn't available for these files. Try: convertino actions {string.Join(' ', files.Select(Quote))}");
            if (Package.Lacks is { } lacks) o.WriteLine(lacks);
            return 2;
        }
        if (action.Interactive) { o.WriteLine(PdfCli.Instead(id) ?? $"'{id}' opens an editor — use the desktop app (drag + Shift)."); return 2; }
        return await RunJob(action, files, o, outPlace);
    }

    /// <summary>Results stay next to the original unless --out (or the recipe itself) says otherwise: the panel's "Save results" is for drops.</summary>
    internal static async Task<int> RunJob(PetalAction action, List<string> files, TextWriter o, string? outPlace)
    {
        if (action.PerFile && files.Count > 1) return await QueueCli.Run(action, files, o, Output.For(action, Output.Beside, outPlace));
        // Ctrl+C cancels like the card's button does, so nothing half-made stays behind; a second one ends it at once
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler h = (_, e) => { e.Cancel = !stop.IsCancellationRequested; stop.Cancel(); };
        Console.CancelKeyPress += h;
        Job job;
        try { job = await Jobs.RunHeadless(action, files, place: Output.For(action, Output.Beside, outPlace), ct: stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 130; }
        finally { Console.CancelKeyPress -= h; }
        Output.Place(job); // what a run that failed half-way did make goes there too
        foreach (var f in job.Outputs) o.WriteLine(f);
        if (!string.IsNullOrEmpty(job.Title)) o.WriteLine(job.Title);
        if (!string.IsNullOrEmpty(job.Summary)) o.WriteLine(job.Summary);
        return job.Failed ? 1 : 0;
    }

    /// <summary>
    /// What the flower works out while it's open: quick look + estimate, then the exact size, per petal.
    /// With --take &lt;id&gt; it also "drops" on that petal: the finished run is moved beside the source, as on a real drop.
    /// </summary>
    static async Task<int> PreviewCmd(string[] a, TextWriter o)
    {
        int ti = Array.IndexOf(a, "--take");
        string? take = ti >= 0 && ti + 1 < a.Length ? a[ti + 1] : null;
        bool full = a.Contains("--full") || take != null;
        var files = Files(a.Where((x, i) => x is not ("--full" or "--verbose") && (ti < 0 || (i != ti && i != ti + 1))), o);
        if (files == null) return 2;
        Settings.Current.LivePreview = true;
        if (a.Contains("--verbose")) Log.Echo = true;
        var pv = Preview.For(files);
        if (pv == null) { o.WriteLine("no live preview for these files (pictures only, all in one folder)"); return 2; }
        try { return await PreviewRun(pv, files, full, take, o); }
        finally
        {
            pv.Dispose();
            await Task.WhenAny(pv.Closed, Task.Delay(10_000)); // leave no sandbox behind in the temp folder
        }
    }

    static async Task<int> PreviewRun(Preview pv, List<string> files, bool full, string? take, TextWriter o)
    {
        var all = Catalog.All(files).ToList();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await pv.Settle(all, full);
        o.WriteLine($"{files.Count} file(s), {Paths.HumanSize(pv.InputBytes)}, worked out in {sw.ElapsedMilliseconds} ms");
        foreach (var act in all)
        {
            var l = pv.Get(act);
            if (l == null) continue;
            o.WriteLine($"  {act.Id,-12} {(l.Bgra != null ? $"look {l.W}x{l.H}" : "no look"),-14} {pv.SizeLine(l) ?? "-"}");
        }
        if (take == null) return 0;
        var action = all.FirstOrDefault(x => x.Id == take);
        var handoff = action == null ? null : pv.Take(action);
        if (action == null || handoff == null) { o.WriteLine($"nothing to take for '{take}'"); return 2; }
        var job = new Job { Inputs = files, Action = action };
        if (!await handoff.Into(job)) { o.WriteLine("handoff refused"); return 1; }
        foreach (var f in job.Outputs) o.WriteLine(f);
        if (!string.IsNullOrEmpty(job.Summary)) o.WriteLine(job.Summary);
        return 0;
    }
    const string RecipeUsage = """
        usage: convertino recipe list
               convertino recipe add <name> --steps <a,b,c> [--for <jpg,png|image>] [--out <beside|subfolder|full path>] [--icon <key>]
               convertino recipe remove <name>
               convertino recipe run <name> <files…> [--out <beside|subfolder|full path>]
        steps are petal ids from "convertino actions", e.g. fithd,to-webp,meta
        """;

    static async Task<int> Recipe(string[] a, TextWriter o, string? outPlace)
    {
        if (a.Length == 0) { o.WriteLine(RecipeUsage); return 2; }
        switch (a[0])
        {
            case "list":
            {
                var book = Recipes.Load();
                if (Recipes.Broken) o.WriteLine($"{Recipes.FilePath} can't be read - fix it, or the next change starts it afresh (the old one is kept as .bad-…)");
                if (book.Recipes.Count == 0 && book.Commands.Count == 0)
                    o.WriteLine("no recipes yet - add one with: convertino recipe add Web-ready --steps fithd,to-webp,meta");
                foreach (var r in book.Recipes)
                {
                    var (steps, problem) = Recipes.Describe(r);
                    o.WriteLine($"{r.Name}  ({Recipes.IdOf(r)})  →  {string.Join(" → ", steps)}   for {Recipes.ForText(r.For)}"
                        + (r.Out != null ? $", results {Output.Describe(r.Out)}" : ""));
                    if (problem != null) o.WriteLine($"    can't run: {problem}");
                }
                foreach (var c in book.Commands)
                    o.WriteLine($"{c.Name}  ({Recipes.IdOf(c)})  runs {c.Program} {string.Join(' ', c.Args.Select(Quote))}   for {Recipes.ForText(c.For)}"
                        + (Services.Commands.Resolve(c.Program, out var why) == null ? $"   [{why}]" : ""));
                return 0;
            }
            case "add":
            {
                if (a.Length < 2 || a[1].StartsWith("--")) { o.WriteLine(RecipeUsage); return 2; }
                var r = new Recipe { Name = a[1] };
                for (int i = 2; i < a.Length; i++)
                {
                    string? Next() => i + 1 < a.Length ? a[++i] : null;
                    switch (a[i])
                    {
                        case "--steps": r.Steps = List(Next()); break;
                        case "--for": r.For = List(Next()); break;
                        case "--out": r.Out = Next(); break;
                        case "--icon": r.Icon = Next(); break;
                        default: o.WriteLine($"unknown option {a[i]}"); o.WriteLine(RecipeUsage); return 2;
                    }
                }
                try { r = Recipes.Save(r); }
                catch (ArgumentException ex) { o.WriteLine($"can't save {r.Name}: {ex.Message}"); return 2; }
                o.WriteLine($"saved {r.Name} ({Recipes.IdOf(r)}): {string.Join(" → ", Recipes.Describe(r).Steps)}, for {Recipes.ForText(r.For)}"
                    + $", results {Output.Describe(r.Out ?? Output.Global)}");
                o.WriteLine("it's on the Recipes ring of the flower now (one flip from Convert)");
                return 0;
            }
            case "remove":
            {
                if (a.Length < 2) { o.WriteLine(RecipeUsage); return 2; }
                bool removed = Recipes.Remove(a[1]);
                o.WriteLine(removed ? $"removed {a[1]}" : $"no recipe called {a[1]}");
                return removed ? 0 : 2;
            }
            case "run":
            {
                if (a.Length < 3) { o.WriteLine(RecipeUsage); return 2; }
                if (Recipes.Find(a[1]) is not { } r) { o.WriteLine($"no recipe called {a[1]} - see: convertino recipe list"); return 2; }
                var files = Files(a.Skip(2), o);
                if (files == null) return 2;
                if (Recipes.PetalFor(r, files, out var problem) is not { } action) { o.WriteLine($"can't run {r.Name} here: {problem}"); return 2; }
                return await RunJob(action, files, o, outPlace);
            }
        }
        o.WriteLine(RecipeUsage);
        return 2;
    }

    static List<string> List(string? csv) => (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    const string WatchUsage = """
        usage: convertino watch <folder> --to <format> | --run <action> [--out <subfolder>]   watch in the foreground (Ctrl+C stops)
               convertino watch add <folder> --to <format> | --run <action> [--out <subfolder>] watched by the desktop app
               convertino watch list
               convertino watch remove <folder>
        """;

    static async Task<int> Watch(string[] a, TextWriter o)
    {
        if (a.Length == 0) { o.WriteLine(WatchUsage); return 2; }
        switch (a[0])
        {
            case "list":
            {
                var list = Watches.Load();
                if (list.Count == 0) o.WriteLine("no watched folders - add one with: convertino watch add <folder> --to pdf");
                foreach (var w in list) o.WriteLine($"{w.Path}  →  {Watches.LabelOf(w.Action)} ({w.Action}), results in {w.Out}{(Directory.Exists(w.Path) ? "" : "   [missing]")}");
                return 0;
            }
            case "remove":
            {
                if (a.Length < 2) { o.WriteLine(WatchUsage); return 2; }
                bool removed = Watches.Remove(a[1]);
                o.WriteLine(removed ? $"stopped watching {Path.GetFullPath(a[1])}" : $"not watched: {a[1]}");
                return removed ? 0 : 2;
            }
            case "add":
            {
                var wf = ParseWatch(a.Skip(1).ToArray(), o);
                if (wf == null) return 2;
                Watches.Add(wf);
                o.WriteLine($"watching {wf.Path} → {Watches.LabelOf(wf.Action)}; results go to {Path.Combine(wf.Path, wf.Out)}");
                o.WriteLine("the desktop app picks this up right away (start it if it isn't running)");
                return 0;
            }
            default:
            {
                var wf = ParseWatch(a, o);
                if (wf == null) return 2;
                o.WriteLine($"watching {wf.Path} → {Watches.LabelOf(wf.Action)}; results go to {Path.Combine(wf.Path, wf.Out)}. Ctrl+C stops.");
                var stop = new TaskCompletionSource();
                ConsoleCancelEventHandler h = (_, e) => { e.Cancel = true; stop.TrySetResult(); };
                Console.CancelKeyPress += h;
                using (new Watcher(wf, job =>
                       {
                           lock (o) foreach (var f in job.Outputs) o.WriteLine($"{DateTime.Now:HH:mm:ss}  {f}" + (job.Summary is { Length: > 0 } s ? $"   {s}" : ""));
                       }))
                    await stop.Task;
                Console.CancelKeyPress -= h;
                return 0;
            }
        }
    }

    const string ClipUsage = "usage: convertino clip [--to png|jpg|webp|txt|md|json|csv|qr] [--out <folder>]   (copied files: --to <format> converts them)";

    /// <summary>The clipboard saved headlessly: a picture as PNG (or --to), text as .txt (or --to), copied files listed, converted or copied.</summary>
    static async Task<int> Clip(string[] a, TextWriter o)
    {
        string? to = null, outDir = null;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] == "--to" && i + 1 < a.Length) to = a[++i].TrimStart('.').ToLowerInvariant();
            else if (a[i] == "--out" && i + 1 < a.Length) outDir = Path.GetFullPath(a[++i]);
            else { o.WriteLine(ClipUsage); return 2; }
        }
        if (outDir != null) Directory.CreateDirectory(outDir);
        switch (await Platform.Current.ReadClipboard())
        {
            case Services.ClipContent.Files f:
            {
                if (to != null)
                {
                    if (outDir == null) return await RunAction("to-" + to, f.Paths, o);
                    var action = Catalog.All(f.Paths).FirstOrDefault(a => a.Id == "to-" + to && !a.Interactive);
                    if (action == null) { o.WriteLine($"the copied files don't convert to {to}. Try: convertino actions {string.Join(' ', f.Paths.Select(Quote))}"); return 2; }
                    var job = await Jobs.RunHeadless(action, f.Paths);
                    foreach (var p in job.Outputs)
                    {
                        // results land beside their sources; --out moves them there
                        var dst = Directory.Exists(p) ? Paths.UniqueDir(outDir, Path.GetFileName(p)) : Paths.Unique(outDir, Path.GetFileNameWithoutExtension(p), Path.GetExtension(p));
                        if (File.Exists(p)) File.Move(p, dst); else if (Directory.Exists(p)) Directory.Move(p, dst);
                        o.WriteLine(dst);
                    }
                    if (!string.IsNullOrEmpty(job.Summary)) o.WriteLine(job.Summary);
                    return job.Failed ? 1 : 0;
                }
                foreach (var p in f.Paths)
                {
                    if (outDir == null || !File.Exists(p)) { o.WriteLine(p); continue; }
                    var dst = Paths.Unique(outDir, Path.GetFileNameWithoutExtension(p), Path.GetExtension(p));
                    File.Copy(p, dst);
                    o.WriteLine(dst);
                }
                return 0;
            }
            case Services.ClipContent.Image img:
            {
                var ext = to ?? "png";
                if (ext == "jpeg") ext = "jpg";
                if (ext is not ("png" or "jpg" or "webp" or "avif" or "gif" or "bmp" or "tiff" or "pdf"))
                {
                    o.WriteLine($"the clipboard holds a picture: --to png, jpg, webp, avif, gif, bmp, tiff or pdf, not {ext}");
                    return 2;
                }
                var dst = Services.Captures.NewPath("Clipboard", ext, outDir);
                if (ext == "png") await File.WriteAllBytesAsync(dst, img.Png);
                else
                {
                    using var m = new ImageMagick.MagickImage(img.Png);
                    Services.Images.PrepareFor(m, ext);
                    m.Write(dst, ext == "pdf" ? ImageMagick.MagickFormat.Pdf : Services.Images.FormatOf(ext));
                }
                o.WriteLine(dst);
                return 0;
            }
            case Services.ClipContent.Text t when t.Value.Trim().Length > 0:
                o.WriteLine(Services.ClipFlower.SaveText(t.Value, to ?? "txt", outDir));
                return 0;
            default:
                o.WriteLine("the clipboard is empty (or holds nothing Convertino can save)");
                return 1;
        }
    }

    static WatchFolder? ParseWatch(string[] a, TextWriter o)
    {
        if (a.Length < 3) { o.WriteLine(WatchUsage); return null; }
        var dir = Path.GetFullPath(a[0]);
        if (!Directory.Exists(dir)) { o.WriteLine($"not a folder: {a[0]}"); return null; }
        string? action = null, outDir = "Converted";
        for (int i = 1; i < a.Length - 1; i++)
        {
            if (a[i] == "--to") action = "to-" + a[++i].TrimStart('.').ToLowerInvariant();
            else if (a[i] == "--run") action = a[++i];
            else if (a[i] == "--out") outDir = a[++i];
        }
        if (action == null) { o.WriteLine(WatchUsage); return null; }
        // results must land in a real subfolder, or they would be picked up again and converted forever
        if (Watches.ValidOut(outDir) is not { } outName) { o.WriteLine("--out takes a plain subfolder name, like Converted"); return null; }
        return new WatchFolder { Path = dir, Action = action, Out = outName };
    }

    const string FetchUsage = "usage: convertino fetch <url> [--to <format> | --run <action>] [--out <folder>]   (http, https or data:; saved to Downloads)";

    /// <summary>Download a link the way a drop from the browser does (same limits and checks), then optionally convert it.</summary>
    static async Task<int> FetchUrl(string[] a, TextWriter o)
    {
        string? url = null, id = null, outDir = null;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] == "--to" && i + 1 < a.Length) id = "to-" + a[++i].TrimStart('.').ToLowerInvariant();
            else if (a[i] == "--run" && i + 1 < a.Length) id = a[++i];
            else if (a[i] == "--out" && i + 1 < a.Length) outDir = a[++i];
            else if (url == null && !a[i].StartsWith("--")) url = a[i];
            else { o.WriteLine(FetchUsage); return 2; }
        }
        if (url == null) { o.WriteLine(FetchUsage); return 2; }
        var web = WebDrop.ForUrl(url);
        if (web == null) { o.WriteLine($"not an http, https or data: link: {url}"); return 2; }
        if (outDir != null) Services.Fetch.DownloadsOverride = Path.GetFullPath(outDir);
        int last = -1;
        var saved = await Jobs.RunHeadless(web.Wrap(web.Pages().Convert[0]), web.Files, p =>
        {
            int pct = (int)(p * 100);
            if (pct / 10 != last / 10) { last = pct; lock (o) o.Write($"\r  {pct}%  "); }
        });
        if (last >= 0) o.Write("\r        \r");
        var file = saved.Outputs[0];
        o.WriteLine(file);
        if (id == null || id == "download") return 0;
        var action = Catalog.All([file]).FirstOrDefault(x => x.Id == id);
        if (action == null) { o.WriteLine($"'{id}' isn't available for {Path.GetFileName(file)}. Try: convertino actions {Quote(file)}"); return 2; }
        if (action.Interactive) { o.WriteLine(PdfCli.Instead(id) ?? $"'{id}' opens an editor — use the desktop app (drag + Shift)."); return 2; }
        var job = await Jobs.RunHeadless(action, [file]);
        foreach (var f in job.Outputs) { Services.Fetch.Mark(f, Services.Fetch.Parse(url)); o.WriteLine(f); }
        if (!string.IsNullOrEmpty(job.Title)) o.WriteLine(job.Title);
        if (!string.IsNullOrEmpty(job.Summary)) o.WriteLine(job.Summary);
        return job.Failed ? 1 : 0;
    }

    internal static List<string>? Files(IEnumerable<string> paths, TextWriter o)
    {
        var list = new List<string>();
        foreach (var raw in paths)
        {
            var p = Path.GetFullPath(raw);
            if (!File.Exists(p) && !Directory.Exists(p)) { o.WriteLine($"not found: {raw}"); if (Package.Flatpak) o.WriteLine("If it is there, the Flatpak can't see its folder. This lets it in: " + Package.LetIn([p])); return null; }
            list.Add(p);
        }
        if (list.Count == 0) { o.WriteLine("no files given"); return null; }
        return list;
    }

    static string Quote(string p) => p.Contains(' ') ? $"\"{p}\"" : p;

    static void Help(TextWriter o)
    {
        o.WriteLine($"""
            Convertino {Version} — drag a file, tap Shift, pick a petal.

            Desktop:
              convertino                       start in the tray (drag any file + tap Shift)
              convertino menu <files…>         open the flower for these files (file-manager integration)
              convertino menu --clipboard      the flower for what's on the clipboard (bind it to a key on Wayland)
              convertino menu --capture        capture an area of the screen, then its flower
              convertino menu --shelf [files…] open the shelf, and put these files on it

            Command line:
              convertino convert <files…> --to <format>    e.g. convertino convert IMG_1234.HEIC --to jpg
              convertino run <action> <files…>             e.g. convertino run compress *.png
              convertino pdf lock|unlock|sign|pages|watermark|form …  passwords, signatures, watermarks and forms (see: convertino pdf --help)
              convertino actions <files…>                  list what's possible for these files
              convertino watch <folder> --to <format>      convert every new file in a folder (also: watch add|list|remove)
              convertino preview <images…> [--full]        what each petal would give: estimated, then exact sizes
                                  [--take <petal>]             … and "drop" on one: its finished run moved beside the image
              convertino recipe add <name> --steps a,b,c   chain petals into one, e.g. --steps fithd,to-webp,meta
                                                           (also: recipe list|remove|run; custom commands: recipes.json)
              … --out <subfolder|full path>                convert, run, recipe run: put results there (default: next to the original)
              convertino queue list|pause|resume|cancel|retry   big batches: what is running, was cut short or has failures
              convertino fetch <url> [--to <format>]       download into Downloads (http, https, data:), then convert
              convertino clip [--to <format>] [--out <dir>] save what's on the clipboard (a picture, text or copied files)
              convertino run fit-20 <files…>               make a video, photo or PDF fit into 20 MB (any number)
              convertino media trim|speech|join …          cut, transcribe or join videos ("convertino media" for the options)
              convertino translate <files…> --to ru [--as pdf]   the same file in another language ("convertino translate --help")
              convertino do "under 5 MB, as a PDF" <files…>   say what you want, see the steps, run them ("convertino do --help")
              convertino ask <file> "question"   an answer from a document, with its place ("convertino ask --help")
              convertino speak <files…> [--to mp3]              a document, book, page or subtitles read aloud into a sound file ("convertino speak --help")
              convertino rename <files…> --pattern "{"{taken}_{n:3}"}" new names for many files; shows them first, --apply does it, --undo takes it back
              convertino send <files…>                     a QR code and address to fetch these files with a phone on the same Wi-Fi
              convertino receive [--to <folder>]           the other way: an upload page for the phone, saved to Downloads/Convertino
              convertino petals <kind> [hide|show|favourite|unfavourite|up|down <petal> | reset]   your own order of petals
              convertino plugin list|install|enable|disable|remove   petals made by other people (docs/PLUGINS.md)
              convertino update [--check]                  install the latest release (--check: only look)
              convertino model list|install|remove [id]    the optional offline AI models (Cut out is the default)
              convertino lang-check [checkout]             untranslated UI strings per language (run in a source checkout)
              convertino --version
            """);
    }

    static async Task<int> Model(string[] args, TextWriter o)
    {
        string verb = args.FirstOrDefault() ?? "list", id = args.ElementAtOrDefault(1) ?? "cutout";
        if (verb == "list")
        {
            // a language each: all of them with --all, else the ones here
            bool every = args.Contains("--all");
            foreach (var x in Services.Models.All.Where(x => every || x.Installed || !x.Id.StartsWith("translate-", StringComparison.Ordinal)))
                o.WriteLine($"{x.Id,-17} {(x.Installed ? "installed" : x.Supported ? "-" : "n/a here"),-10} {Paths.HumanSize(x.Size),9}  {x.For}: {x.Name}");
            if (!every) o.WriteLine($"{"translate-<code>",-17} one per language for Translate, 26 to 69 MB each: convertino model list --all");
            return 0;
        }
        if (args.Length > 2 && verb is "install" or "remove")
        {
            foreach (var each in args[1..]) if (await Model([verb, each], o) is var code && code != 0) return code;
            return 0;
        }
        if (verb is not ("install" or "status" or "remove")) { o.WriteLine("usage: convertino model list | install [id] | status [id] | remove [id]"); return 2; }
        if (Services.Models.Find(id) is not { } m) { o.WriteLine($"no model called \"{id}\" - see: convertino model list"); return 2; }
        if (!m.Supported) { o.WriteLine($"{m.For} isn't available on this Mac (ONNX Runtime has no Intel-Mac build) - it needs Apple silicon."); return 2; }
        if (verb == "status") { o.WriteLine(m.Installed ? $"installed: {m.Path}" : $"not installed - run: convertino model install {m.Id}"); return 0; }
        if (verb == "remove") { Services.Models.Remove(m); o.WriteLine("removed"); return 0; }
        if (m.Installed)
        {
            // "install" is what one tries when a model stopped working, so look whether it is still whole
            if (await Task.Run(() => Services.Models.Whole(m))) { if (m.Id == Llama.Runtime) Llama.Forget(); o.WriteLine($"already installed, checked: {m.Path}"); return 0; }
            o.WriteLine("the file is damaged: downloading it again");
            Services.Models.Remove(m);
        }
        o.WriteLine($"Downloading {m.Name}, {Paths.HumanSize(m.Size)}...");
        int last = -1;
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler h = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += h;
        try
        {
        await Services.Models.Download(m, (done, total) =>
        {
            int pct = (int)(done * 100 / Math.Max(1, total));
            if (pct != last && pct % 5 == 0) { last = pct; o.Write($"\r  {pct}%  "); }
        }, stop.Token);
        }
        catch (OperationCanceledException) { o.WriteLine("\rstopped, nothing was installed"); return 1; }
        finally { Console.CancelKeyPress -= h; }
        o.WriteLine($"\rinstalled: {m.Path}");
        return 0;
    }
}
