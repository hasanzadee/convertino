using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;

namespace Convertino.Services;

/// <summary>
/// "Do it": a request in one's own words becomes a chain of the petals that are there anyway. It is shown in words first and
/// runs as a recipe does, on copies, with the results beside the originals. The built-in parser (<see cref="DoWords"/>) goes
/// first; a model, if one is set up, gets only what that doesn't understand, and picks from a list. What it picks is checked
/// like any stranger's input: only petals named here, only with values in range, only if the chain works on these files.
/// </summary>
public static class DoIt
{
    /// <summary>What was made of a request. <see cref="Runs"/>: there is something to run, nothing in it was left to a guess, and nothing asked for would be missing.</summary>
    public sealed class Plan
    {
        public required IReadOnlyList<string> Steps { get; init; }
        /// <summary>The steps in words, in the UI language.</summary>
        public IReadOnlyList<string> Words { get; init; } = [];
        /// <summary>Parts that need the person: each a whole sentence. With one of them nothing runs: a PDF without the password asked for looks finished.</summary>
        public IReadOnlyList<string> ByHand { get; init; } = [];
        /// <summary>Why it can't run, a whole sentence; null when it can.</summary>
        public string? Problem { get; init; }
        /// <summary>The words of the request that weren't understood (and no model was there to ask).</summary>
        public string Unknown { get; init; } = "";
        /// <summary>The model that chose the steps; null for the built-in parser.</summary>
        public string? By { get; init; }
        public bool Runs => Problem == null && Steps.Count > 0 && ByHand.Count == 0;
    }

    /// <summary>Longer than this is turned down, never cut: what gets lost could be the "no, wait, don't" at the end.</summary>
    public const int MaxRequest = 2000;

    public static bool Fits(IReadOnlyList<string> files) => files.All(f => Kinds.Of(f) is not (Kind.Folder or Kind.Checksum or Kind.Part)) && files.Select(Kinds.Of).Distinct().Count() == 1;

    /// <summary>
    /// The petals a request can lead to. Written out, so nothing new gets in by accident: none that opens a window or a web page,
    /// none that sends anything, none that fills the clipboard, no commands or recipes of the user's own and none from plugins.
    /// </summary>
    static readonly HashSet<string> Allowed =
    [
        "compress", "meta", "clean", "cutout", "upscale2", "upscale4", "blurfaces", "scanauto", "half", "fithd", "gray", "searchable", "messenger", "square", "rounded", "palette", "favicon", "sheet", "slideshow", "cbz",
        "merge", "mergepdf", "pdfimages", "pagenum", "cover", "split", "rotate", "vcompress", "denoise", "720p", "mute", "frame", "subtitles", "reels", "reelsblur", "cleanvoice", "vocals", "normalize", "trim",
        "zip", "extract", "attachments", "pretty", "minify", "utf8", "lf", "crlf", "data-xlsx",
    ];

    static bool Fine(string id) => Allowed.Contains(id) || id.StartsWith("to-", StringComparison.Ordinal) && id.Length is > 3 and < 12 || Steps.For(id, ["x.pdf"]) != null || id.StartsWith("translate-", StringComparison.Ordinal) && Steps.Label(id) != null;

    static List<PetalAction> Offered(IReadOnlyList<string> files) => [.. Catalog.Builtin(files).Where(a => !a.Interactive && !a.Quick && Fine(a.Id)).DistinctBy(a => a.Id)];

    /// <summary>With the parser alone: at once, on this computer. A plan with <see cref="Plan.Unknown"/> words can go on to a model.</summary>
    public static Plan Parse(string request, IReadOnlyList<string> files)
    {
        request = Trim(request);
        if (request.Length == 0 || files.Count == 0) return new() { Steps = [], Problem = L.T("Say what to do with the files") };
        if (request.Length > MaxRequest) return TooLong();
        var heard = Hear(request, files);
        var hand = heard.ByHand.Select(id => ByHand(id, files, heard.Wants.Any(w => w.Ids.Any(x => x is "to-pdf" or "mergepdf")))).Distinct().ToList();
        if (heard.Unknown.Count > 0 || heard.Wants.Count == 0 && hand.Count == 0)
        {
            var words = heard.Unknown.Count > 0 ? string.Join(' ', heard.Unknown) : request;
            return new() { Steps = [], Unknown = words, ByHand = hand, Problem = L.T("Didn't understand: {0}", words.Length > 120 ? words[..120] + "…" : words) };
        }
        return Arrange(heard.Wants, files, hand, null);
    }

    static DoWords.Heard Hear(string request, IReadOnlyList<string> files) =>
        DoWords.Hear(files.Count == 2 ? System.Text.RegularExpressions.Regex.Replace(request, @"\b(both|оба|обе|(hər|her) (ikisini|iki))\b", "all", System.Text.RegularExpressions.RegexOptions.IgnoreCase) : request, Kinds.Of(files[0]), Types(files));

    static List<string> Types(IReadOnlyList<string> files) => [.. files.Select(f => Kinds.Ext(f) switch { "jpeg" or "jfif" => "jpg", "tif" => "tiff", "htm" => "html", "doc" => "docx", "xls" => "xlsx", var e => e }).Distinct()];

    static string Trim(string s) => string.Concat(s.Select(c => char.IsControl(c) && c != '\n' ? ' ' : c)).Trim();
    static Plan TooLong() => new() { Steps = [], Problem = L.T("That is too long: at most {0} characters", MaxRequest) };

    /// <summary>What an editor is for stays with the person: a chain can't wait for one in the middle.</summary>
    static string ByHand(string id, IReadOnlyList<string> files, bool pdf) =>
        id == "ocr" ? L.T("{0}: this petal puts the text on the clipboard, so it is left for you", L.T("Text"))
        : (Catalog.All(files).FirstOrDefault(a => a.Id == id && a.Interactive)?.Label ?? (id == "lock" && pdf ? L.T("Password") : Away(id, Kinds.Of(files[0])))) is { } name ? L.T("{0}: this petal opens its own window, so it is left for you", name) : L.T("Part of this has to be done by hand: no petal does it with these files");

    /// <summary>On a command line without the desktop app the editors aren't in the list, but they are in the app: name them all the same.</summary>
    static string? Away(string id, Kind kind) => Platform.Current.Editor("crop") != null ? null : (id, kind) switch
    {
        ("crop", Kind.Image) => L.T("Crop"),
        ("adjust", Kind.Image) => L.T("Adjust"),
        ("annotate", Kind.Image) => L.T("Annotate"),
        ("watermark", Kind.Image or Kind.Pdf) => L.T("Watermark"),
        ("sign", Kind.Pdf) => L.T("Sign"),
        ("lock", Kind.Pdf) => L.T("Password"),
        ("pages", Kind.Pdf) => L.T("Pages"),
        ("speak", Kind.Pdf or Kind.Word or Kind.Text or Kind.Markdown or Kind.Web or Kind.Book or Kind.Subtitles) => L.T("Read aloud"),
        ("rename", _) => L.T("Rename"),
        _ => null,
    };

    /// <summary>
    /// The steps in an order that works. Each has its usual place (what changes the picture, then the format, then the size); where
    /// one doesn't fit there, say "compress" after "to PDF" without Ghostscript, it is tried in the other places.
    /// </summary>
    static Plan Arrange(IReadOnlyList<DoWords.Want> wants, IReadOnlyList<string> files, IReadOnlyList<string> hand, string? by)
    {
        // one file goes in and one comes out: with two new types only the last would be there in the end
        if (DoWords.Outputs(wants).ToList() is { Count: > 1 } several) return new() { Steps = [], ByHand = hand, By = by, Problem = L.T("These steps make one result, and this asks for several: {0}. Ask for them one at a time.", string.Join(", ", several.Select(id => Recipes.Labels([id])[0]))) };
        List<string> chain = [];
        foreach (var w in wants)
        {
            string? problem = null;
            List<string>? next = null;
            foreach (int at in Enumerable.Range(0, chain.Count + 1).Reverse())
            {
                foreach (var id in w.Ids)
                {
                    List<string> with = [.. chain[..at], id, .. chain[at..]];
                    var (_, p) = Recipes.Try(with, files);
                    if (p == null) { next = with; break; }
                    if (at == chain.Count) problem ??= Doesnt(id, files);
                }
                if (next != null) break;
            }
            if (next == null) return new() { Steps = [], ByHand = hand, By = by, Problem = problem };
            chain = next;
        }
        if (chain.Count > Recipes.MaxSteps) return new() { Steps = [], ByHand = hand, By = by, Problem = L.T("A recipe has at most {0} steps", Recipes.MaxSteps) };
        var walk = Recipes.Try(chain, files).Steps;
        // steps with nothing to do (a JPG to JPG) aren't worth a line
        var real = walk.Where(s => s.Action != null).ToList();
        if (real.Count == 0 && hand.Count == 0) return new() { Steps = [], By = by, Problem = L.T("The files are like that already") };
        return new() { Steps = [.. real.Select(s => s.Id)], Words = [.. real.Select(s => s.Action!.Verb)], ByHand = hand, By = by, Problem = real.Count > 0 ? Rest(hand) : null };
    }

    /// <summary>The steps are shown, but to have only them the person has to take the rest back.</summary>
    static string? Rest(IReadOnlyList<string> hand) => hand.Count == 0 ? null : L.T("These steps would leave out a part of what you asked for, so nothing runs. Take that part out of the request to run the rest.");

    static string Doesnt(string id, IReadOnlyList<string> files)
    {
        var name = Recipes.Labels([id])[0];
        // the ones that need something installed or turned on say so by not being there
        return id is "cutout" && Models.Get(id).Supported && !Models.Offered(id) ? L.T("{0} needs AI petals, which are turned off in the panel", name)
            : id == "compress" && Kinds.Of(files[0]) == Kind.Pdf && !Pdfs.CanCompress ? $"{name}: {L.Saved(Pdfs.NoGhostscript)}"
            : L.T("{0}: no petal does that with these files", name);
    }

    // ---------- the model ----------

    /// <summary>For what the parser didn't understand. The model sees the request and the kinds of files, not their names, and can only point at a list.</summary>
    public static async Task<Plan> AskModel(Chat chat, string request, IReadOnlyList<string> files, CancellationToken ct)
    {
        request = Trim(request);
        if (request.Length > MaxRequest) return TooLong();
        var here = Offered(files);
        // what a PDF made on the way can go through
        var pdf = here.Any(a => a.Id == "to-pdf") ? Offered([Path.Combine(Paths.Temp, "probe", "sample.pdf")]).Where(a => here.All(h => h.Id != a.Id) && !a.Id.StartsWith("to-", StringComparison.Ordinal)).ToList() : [];
        bool fit = Steps.For("fit-5", files) != null || pdf.Count > 0, translate = Steps.For("translate-en", files) != null;
        string Line(PetalAction a) => $"{a.Id}: {a.EnglishVerb}";
        var ids = here.Concat(pdf).Select(a => a.Id).Where(id => !id.StartsWith("fit-", StringComparison.Ordinal)).ToList();
        if (fit) ids.Add("fit");
        if (translate) ids.Add("translate");
        var list = string.Join('\n', here.Where(a => ids.Contains(a.Id)).Select(Line)) + (pdf.Count > 0 ? "\n" + string.Join('\n', pdf.Where(a => ids.Contains(a.Id)).Select(a => Line(a) + " (only after to-pdf)")) : "")
            + (fit ? "\nfit: Make each file fit under a size; needs \"mb\"" : "") + (translate ? "\ntranslate: Translate into another language; needs \"to\", a language code" : "");
        var step = Chat.Shape(("id", new() { ["type"] = "string", ["enum"] = Read.List(ids) }), ("mb", new() { ["type"] = "number" }), ("to", Chat.Text), ("words", Chat.Text));
        var shape = Chat.Shape(("steps", Chat.Many(step, 8)), ("left", Chat.Many(Chat.Text, 8)), ("all", Chat.YesNo));
        var kinds = string.Join(", ", files.GroupBy(f => Kinds.Of(f) == Kind.Folder ? "folder" : Safe(Kinds.Ext(f))).Take(8).Select(g => $"{g.Count()} × {g.Key}"));
        var o = await chat.Fill("You turn a request about files into steps. Use only steps from the list, only those the request asks for, in a sensible order. Never add a step that wasn't asked for."
            + " In \"words\" copy the whole part of the request that this step answers, from its first word to its last, exactly as it is written there, the reason given for it too; but nothing another step does and nothing no step does."
            + " In \"left\" copy the parts of the request that no step does (sending, printing, deleting, writing something new, what it says not to do, anything not in the list), and then put false in \"all\"."
            + " \"mb\" is 0 and \"to\" is empty where a step has no use for them.\n\nFiles: " + kinds + "\nSteps:\n" + list,
            request, shape, """{"steps":[{"id":"…","mb":0,"to":"","words":"…"}],"left":[],"all":true}""", 400, ct);
        if (o == null) return new() { Steps = [], By = chat.Name, Problem = L.T("The model gave no usable answer. Try saying it in other words.") };
        return Judge(o, ids, request, files, chat.Name);
    }

    /// <summary>An extension comes from a file name, and names can say anything.</summary>
    static string Safe(string ext) => ext.Length is > 0 and <= 6 && ext.All(char.IsAsciiLetterOrDigit) ? ext : "file";

    /// <summary>
    /// The model's answer, with nothing in it taken on trust: the steps must be on the list, must not go against what the request
    /// says, and have to account for every part of it, or the plan doesn't run.
    /// </summary>
    internal static Plan Judge(JsonObject o, IReadOnlyCollection<string> ids, string request, IReadOnlyList<string> files, string by)
    {
        Plan No(string why) => new() { Steps = [], By = by, Problem = why };
        var steps = Read.Array(o.Get("steps"));
        if (steps.Count == 0) return No(L.T("No petal does that with these files"));
        if (steps.Count > Recipes.MaxSteps) return No(L.T("The model gave no usable answer. Try saying it in other words."));
        var wants = new List<DoWords.Want>();
        var backed = new List<(string Id, string Words)>();
        var heard = Hear(request, files);
        foreach (var s in steps)
        {
            var id = s.Get("id").Str();
            if (!ids.Contains(id)) { Log.Info("do: the model named a step that isn't there"); return No(L.T("The model gave no usable answer. Try saying it in other words.")); }
            if (id == "fit")
            {
                if (!double.TryParse(s.Get("mb").Str(), NumberStyles.Float, CultureInfo.InvariantCulture, out var mb) || !(mb is >= FitSize.MinMb and <= FitSize.MaxMb)) return No(L.T("The model gave no usable answer. Try saying it in other words."));
                if (!DoWords.Says(request, mb) || heard.Unknown.Contains(mb.ToString("0.##", CultureInfo.InvariantCulture) + " MB")) return No(L.T("The model gave no usable answer. Try saying it in other words."));
                id = "fit-" + mb.ToString("0.###", CultureInfo.InvariantCulture);
            }
            else if (id == "translate")
            {
                if (s.Get("to").Str() is not { Length: > 0 and < 30 } to || Languages.Find(to) is not { } code) return No(L.T("The model gave no usable answer. Try saying it in other words."));
                id = "translate-" + code;
            }
            if (!Fine(id)) return No(L.T("The model gave no usable answer. Try saying it in other words."));
            if (wants.All(w => w.Ids[0] != id)) wants.Add(new(0, [id]));
            backed.Add((id, s.Get("words").Str()));
        }
        // a size to fit into only holds when nothing changes the size after it
        wants = [.. wants.Where(w => !w.Ids[0].StartsWith("fit-", StringComparison.Ordinal)), .. wants.Where(w => w.Ids[0].StartsWith("fit-", StringComparison.Ordinal)).Take(1)];
        // whatever the model says of itself, the words of the request are counted here
        List<string> left = [.. DoWords.Left(request, backed, Types(files))];
        foreach (var w in wants.Where(w => DoWords.Against(heard.Against, w.Ids[0]))) left.Add(Recipes.Labels([w.Ids[0]])[0]);
        // and what it says it left out itself, even when it says "all" as well
        if (left.Count == 0) left = [.. Read.Array(o.Get("left")).Select(x => x.Str().Trim()).Where(x => x.Any(char.IsLetterOrDigit)).Select(x => x.Length > 200 ? x[..200] + "…" : x)];
        bool all = o.Get("all") is JsonValue v && v.TryGetValue(out bool yes) && yes;
        var plan = Arrange(wants, files, [], by);
        if (plan.Problem != null || left.Count == 0 && all) return plan;
        var words = left.Count > 0 ? string.Join(", ", left) : request;
        return new() { Steps = plan.Steps, Words = plan.Words, By = by, Unknown = words, Problem = L.T("Part of your request isn't in these steps: {0}. Leave it out or say it in other words.", words.Length > 160 ? words[..160] + "…" : words) };
    }

    /// <summary>The same chain with a step moved or taken out by hand, looked at afresh.</summary>
    public static Plan Change(Plan plan, IReadOnlyList<string> steps, IReadOnlyList<string> files)
    {
        if (steps.Count == 0) return new() { Steps = [], ByHand = plan.ByHand, Problem = L.T("Say what to do with the files") };
        var (walk, problem) = Recipes.Try(steps, files);
        return new() { Steps = steps, Words = [.. steps.Select((id, i) => i < walk.Count && walk[i].Action is { } a ? a.Verb : Recipes.Labels([id])[0])], ByHand = plan.ByHand, Unknown = plan.Unknown, Problem = plan.Unknown.Length > 0 ? plan.Problem : problem ?? Rest(plan.ByHand), By = plan.By };
    }

    // ---------- running ----------

    static Recipe Chain(IReadOnlyList<string> steps, IReadOnlyList<string> files, string name) => new() { Name = name, Icon = "wand", Steps = [.. steps], For = [.. files.Select(f => Kinds.Of(f)).Distinct().Select(k => k.ToString().ToLowerInvariant())] };

    /// <summary>The plan as one petal, run like any recipe.</summary>
    public static PetalAction Petal(Plan plan, IReadOnlyList<string> files)
    {
        if (!plan.Runs) throw new InvalidOperationException(plan.Problem ?? L.T("No petal does that with these files"));
        // checked once more: the plan may have been shown for a while
        var petal = Recipes.PetalFor(Chain(plan.Steps, files, L.T("Do it")), files, out var problem) ?? throw new InvalidOperationException(problem);
        // never a batch of the queue: that keeps an id only, and by it would find a recipe the user happened to call "Do it", or none after a restart
        petal.PerFile = false;
        return petal;
    }

    /// <summary>Keep the chain as a recipe for files of this kind.</summary>
    public static Recipe Save(Plan plan, IReadOnlyList<string> files, string name) => Recipes.Save(Chain(plan.Steps, files, name));
}
