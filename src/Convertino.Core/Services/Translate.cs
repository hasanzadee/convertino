using System.IO;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <summary>What the window or the command line asks for.</summary>
/// <param name="From">Null: find out.</param>
/// <param name="As">Another format for the result ("pdf"), or null for the one the file is in.</param>
/// <param name="Agreed">The window showed the size of the download, no need to ask again.</param>
public sealed record TranslateChoice(string To, string? From = null, string Engine = "local", string? As = null, bool Agreed = false, string? Url = null, string? Model = null);

/// <summary>
/// The Translate petal: the same file in another language beside the original ("contract (ru).docx"), or converted on the way.
/// Reading and writing each format is in <see cref="Translatable"/>, the texts go through <see cref="TextTranslator"/>.
/// </summary>
public static class Translate
{
    static readonly string[] Wanted = ["docx", "pdf", "odt", "html", "md", "txt", "epub", "xlsx", "srt", "vtt"];

    /// <summary>The formats these files can also come back in, besides their own.</summary>
    public static IReadOnlyList<string> Formats(IReadOnlyList<string> files)
    {
        IEnumerable<string> r = Wanted;
        foreach (var f in files.Take(20)) r = [.. Of(Kinds.Ext(f), Catalog.Builtin([f]).Where(a => !a.Interactive), r)];
        return [.. r];
    }

    static IEnumerable<string> Of(string ext, IEnumerable<PetalAction> petals, IEnumerable<string> wanted)
    {
        var can = petals.Where(a => a.Id.StartsWith("to-", StringComparison.Ordinal)).Select(a => a.Id[3..]).ToHashSet();
        if (ext is "xlsx" or "csv" or "tsv" or "ods") can.IntersectWith(["pdf", "html", "xlsx"]);
        // of a PDF only the text and the tables come out; the rest is made from a document
        return wanted.Where(x => x != ext && can.Contains(x) && (ext != "pdf" || x is "docx" or "txt" or "xlsx"));
    }

    /// <summary>Whether these files get the petal. The catalog asks while it is being put together, so it hands over the conversions it has.</summary>
    public static bool Fits(IReadOnlyList<string> files, IReadOnlyList<PetalAction> petals) => files.Count > 0 && files.All(f => File.Exists(f) && Kinds.Of(f) is Kind.Word or Kind.Excel or Kind.Slides or Kind.Text or Kind.Markdown or Kind.Web or Kind.Book or Kind.Pdf or Kind.Subtitles && Kinds.Ext(f) is not ("log" or "mht" or "mhtml"))
        && (files.All(Translatable.Handles) || files.Select(Kinds.Ext).Distinct().All(e => Of(e, petals, Wanted).Any()));

    public static bool Fits(string file) => Fits([file], [.. Catalog.Builtin([file])]);

    /// <summary>The language this computer speaks, or English for someone who reads English files in English.</summary>
    public static string DefaultTo => Settings.Current.Translate.To is { Length: > 0 } t ? t : Languages.Norm(L.Code) is { } c && c != "en" ? c : Languages.Norm(System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) is { } s && s != "en" && s != "iv" ? s : "en";

    /// <summary>What a file is in, for the window; null when there's no telling.</summary>
    public static async Task<string?> Sniff(string path, CancellationToken ct)
    {
        try { return Translatable.Handles(path) ? await Task.Run(() => { using var d = Translatable.Open(path, ct); return TextTranslator.Sniff(d.Segments); }, ct) : null; }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Info($"translate: couldn't look into the file: {ex.Message}"); return null; }
    }

    public static PetalAction Petal(TranslateChoice c) => new()
    {
        Id = "translate-to", Label = Languages.Name(c.To), Icon = "translate", Verb = L.T("Translate to {0}", Languages.Name(c.To)), Short = $"→ {Languages.Name(c.To)}",
        Run = j => Run(j, c),
    };

    /// <summary>Online: who gets the text, said once per company or server, and nothing goes out before a yes.</summary>
    public static async Task Consent(Job job, ITranslator engine)
    {
        var prefs = Settings.Current.Translate;
        if (!engine.Online || prefs.Agreed.Contains(engine.Company)) return;
        if (job.Ask == null) throw new InvalidOperationException(L.En("The text would be sent to {0} over the internet: add --agree if that's all right", engine.Company));
        if (!await job.Ask(L.T("Send the text to {0}?", engine.Company), L.T("The words of your files go to {0} over the internet, and its terms apply to them. Pictures and the files themselves stay here.", engine.Company), L.T("Send"), L.T("No"), null))
            throw new OperationCanceledException();
        prefs.Agreed.Add(engine.Company);
        Settings.Current.Save();
    }

    public static async Task Run(Job job, TranslateChoice c)
    {
        var engine = await TranslateEngines.Open(c.Engine, Settings.Current.Translate, job.Token, c.Url, c.Model);
        await Consent(job, engine);
        await engine.Ready(job.Token);
        int n = job.Inputs.Count, done = 0, kept = 0, doubt = 0;
        var notes = new List<string>();
        string? from = null, skipped = null;
        for (int i = 0; i < n; i++)
        {
            int k = i;
            var src = job.Inputs[i];
            var work = Path.Combine(Paths.Temp, "translate-" + Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(work);
            try
            {
                var (made, tr) = await One(job, engine, c, src, work, f => job.Report(k, n, f), notes);
                job.Token.ThrowIfCancellationRequested();
                var dst = Paths.Beside(src, Path.GetExtension(made), $"({c.To})");
                File.Move(made, dst);
                job.Outputs.Add(dst);
                done += tr.Done;
                kept += tr.Kept;
                doubt += tr.Doubtful;
                from ??= tr.Heard;
            }
            catch (AlreadyThere ex) when (n > 1) { skipped = L.Saved(ex.Message); }
            finally { try { Directory.Delete(work, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("translate: cleanup", ex); } }
        }
        if (job.Outputs.Count == 0) throw new AlreadyThere(Languages.Name(c.To));
        if (skipped != null) notes.Add(skipped);
        if (kept > 0) notes.Insert(0, L.N(kept, "{0} paragraph couldn't be translated and stayed as it was", "{0} paragraphs couldn't be translated and stayed as they were"));
        if (doubt > 0) notes.Insert(0, L.N(doubt, "{0} paragraph may have lost some words: compare it with the original", "{0} paragraphs may have lost some words: compare them with the original"));
        List<string> say = [from == null ? "→ " + Languages.Name(c.To) : $"{Languages.Name(from)} → {Languages.Name(c.To)}", L.N(done, "{0} paragraph", "{0} paragraphs"), .. notes.Distinct()];
        job.Summary = string.Join(" · ", say);
    }

    static async Task<(string File, TextTranslator Tr)> One(Job job, ITranslator engine, TranslateChoice c, string src, string work, Action<double> report, List<string> notes)
    {
        string ext = Kinds.Ext(src), stem = Path.GetFileNameWithoutExtension(src);
        bool handles = Translatable.Handles(src);
        var to = c.As?.TrimStart('.').ToLowerInvariant();
        if (to == ext && handles) to = null;
        if (to != null || !handles)
        {
            var can = Formats([src]);
            to ??= new[] { "docx", "xlsx", "html", "txt" }.FirstOrDefault(can.Contains);
            if (to == null || !can.Contains(to)) throw new NotSupportedException(L.En("{0} can't be translated into {1} here", "." + ext, "." + (to ?? ext)));
        }

        // a PDF, and what isn't translated as it is: convert first, so the words are translated in the format they end up in
        string file = src;
        bool first = to != null && (ext == "pdf" || !handles);
        string? then = first ? null : to;
        if (first)
        {
            var copy = Path.Combine(work, Path.GetFileName(src));
            File.Copy(src, copy);
            var mid = to == "pdf" ? new[] { "docx", "html", "txt" }.First(Formats([src]).Contains) : to!;
            file = await Convert(job, copy, mid, f => report(f * .2));
            if (to == "pdf") then = to;
        }

        TextTranslator tr;
        var made = Path.Combine(work, "new", stem + Path.GetExtension(file));
        Directory.CreateDirectory(Path.Combine(work, "new"));
        using (var doc = await Task.Run(() => Translatable.Open(file, job.Token), job.Token))
        {
            tr = new TextTranslator(engine, c.From, c.To);
            doc.Check(c.To);
            tr.Settle(doc.Segments);
            if (!doc.Segments.Any(s => TextTranslator.Worth(s.Text))) throw new InvalidDataException(L.En("There are no words to translate in {0}", Path.GetFileName(src)));
            if (!engine.Detects) await LocalTranslator.Require(job, tr.From!, c.To, c.Agreed);
            double a = first ? .2 : 0, z = then != null ? .85 : .97;
            await tr.Run(doc.Segments, f => report(a + f * (z - a)), job.Token);
            await Task.Run(() => doc.Save(made, c.To, job.Token), job.Token);
            notes.AddRange(doc.Notes);
        }
        if (then == null) return (made, tr);
        if (Kinds.Of(src) is Kind.Web or Kind.Markdown) Pictures(src, made);
        return (await Convert(job, made, then, f => report(.85 + f * .15)), tr);
    }

    /// <summary>Convertino's own petal for it, in the work folder.</summary>
    static async Task<string> Convert(Job job, string file, string to, Action<double> report)
    {
        var petal = Catalog.Builtin([file]).FirstOrDefault(a => a.Id == "to-" + to) ?? throw new NotSupportedException(L.En("{0} can't be translated into {1} here", Path.GetExtension(file), "." + to));
        var step = new Job { Inputs = [file], Action = petal, Where = job.Where, Token = job.Token, Ask = job.Ask, OnProgress = report };
        await petal.Run(step);
        if (step.Failed) throw new IOException(step.Summary ?? step.Title ?? petal.Verb);
        return step.Outputs.FirstOrDefault(File.Exists) ?? throw new IOException(L.En("The conversion made no file"));
    }

    /// <summary>The pictures a page shows from its own folder come along, so the converter finds them.</summary>
    static void Pictures(string src, string made)
    {
        string from = Path.GetDirectoryName(Path.GetFullPath(src))!, to = Path.GetDirectoryName(made)!;
        long total = 0;
        foreach (var href in Regex.Matches(File.ReadAllText(made), @"(?:src\s*=\s*[""']?|href\s*=\s*[""']?|\]\()([^""'\s)>]+)").Select(m => m.Groups[1].Value).Distinct().Take(500))
            try
            {
                var rel = Uri.UnescapeDataString(href.Split('#', '?')[0]).Replace('/', Path.DirectorySeparatorChar);
                if (rel.Length == 0 || rel.Contains(':') || Path.IsPathRooted(rel) || Kinds.Ext(rel) is not ("css" or "png" or "jpg" or "jpeg" or "gif" or "webp" or "svg" or "avif" or "bmp")) continue;
                string a = Path.GetFullPath(Path.Combine(from, rel)), b = Path.GetFullPath(Path.Combine(to, rel));
                if (!a.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !b.StartsWith(to + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(a) || File.Exists(b) || (total += Paths.SizeOf(a)) > 200 << 20) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(b)!);
                File.Copy(a, b);
            }
            catch (Exception ex) when (ex is IOException or UriFormatException or ArgumentException or UnauthorizedAccessException) { }
    }
}
