using Convertino.Services;

namespace Convertino;

/// <summary><c>convertino do …</c> and <c>convertino ask …</c>: the assistant's two windows on the command line.</summary>
static class AssistCli
{
    const string Engines = """
          --engine        local: a model on this computer (convertino model install llama assistant-small, or assistant-better)
                          llm: an OpenAI-compatible server of your own, or a company's (--url, --model; the key as for
                          "convertino translate --key llm"); without it: the one chosen in the app, or in CONVERTINO_LLM_URL
          --agree         yes, send it to that server (needed once for each)
        """;

    internal const string DoUsage = $"""
        usage: convertino do "<what you want>" <files…> [--dry-run | --yes] [--save <recipe name>] [--out <place>]
               convertino do "under 5 MB, without the GPS, as a PDF" photo.jpg --yes

        understood without a model, in English, Russian, Azerbaijani and Turkish: formats, sizes, metadata, background, sound,
        black and white, translation and the like. The rest goes to a model, if one is set up: your words and the types of the
        files, never their names or contents. The steps are always shown; nothing outside Convertino's own petals is run.

          --dry-run       only show the steps
          --yes           run them (else it asks, where there is somebody to ask)
          --save          also keep the steps as a recipe
          --engine none   never ask a model
        {Engines}
        """;

    internal const string AskUsage = $"""
        usage: convertino ask <file> "<question>"      an answer from the document, with the places it rests on
               convertino ask <file> --summary         a short summary
               … [--out answer.md]                     keep it as Markdown or .txt

        PDFs, Word and other documents, text, books, mail, spreadsheets and subtitles. Quotes are checked against the file.

        {Engines}
        """;

    sealed class Options
    {
        public string? Engine, Url, Model, Save;
        public bool Agree, Dry, Yes, Summary, Help;
        public List<string> Rest = [];
        public string? Bad;
    }

    static Options Read(string[] a)
    {
        var o = new Options();
        for (int i = 0; i < a.Length; i++)
        {
            string? Next() => i + 1 < a.Length ? a[++i] : null;
            switch (a[i])
            {
                case "--engine": o.Engine = Next()?.ToLowerInvariant() ?? ""; break;
                case "--url": o.Url = Next(); o.Engine ??= "llm"; break;
                case "--model": o.Model = Next(); break;
                case "--save": o.Save = Next() ?? ""; break;
                case "--agree": o.Agree = true; break;
                case "--dry-run": o.Dry = true; break;
                case "--yes" or "-y": o.Yes = true; break;
                case "--summary": o.Summary = true; break;
                case "--help" or "-h": o.Help = true; break;
                default:
                    if (a[i].StartsWith("--")) o.Bad ??= a[i]; else o.Rest.Add(a[i]);
                    break;
            }
        }
        if (o.Engine is not (null or "none" or "local" or "llm")) o.Bad ??= "--engine " + o.Engine;
        if (o.Model is "small" or "better") o.Model = "assistant-" + o.Model;
        return o;
    }

    /// <summary>The model, or null when none is to be used or set up. --agree is remembered as a yes in a window is.</summary>
    static async Task<Chat> Open(Options o, Sent what, CancellationToken ct)
    {
        var engine = o.Engine ?? (Assistant.Chosen is { Length: > 0 } c ? c : "local");
        if (o.Agree && engine == "llm") Assistant.Agree(what, (await Wire.To(TranslateEngines.Address("llm", Settings.Current.Translate, o.Url), ct)).Host);
        var job = new Job { Inputs = [], Action = Catalog.Tool("assistant", "Assistant", "wand", "Assistant", _ => Task.CompletedTask), Token = ct };
        return await Assistant.Open(job, what, engine, o.Model, o.Url);
    }

    public static async Task<int> Do(string[] a, TextWriter o, string? outPlace)
    {
        Settings.Load();
        L.Reset();
        var opt = Read(a);
        if (opt.Help) { o.WriteLine(DoUsage); return 0; }
        if (opt.Bad != null || opt.Rest.Count < 2 || opt.Dry && opt.Yes) { if (opt.Bad != null) o.WriteLine($"unknown option {opt.Bad}"); o.WriteLine(DoUsage); return 2; }
        if (Cli.Files(opt.Rest.Skip(1), o) is not { } files) return 2;
        var plan = DoIt.Parse(opt.Rest[0], files);
        if (plan.Unknown.Length > 0 && opt.Engine != "none" && (opt.Engine != null || Assistant.Chosen != ""))
        {
            using var stop = new CancellationTokenSource();
            ConsoleCancelEventHandler h = (_, e) => { e.Cancel = !stop.IsCancellationRequested; stop.Cancel(); };
            Console.CancelKeyPress += h;
            try { plan = await DoIt.AskModel(await Open(opt, Sent.Request, stop.Token), opt.Rest[0], files, stop.Token); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 130; }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or ArgumentException) { o.WriteLine(plan.Problem); o.WriteLine(Jobs.Friendly(ex)); return 1; }
            finally { Console.CancelKeyPress -= h; }
        }
        for (int i = 0; i < plan.Steps.Count; i++) o.WriteLine($"{i + 1}. {plan.Words[i]}   [{plan.Steps[i]}]");
        foreach (var x in plan.ByHand) o.WriteLine(x);
        if (plan.By != null) o.WriteLine(L.T("Steps chosen by {0}", plan.By));
        if (!plan.Runs)
        {
            if (plan.Problem != null) o.WriteLine(plan.Problem);
            if (plan.Unknown.Length > 0 && Assistant.Chosen == "" && opt.Engine == null) o.WriteLine($"A model can help with the rest: convertino model install {Llama.Runtime} {Assistant.Small}, or see: convertino do --help");
            return 1;
        }
        if (opt.Save != null)
        {
            try { o.WriteLine(L.T("Saved as the recipe {0}", DoIt.Save(plan, files, opt.Save).Name)); }
            catch (ArgumentException ex) { o.WriteLine(ex.Message); return 2; }
        }
        if (opt.Dry) return 0;
        if (!opt.Yes)
        {
            if (Console.IsInputRedirected) { o.WriteLine("nothing was run: add --yes to run it"); return 0; }
            o.Write("Run it? [y/N] ");
            if ((await Console.In.ReadLineAsync())?.Trim().ToLowerInvariant() is not ("y" or "yes" or "д" or "да" or "h" or "hə" or "e" or "evet")) return 0;
        }
        return await Cli.RunJob(DoIt.Petal(plan, files), files, o, outPlace);
    }
}
