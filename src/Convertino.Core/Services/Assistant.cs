using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <summary>What the user chose for the assistant. The own server's address and model are those of the Translate window, so they are entered once; its key is in <see cref="Secrets"/>.</summary>
public sealed class AssistantPrefs
{
    /// <summary>"local", "llm" (a server of one's own), or empty: not chosen yet.</summary>
    public string Engine { get; set; } = "";
    /// <summary>Which local model: <see cref="Assistant.Small"/> or <see cref="Assistant.Better"/>; empty: what suits this computer.</summary>
    public string Model { get; set; } = "";
    /// <summary>Let the local model use the graphics card.</summary>
    public bool Graphics { get; set; } = true;
    /// <summary>Who may get what, "do host", "doc host" (questions about a document) or "data host" (receipts): a yes to one is no yes to another.</summary>
    public List<string> Agreed { get; set; } = [];
}

/// <summary>What goes out to an online server; each is agreed to on its own.</summary>
public enum Sent { Request, Document, Data }

/// <summary>
/// The language model behind "Do it", "Data to Excel" and "Ask": one on this computer (llama.cpp and a small model, fetched
/// after a yes) or an OpenAI-compatible server of the user's own. Whatever it answers is a stranger's text: callers get a
/// string or a JSON object of limited size and check every value in it themselves.
/// </summary>
public static class Assistant
{
    public const string Small = "assistant-small", Better = "assistant-better";

    static AssistantPrefs Prefs => Settings.Current.Assistant;

    public static bool Installed(string model) => Models.Get(Llama.Runtime).Installed && Models.Get(model).Installed;
    /// <summary>The whole download for a local model that isn't here yet, in bytes.</summary>
    public static long Needs(string model) => new[] { Llama.Runtime, model }.Select(Models.Get).Where(m => !m.Installed).Sum(m => m.Size);

    /// <summary>With AI petals turned off nothing here uses a model, one set up before included; what the rules can do stays.</summary>
    public static bool Offered => Settings.Current.AiPetals;

    /// <summary>The engine in use without asking anyone anything: "local" only when its model is here, "" when there is none.</summary>
    public static string Chosen
    {
        get
        {
            if (!Offered) return "";
            if (Environment.GetEnvironmentVariable(Secrets.Place("llm")) is { Length: > 0 }) return "llm"; // set for this run, so it goes first
            return Prefs.Engine == "llm" ? "llm" : Prefs.Engine == "local" && Installed(Local) ? "local" : "";
        }
    }

    /// <summary>The local model in use: the one picked, else the one that is here, else the one this computer has the memory for.</summary>
    public static string Local => Prefs.Model is Small or Better ? Prefs.Model
        : Models.Get(Better).Installed != Models.Get(Small).Installed ? Models.Get(Better).Installed ? Better : Small
        : GC.GetGCMemoryInfo().TotalAvailableMemoryBytes > 11L << 30 ? Better : Small;

    /// <summary>Ready to be asked, or an exception that says what's missing. Asks for the download and for sending first, where there is somebody to ask.</summary>
    /// <param name="engine">Null: the one chosen.</param>
    /// <param name="agreed">The person already said yes to the download, in a window that showed its size.</param>
    public static async Task<Chat> Open(Job job, Sent what, string? engine = null, string? model = null, string? url = null, bool agreed = false)
    {
        if (!Offered) throw new InvalidOperationException(L.En("AI petals are turned off in the panel, so no model is used"));
        engine ??= Chosen is { Length: > 0 } c ? c : Prefs.Engine;
        if (engine == "local")
        {
            // nothing here yet and nobody to ask: how to get one comes before how much memory it takes
            if (job.Ask == null && !agreed && model is not (Small or Better) && !Models.Get(Local).Installed)
                await Fetch(job, Llama.Room(Models.Get(Local)) != null && Llama.Room(Models.Get(Small)) == null ? Small : Local, false);
            var id = await Roomy(job, model is Small or Better ? model : Local);
            await Fetch(job, id, agreed);
            return new Chat(await Llama.Start(Models.Get(id), job.Token));
        }
        if (engine != "llm") throw new InvalidOperationException(L.En("No AI model is set up. With one on this computer: convertino model install {0}", $"{Llama.Runtime} {Local}"));
        var prefs = Settings.Current.Translate;
        var wire = await Wire.To(TranslateEngines.Address("llm", prefs, url), job.Token);
        var key = await Task.Run(() => Secrets.Get("llm", wire.Origin), job.Token);
        var chat = new Chat(wire, key, model is { Length: > 0 } ? model : Environment.GetEnvironmentVariable("CONVERTINO_LLM_MODEL") is { Length: > 0 } m ? m : prefs.LlmModel);
        await Consent(job, chat, what);
        await chat.Ready(job.Token);
        return chat;
    }

    /// <summary>The model, if there is room for it right now; else the smaller one, if the person agrees.</summary>
    static async Task<string> Roomy(Job job, string id)
    {
        if (Llama.Room(Models.Get(id)) is not { } lack) return id;
        if (id == Better && Llama.Room(Models.Get(Small)) == null)
        {
            if (job.Ask == null) throw new InvalidOperationException(L.En("{0} The smaller one fits: --model small", lack));
            if (await job.Ask(L.T("Use the smaller model?"), L.Saved(lack) + " " + L.T("The smaller one fits, but makes more mistakes.") + (Needs(Small) is > 0 and var size ? " " + L.T("Downloaded once: {0}.", Paths.HumanSize(size)) : ""), L.T("Use the smaller one"), L.T("No"), null)) return Small;
            throw new OperationCanceledException();
        }
        throw new InvalidOperationException(L.En("{0} Close some programs and try again.", lack));
    }

    static async Task Fetch(Job job, string model, bool agreed)
    {
        var missing = new[] { Llama.Runtime, model }.Where(id => !Models.Get(id).Installed).ToArray();
        if (missing.Length == 0) return;
        if (job.Ask == null && !agreed) throw new InvalidOperationException(L.En("Needs a one-time download: convertino model install {0}", string.Join(' ', missing)));
        if (agreed) foreach (var id in missing) await Models.Require(job, id, true);
        else await Models.Require(job, "Assistant", missing);
    }

    static string Yes(Sent what, string company) => (what switch { Sent.Request => "do ", Sent.Data => "data ", _ => "doc " }) + company;
    public static bool Agreed(Sent what, string company) => Prefs.Agreed.Contains(Yes(what, company));
    public static void Agree(Sent what, string company)
    {
        if (Agreed(what, company)) return;
        Prefs.Agreed.Add(Yes(what, company));
        Settings.Current.Save();
    }

    /// <summary>What exactly would go to this company, for the question before the first time.</summary>
    public static string SaysWhat(Sent what, string company) => what switch
    {
        Sent.Request => L.T("Your words and the types and number of the files go to {0}, and its terms apply to them. The names and contents of the files stay here.", company) + " " + L.T("This yes also holds for later requests in Do it."),
        Sent.Data => L.T("The recognised text of the receipt or invoice goes to {0}, and its terms apply to it. The file itself, its name and its pictures stay here.", company) + " " + L.T("This yes also holds for the other files here and for later ones in Receipt to Excel."),
        _ => L.T("The text of the document goes to {0}, and its terms apply to it. The file itself, its name and its pictures stay here.", company) + " " + L.T("This yes also holds for documents you ask about later."),
    };

    public static string Asks(Sent what, string company) => what switch { Sent.Request => L.T("Send your request to {0}?", company), Sent.Data => L.T("Send the text of receipts to {0}?", company), _ => L.T("Send the document's text to {0}?", company) };

    static async Task Consent(Job job, Chat chat, Sent what)
    {
        if (!chat.Online || Agreed(what, chat.Company)) return;
        if (job.Ask == null) throw new InvalidOperationException(what switch
        {
            Sent.Request => L.En("Your request would be sent to {0}: add --agree if that's all right", chat.Company),
            Sent.Data => L.En("The text of the receipt would be sent to {0}: agree to it in the app first", chat.Company),
            _ => L.En("The text of the document would be sent to {0}: add --agree if that's all right", chat.Company),
        });
        if (!await job.Ask(Asks(what, chat.Company), SaysWhat(what, chat.Company), L.T("Send"), L.T("No"), null))
            throw new OperationCanceledException();
        Agree(what, chat.Company);
    }
}

/// <summary>One model that answers one question at a time: no memory of the last one, no tools, nothing it can start.</summary>
public sealed class Chat
{
    readonly Wire _wire;
    readonly string? _key;
    readonly Llama? _llama;
    string _model;
    // what this server turned down, found out by asking
    bool _shapes = true, _newer, _plain;

    internal Chat(Wire wire, string? key, string model) => (_wire, _key, _model) = (wire, key, model.Trim());
    internal Chat(Llama llama) => (_wire, _key, _model, _llama) = (llama.Wire, llama.Key, "local", llama);

    public string Company => _llama != null ? L.T("On this computer") : _wire.Host;
    /// <summary>For the "answered by" line.</summary>
    public string Name => _llama != null ? _llama.Name : $"{_model} · {_wire.Host}";
    /// <summary>Anywhere but this computer, a server on the local network too: it is asked about by name first.</summary>
    public bool Online => _llama == null && !(Uri.TryCreate(_wire.Origin, UriKind.Absolute, out var u) && u.IsLoopback);

    /// <summary>Characters of a document that go into one question: less on this computer, where reading takes the time.</summary>
    public int Room => _llama != null ? 6500 : 12000;

    const int MostBytes = 2 << 20, MostText = 60_000;

    async Task<(int Code, string Text)> Call(HttpMethod m, string path, JsonNode? body, int seconds, CancellationToken ct) =>
        await _wire.Once(m, path, body, h => { if (_key != null) h.TryAddWithoutValidation("Authorization", "Bearer " + _key); }, Company, MostBytes, seconds, ct);

    IOException No(int code, string text)
    {
        var said = Wire.Said(text, _key);
        return new(code is 401 or 403 ? L.En("{0} didn't accept the key", Company) + (said.Length > 0 ? $" ({said})" : "")
            : code == 429 ? L.En("{0} is getting too many requests; try again in a few minutes", Company)
            : code is >= 300 and < 400 ? L.En("{0} sends to another address, which Convertino doesn't follow", Company)
            : said.Length > 0 ? L.En("{0} said no: {1}", Company, said) : L.En("{0} answered with error {1}", Company, code));
    }

    /// <summary>No model named: the first the server has.</summary>
    internal async Task Ready(CancellationToken ct)
    {
        if (_model.Length > 0) return;
        var (code, text) = await Call(HttpMethod.Get, "/models", null, 20, ct);
        if (code is 401 or 403) throw No(code, text);
        _model = (code is >= 200 and < 300 ? Read.Array(Parse(text).Get("data")).Select(x => x.Get("id").Str()).FirstOrDefault(x => x.Length is > 0 and < 200 && !x.Contains("embed", StringComparison.OrdinalIgnoreCase)) : null)
            ?? throw new InvalidOperationException(L.En("{0} doesn't say which models it has: enter the name of one", Company));
    }

    /// <summary>The model's own words, or JSON when a shape is asked for (which it may or may not keep to: check it).</summary>
    public async Task<string> Say(string system, string user, JsonObject? shape, int tokens, CancellationToken ct)
    {
        using var busy = _llama?.Busy();
        for (int turn = 0; ; turn++)
        {
            var body = new JsonObject
            {
                ["model"] = _model, ["stream"] = false,
                [_newer ? "max_completion_tokens" : "max_tokens"] = _llama != null ? tokens : tokens * 4, // a model that thinks first needs the room for it
                ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = system }, new JsonObject { ["role"] = "user", ["content"] = user }),
            };
            if (!_plain) body["temperature"] = 0;
            if (shape != null && _shapes)
                body["response_format"] = new JsonObject { ["type"] = "json_schema", ["json_schema"] = new JsonObject { ["name"] = "answer", ["schema"] = shape.DeepClone() } };
            int code;
            string text;
            try { (code, text) = await Call(HttpMethod.Post, "/chat/completions", body, _llama != null ? 900 : 300, ct); }
            catch (IOException ex) when (_llama?.Fell() == true) { throw new IOException(L.En("The AI model stopped in the middle of its answer. Try again."), ex); }
            if (code is 400 or 422 && turn < 3)
            {
                // servers differ in what they take: leave out what this one names, else the answer's shape
                if (!_newer && text.Contains("max_completion_tokens", StringComparison.Ordinal)) { _newer = true; continue; }
                if (!_plain && text.Contains("temperature", StringComparison.OrdinalIgnoreCase)) { _plain = true; continue; }
                if (shape != null && _shapes) { _shapes = false; continue; }
            }
            if (code is 429 or 500 or 502 or 503 or 529 && turn < 1) { await Task.Delay(1500, ct); continue; }
            if (code is < 200 or >= 300) throw No(code, text);
            var choice = Read.Array(Parse(text).Get("choices")).FirstOrDefault();
            var s = Regex.Replace(choice.Get("message").Get("content").Str(), @"^\s*<think>.*?(</think>|\z)", "", RegexOptions.Singleline).Trim();
            if (s.Length == 0 && choice.Get("finish_reason").Str() == "length") throw new InvalidDataException(L.En("The model {0} thought for too long and gave no answer; try another one", _model));
            if (s.Length == 0) throw Odd();
            if (s.Length > MostText) throw new InvalidDataException(L.En("{0} sent far too long an answer", Company));
            return s;
        }
    }

    InvalidDataException Odd() => new(L.En("{0} answered with something that is no answer", Company));

    JsonNode Parse(string text)
    {
        try { return JsonNode.Parse(text, null, new() { MaxDepth = 32 }) ?? throw Odd(); }
        catch (Exception ex) when (ex is JsonException or ArgumentException) { throw Odd(); }
    }

    /// <summary>
    /// The JSON object asked for. Models wrap it in a fence or a sentence, so the first whole {…} counts; null when there is
    /// none. Only the shape of JSON is certain here, no name, type or value in it.
    /// </summary>
    public async Task<JsonObject?> Fill(string system, string user, JsonObject shape, string example, int tokens, CancellationToken ct) =>
        Object(await Say(system + "\nAnswer with one JSON object only, like " + example, user, shape, tokens, ct));

    internal static JsonObject? Object(string s)
    {
        for (int from = s.IndexOf('{'), tries = 0; from >= 0 && tries < 20; from = s.IndexOf('{', from + 1), tries++)
        {
            int depth = 0;
            bool quoted = false;
            for (int i = from; i < s.Length; i++)
            {
                char c = s[i];
                if (quoted) { if (c == '\\') i++; else if (c == '"') quoted = false; }
                else if (c == '"') quoted = true;
                else if (c == '{') depth++;
                else if (c == '}' && --depth == 0)
                {
                    try
                    {
                        var o = JsonNode.Parse(s[from..(i + 1)], null, new() { MaxDepth = 16, AllowTrailingCommas = true }) as JsonObject;
                        _ = o?.Count; // the same name twice only fails once it's looked into
                        return o;
                    }
                    catch (Exception ex) when (ex is JsonException or ArgumentException) { break; }
                }
            }
        }
        return null;
    }

    /// <summary>The start of a JSON shape: an object with these fields, all of them wanted and no others.</summary>
    internal static JsonObject Shape(params (string Name, JsonObject Type)[] fields)
    {
        var p = new JsonObject();
        foreach (var (n, t) in fields) p[n] = t;
        return new() { ["type"] = "object", ["properties"] = p, ["required"] = Read.List(fields.Select(f => f.Name)), ["additionalProperties"] = false };
    }
    internal static JsonObject Text => new() { ["type"] = "string" };
    /// <summary>A text of limited length, so an answer that repeats itself comes to an end.</summary>
    internal static JsonObject Short(int most) => new() { ["type"] = "string", ["maxLength"] = most };
    internal static JsonObject YesNo => new() { ["type"] = "boolean" };
    internal static JsonObject Many(JsonObject of, int most) => new() { ["type"] = "array", ["maxItems"] = most, ["items"] = of };
}
