using Convertino.Services;

namespace Convertino;

/// <summary><c>convertino translate …</c>: what the Translate window does.</summary>
static class TranslateCli
{
    internal const string Usage = """
        usage: convertino translate <files…> --to <language> [--from <language>] [--engine local|google|deepl|libre|llm] [--as <format>] [--out <place>]
               convertino translate --languages [--engine …]     what an engine speaks
               convertino translate --key google|deepl            keep a key for it, read from standard input (empty: forget it)
               convertino translate --key libre|llm --url <address>   the same for one server; no other gets to see it

          --to, --from    a code or a name: ru, az, "Turkish"; without --from it is found out
          --engine        local (default): on this computer, with a one-time download per language
                          google, deepl: with your own key; libre, llm: a server of your own (--url)
          --as            another format for the result: docx, pdf, html …
          --url, --model  the server's address, and for llm the model
          --agree         yes, send the text to that company (needed once for each)

        keys can also come from CONVERTINO_GOOGLE_KEY and CONVERTINO_DEEPL_KEY; CONVERTINO_LIBRE_KEY and CONVERTINO_LLM_KEY
        go only to the server in CONVERTINO_LIBRE_URL and CONVERTINO_LLM_URL
        """;

    public static async Task<int> Run(string[] a, TextWriter o, string? outPlace)
    {
        Settings.Load(); // which companies were agreed to, and the servers' addresses
        L.Reset();
        string? to = null, from = null, form = null, key = null, url = null, model = null;
        var prefs = Settings.Current.Translate;
        string engine = "local";
        bool list = false, agree = false;
        var paths = new List<string>();
        for (int i = 0; i < a.Length; i++)
        {
            string? Next() => i + 1 < a.Length ? a[++i] : null;
            switch (a[i])
            {
                case "--to": to = Next() ?? ""; break;
                case "--from": from = Next() ?? ""; break;
                case "--engine": engine = Next()?.ToLowerInvariant() ?? ""; break;
                case "--as": form = Next()?.TrimStart('.').ToLowerInvariant() ?? ""; break;
                case "--key": key = Next()?.ToLowerInvariant() ?? ""; break;
                case "--url": url = Next() ?? ""; break;
                case "--model": model = Next() ?? ""; break;
                case "--languages": list = true; break;
                case "--agree": agree = true; break;
                case "--help" or "-h": o.WriteLine(Usage); return 0;
                default:
                    if (a[i].StartsWith("--")) { o.WriteLine($"unknown option {a[i]}"); o.WriteLine(Usage); return 2; }
                    paths.Add(a[i]);
                    break;
            }
        }
        if (key != null)
        {
            if (!TranslateEngines.All.Any(e => e.Id == key && e.Key)) { o.WriteLine(Usage); return 2; }
            var server = key is "libre" or "llm" ? (await Wire.To(TranslateEngines.Address(key, prefs, url), default)).Origin : null;
            if (!Console.IsInputRedirected) o.WriteLine($"paste the key for {key} and press Enter:");
            var value = (await Console.In.ReadLineAsync())?.Trim();
            Secrets.Set(key, value, server);
            o.WriteLine(string.IsNullOrEmpty(value) ? $"the key for {server ?? key} is forgotten" : $"the key for {server ?? key} is kept, encrypted or readable by you only");
            return 0;
        }
        if (!TranslateEngines.Known(engine)) { o.WriteLine($"no engine called \"{engine}\": local, google, deepl, libre or llm"); return 2; }
        async Task<ITranslator> Open()
        {
            var e = await TranslateEngines.Open(engine, prefs, default, url, model);
            if (agree && e.Online && !prefs.Agreed.Contains(e.Company)) { prefs.Agreed.Add(e.Company); Settings.Current.Save(); }
            return e;
        }
        if (list)
        {
            var e = await Open();
            if (e.Online && !prefs.Agreed.Contains(e.Company)) { o.WriteLine($"{e.Company} would be asked over the internet: add --agree if that's all right"); return 1; }
            var known = await e.Languages(default);
            foreach (var t in known.OrderBy(t => t.Code, StringComparer.Ordinal))
                o.WriteLine($"{t.Code,-9} {t.Name}{(Languages.English(t.Code) is var en && en != t.Name && en != t.Code ? $" ({en})" : "")}"
                    + (engine != "local" ? !t.Target ? "   (from only)" : !t.Source ? "   (to only)" : "" : LocalTranslator.Installed(t.Code) ? "   ready" : $"   {Paths.HumanSize(LocalTranslator.Needs(null, t.Code).Sum(m => m.Size))} download"));
            return 0;
        }
        if (to == null || paths.Count == 0) { o.WriteLine(Usage); return 2; }
        if (Languages.Find(to) is not { } target) { o.WriteLine($"not a language: {to} - see: convertino translate --languages"); return 2; }
        string? source = null;
        if (from != null && from != "auto" && (source = Languages.Find(from)) == null) { o.WriteLine($"not a language: {from} - see: convertino translate --languages"); return 2; }
        if (Cli.Files(paths, o) is not { } files) return 2;
        if (files.FirstOrDefault(f => !Translate.Fits(f)) is { } odd) { o.WriteLine($"{Path.GetFileName(odd)} can't be translated: documents, pages, books, PDFs, text and subtitles can"); return 2; }
        if (form is { Length: > 0 } && files.FirstOrDefault(f => Kinds.Ext(f) != form && !Translate.Formats([f]).Contains(form)) is { } no)
        {
            o.WriteLine($"{Path.GetFileName(no)} can't be translated into .{form} here. Try: {string.Join(", ", Translate.Formats([no]))}");
            return 2;
        }
        if (agree) await Open();
        return await Cli.RunJob(Translate.Petal(new(target, source, engine, form is { Length: > 0 } ? form : null, Url: url, Model: model)), files, o, outPlace);
    }
}
