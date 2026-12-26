using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tongues = System.Collections.Generic.IReadOnlyList<Convertino.Services.Tongue>;

namespace Convertino.Services;

/// <summary>The choices of the Translate window, remembered. Keys are not here: <see cref="Secrets"/>.</summary>
public sealed class TranslatePrefs
{
    public string Engine { get; set; } = "local";
    public string To { get; set; } = "";
    /// <summary>LibreTranslate or a compatible server.</summary>
    public string LibreUrl { get; set; } = "";
    /// <summary>An OpenAI-compatible server; Ollama's own address by default.</summary>
    public string LlmUrl { get; set; } = "http://localhost:11434/v1";
    public string LlmModel { get; set; } = "";
    /// <summary>Last used first.</summary>
    public List<string> Recent { get; set; } = [];
    /// <summary>The companies and servers the user agreed to send text to.</summary>
    public List<string> Agreed { get; set; } = [];

    public void Used(string to)
    {
        To = to;
        Recent.RemoveAll(r => r == to);
        Recent.Insert(0, to);
        if (Recent.Count > 8) Recent.RemoveRange(8, Recent.Count - 8);
    }
}

/// <summary>The engines to choose from, and how they reach their servers.</summary>
public static class TranslateEngines
{
    /// <summary>Id, name, whether it takes a key of the user's own, whether it needs an address.</summary>
    public static readonly (string Id, string Name, bool Key, bool Url)[] All =
    [
        ("local", L.En("On this computer"), false, false),
        ("google", "Google Cloud", true, false),
        ("deepl", "DeepL", true, false),
        ("libre", "LibreTranslate", true, true),
        ("llm", L.En("AI model server"), true, true),
    ];

    public static bool Known(string id) => All.Any(e => e.Id == id);

    /// <summary>The address in use for an engine that has one: the one given now, from a variable, or from the settings.</summary>
    public static string Address(string id, TranslatePrefs prefs, string? url = null)
    {
        if (string.IsNullOrWhiteSpace(url)) url = Environment.GetEnvironmentVariable(Secrets.Place(id)) is { Length: > 0 } v ? v : id == "llm" ? prefs.LlmUrl : prefs.LibreUrl;
        if (string.IsNullOrWhiteSpace(url)) throw new InvalidOperationException(id == "llm" ? L.En("Enter the address of the AI model server") : L.En("Enter the address of the LibreTranslate server"));
        url = url.Trim().TrimEnd('/');
        if (id == "libre") return Regex.Replace(url, "/translate$", "");
        url = Regex.Replace(url, "/(chat/completions|models)$", "");
        return Regex.IsMatch(url, @"/v\d+[a-z]*(/[^/]+)*$") ? url : url + "/v1";
    }

    /// <summary>Ready to use, or an exception that says what's missing. Nothing is sent to anyone yet.</summary>
    public static async Task<ITranslator> Open(string id, TranslatePrefs prefs, CancellationToken ct, string? url = null, string? model = null)
    {
        bool own = id is "libre" or "llm";
        var wire = own ? await Wire.To(Address(id, prefs, url), ct) : null;
        // a system keychain may take its time, or ask for its password
        var key = id == "local" ? null : await Task.Run(() => Secrets.Get(id, wire?.Origin), ct);
        switch (id)
        {
            case "local": return new LocalTranslator();
            case "google":
                return new GoogleTranslator(await Wire.To(Test("GOOGLE") ?? "https://translation.googleapis.com", ct), key ?? throw NoKey("Google Cloud"));
            case "deepl":
                key = key ?? throw NoKey("DeepL");
                return new DeepLTranslator(await Wire.To(Test("DEEPL") ?? (key.EndsWith(":fx", StringComparison.Ordinal) ? "https://api-free.deepl.com" : "https://api.deepl.com"), ct), key);
            case "libre":
                return new LibreTranslator(wire!, key);
            case "llm":
                return new LlmTranslator(wire!, key, !string.IsNullOrWhiteSpace(model) ? model : Environment.GetEnvironmentVariable("CONVERTINO_LLM_MODEL") is { Length: > 0 } m ? m : prefs.LlmModel);
        }
        throw new ArgumentException(id);
    }

    static InvalidOperationException NoKey(string name) => new(L.En("{0} needs your own API key", name));

    /// <summary>For tests, a stand-in for the real service, and only one on this computer: a key never goes to an address from a variable.</summary>
    static string? Test(string name) => Environment.GetEnvironmentVariable($"CONVERTINO_{name}_URL") is { Length: > 0 } u && Uri.TryCreate(u, UriKind.Absolute, out var x) && x.IsLoopback ? u : null;
}

/// <summary>
/// The way to one server: https, or plain http when it is this computer or the local network (checked again at the moment of
/// connecting, whatever its name then resolves to). No redirects, so a key can't be carried off to another host.
/// </summary>
public sealed class Wire
{
    static readonly HttpClient Web = Client(local: false), Near = Client(local: true);

    public string Base { get; }
    public string Host { get; }
    public bool Local { get; }
    /// <summary>Scheme, host and port: whom a key belongs to.</summary>
    public string Origin { get; }

    Wire(string url, Uri u, bool local) => (Base, Host, Local, Origin) = (url, u.IsDefaultPort ? u.IdnHost : $"{u.IdnHost}:{u.Port}", local, OriginOf(u));

    static string OriginOf(Uri u) => $"{u.Scheme}://{u.IdnHost.ToLowerInvariant()}:{u.Port}";
    /// <summary>Null for what is no address (yet).</summary>
    public static string? OriginOf(string address) { try { return OriginOf(Parse(address)); } catch (ArgumentException) { return null; } }

    static HttpClient Client(bool local)
    {
        var h = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(20), PooledConnectionLifetime = TimeSpan.FromMinutes(5), UseProxy = !local };
        if (local)
            h.ConnectCallback = async (c, ct) =>
            {
                var all = IPAddress.TryParse(c.DnsEndPoint.Host, out var ip) ? [ip] : await Dns.GetHostAddressesAsync(c.DnsEndPoint.Host, ct);
                var near = all.Where(Fetch.IsLocal).ToArray();
                if (near.Length == 0) throw new HttpRequestException(L.En("{0} isn't on the local network", c.DnsEndPoint.Host));
                var s = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try { await s.ConnectAsync(near, c.DnsEndPoint.Port, ct); return new NetworkStream(s, true); }
                catch { s.Dispose(); throw; }
            };
        var http = new HttpClient(h) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 16 << 20 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Convertino/" + Cli.Version);
        return http;
    }

    static Uri Parse(string address)
    {
        address = address.Trim().TrimEnd('/');
        if (!address.Contains("://")) address = (Regex.IsMatch(address, @"^(localhost|\d+\.\d+\.\d+\.\d+|\[[0-9a-fA-F:]+\])(:\d+)?(/|$)") ? "http://" : "https://") + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.Host.Length == 0 || u.UserInfo.Length > 0 || u.Query.Length > 0 || u.Fragment.Length > 0)
            throw new ArgumentException(L.En("That doesn't look like a server address"));
        return u;
    }

    public static async Task<Wire> To(string address, CancellationToken ct)
    {
        var u = Parse(address);
        bool local = await Fetch.IsLocalHost(u.Host.Trim('[', ']'), ct);
        if (u.Scheme == "http" && !local) throw new ArgumentException(L.En("Only https addresses, except on this computer or the local network"));
        return new(u.GetLeftPart(UriPartial.Path).TrimEnd('/'), u, local);
    }

    /// <summary>One JSON request, tried again after a pause when the server is busy.</summary>
    /// <param name="secret">The key, so it can be cut out of an error the server words with it.</param>
    public async Task<JsonNode> Json(HttpMethod method, string path, JsonNode? body, Action<HttpRequestHeaders> auth, string company, int seconds, CancellationToken ct, string? secret = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(seconds));
            TimeSpan? wait = null;
            try
            {
                using var ask = new HttpRequestMessage(method, Base + path);
                if (body != null) ask.Content = new StringContent(body.ToJsonString(Lax), Encoding.UTF8, "application/json");
                auth(ask.Headers);
                using var r = await (Local ? Near : Web).SendAsync(ask, HttpCompletionOption.ResponseContentRead, limit.Token);
                var text = await r.Content.ReadAsStringAsync(limit.Token);
                int code = (int)r.StatusCode;
                if (code is >= 200 and < 300)
                {
                    try { return JsonNode.Parse(text) ?? throw new JsonException(); }
                    catch (JsonException) { throw Odd(company); }
                }
                var said = Said(text, secret);
                bool Says(string rx) => Regex.IsMatch(said, rx, RegexOptions.IgnoreCase);
                bool slow = code is 429 or 529 || code == 403 && Says("rate limit|per minute|per user");
                bool spent = code == 456 || code is 402 or 403 or 429 && Says("daily limit|quota exceeded|current quota|insufficient_quota|character limit") && !Says("per minute|rate limit");
                if (spent || attempt >= 5 || !(slow || code is 500 or 502 or 503 or 504))
                    throw new IOException(spent ? L.En("The {0} account has used up its characters for now", company)
                        : slow ? L.En("{0} is getting too many requests; try again in a few minutes", company)
                        : code == 413 ? L.En("{0} says the text is too long for one request", company)
                        : code is 401 or 403 || code == 400 && Says("API key") ? L.En("{0} didn't accept the key", company) + (said.Length > 0 ? $" ({said})" : "")
                        : code is >= 300 and < 400 ? L.En("{0} sends to another address, which Convertino doesn't follow", company)
                        : said.Length > 0 ? L.En("{0} said no: {1}", company, said) : L.En("{0} answered with error {1}", company, code));
                wait = r.Headers.RetryAfter?.Delta ?? (r.Headers.RetryAfter?.Date is { } d ? d - DateTimeOffset.UtcNow : null);
                Log.Info($"translate: {company} {code}, attempt {attempt + 1}");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { if (attempt >= 1) throw new IOException(L.En("{0} didn't answer in time", company)); }
            catch (HttpRequestException ex)
            {
                if (ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused } || attempt >= 2)
                    throw new IOException(Local ? L.En("Nothing answers at {0}: is the server running?", Host) : L.En("Couldn't reach {0}", company), ex);
            }
            double pause = Math.Min(60, wait?.TotalSeconds ?? Math.Pow(2, attempt));
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(.5, pause) + Random.Shared.NextDouble() * .5), ct);
        }
    }

    /// <summary>One request with no second try, for answers that take minutes, read only as far as <paramref name="most"/> bytes: a server that never stops sending is cut off.</summary>
    internal async Task<(int Code, string Text)> Once(HttpMethod method, string path, JsonNode? body, Action<HttpRequestHeaders> auth, string company, int most, int seconds, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            using var ask = new HttpRequestMessage(method, Base + path);
            if (body != null) ask.Content = new StringContent(body.ToJsonString(Lax), Encoding.UTF8, "application/json");
            auth(ask.Headers);
            using var r = await (Local ? Near : Web).SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            await using var s = await r.Content.ReadAsStreamAsync(limit.Token);
            using var all = new MemoryStream();
            var buf = new byte[1 << 14];
            for (int n; (n = await s.ReadAsync(buf, limit.Token)) > 0;)
            {
                if (all.Length + n > most) throw new InvalidDataException(L.En("{0} sent far too long an answer", company));
                all.Write(buf, 0, n);
            }
            return ((int)r.StatusCode, Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException(L.En("{0} didn't answer in time", company)); }
        catch (Exception ex) when (ex is HttpRequestException || ex is IOException { InnerException: SocketException })
        {
            throw new IOException(Local && ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused } ? L.En("Nothing answers at {0}: is the server running?", Host) : L.En("Couldn't reach {0}", company), ex);
        }
    }

    public static InvalidDataException Odd(string company) => new(L.En("{0} answered with something else than a translation", company));

    // readable letters rather than \u escapes: a request is limited in bytes
    static readonly JsonSerializerOptions Lax = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The message in an error answer, short, on one line, without the key should the server repeat it.</summary>
    internal static string Said(string body, string? secret)
    {
        string s = "";
        try
        {
            var n = JsonNode.Parse(body) as JsonObject;
            s = ((n?["error"] as JsonObject)?["message"] ?? n?["error"] ?? n?["message"] ?? n?["detail"])?.ToString() ?? "";
        }
        catch (JsonException) { }
        if (!string.IsNullOrEmpty(secret)) s = s.Replace(secret, "…");
        s = Regex.Replace(Regex.Replace(s, "<[^>]+>", ""), @"\s+", " ").Trim().TrimEnd('.');
        return s.Length > 90 ? s[..90] + "…" : s;
    }
}

/// <summary>Google Cloud Translation, Basic (v2), with the user's own API key.</summary>
sealed class GoogleTranslator(Wire wire, string key) : ITranslator
{
    public string Id => "google";
    public string Company => "Google";
    public bool Online => true;
    public TagStyle Tags => TagStyle.Html;
    public (int, int, int) Limits => (100, 5000, 4);

    Task<JsonNode> Call(HttpMethod m, string path, JsonNode? body, CancellationToken ct) => wire.Json(m, "/language/translate/v2" + path, body, h => h.TryAddWithoutValidation("x-goog-api-key", key), Company, 60, ct, key);

    static string Code(string c) => c switch { "zh-Hans" or "zh" => "zh-CN", "zh-Hant" => "zh-TW", "nb" => "no", "en-GB" or "en-US" => "en", "es-419" => "es", _ => c };

    public async Task<(IReadOnlyList<string>, string?)> Translate(IReadOnlyList<string> texts, string? from, string to, CancellationToken ct)
    {
        var body = new JsonObject { ["q"] = Read.List(texts), ["target"] = Code(to), ["format"] = "html" };
        if (from != null) body["source"] = Code(from);
        var r = Read.Array((await Call(HttpMethod.Post, "", body, ct)).Get("data").Get("translations"));
        return ([.. r.Select(x => x.Get("translatedText").Str())], Services.Languages.Norm(r.FirstOrDefault().Get("detectedSourceLanguage").Str()));
    }

    public async Task<Tongues> Languages(CancellationToken ct) => Read.Tongues((await Call(HttpMethod.Get, "/languages?target=en", null, ct)).Get("data").Get("languages"), "language");
}

/// <summary>DeepL's API, free or pro by the key.</summary>
sealed class DeepLTranslator(Wire wire, string key) : ITranslator
{
    public string Id => "deepl";
    public string Company => "DeepL";
    public bool Online => true;
    public TagStyle Tags => TagStyle.Xml;
    public (int, int, int) Limits => (50, 24_000, 3);

    Task<JsonNode> Call(HttpMethod m, string path, JsonNode? body, CancellationToken ct) => wire.Json(m, path, body, h => h.TryAddWithoutValidation("Authorization", "DeepL-Auth-Key " + key), Company, 90, ct, key);

    static string Target(string c) => c switch { "en" => "EN-US", "pt" => "PT-PT", "zh-Hans" or "zh" => "ZH-HANS", "zh-Hant" => "ZH-HANT", _ => c.ToUpperInvariant() };

    public async Task<(IReadOnlyList<string>, string?)> Translate(IReadOnlyList<string> texts, string? from, string to, CancellationToken ct)
    {
        var body = new JsonObject { ["text"] = Read.List(texts), ["target_lang"] = Target(to), ["tag_handling"] = "xml" };
        if (from != null) body["source_lang"] = (from.StartsWith("zh", StringComparison.Ordinal) ? "zh" : Services.Languages.Base(from)).ToUpperInvariant();
        var r = Read.Array((await Call(HttpMethod.Post, "/v2/translate", body, ct)).Get("translations"));
        return ([.. r.Select(x => x.Get("text").Str())], Services.Languages.Norm(r.FirstOrDefault().Get("detected_source_language").Str()));
    }

    public async Task<Tongues> Languages(CancellationToken ct) => Read.Tongues(await Call(HttpMethod.Get, "/v3/languages?resource=translate_text", null, ct), "lang");
}

/// <summary>LibreTranslate, on the user's own computer or anywhere, and servers that speak like it.</summary>
sealed class LibreTranslator(Wire wire, string? key) : ITranslator
{
    public string Id => "libre";
    public string Company => wire.Host;
    public bool Online => !wire.Local;
    public string Key => "libre " + wire.Base;
    public TagStyle Tags => TagStyle.Html;
    public (int, int, int) Limits => (20, 2000, 2);

    Task<JsonNode> Call(HttpMethod m, string path, JsonNode? body, CancellationToken ct) => wire.Json(m, path, body, _ => { }, Company, 300, ct, key);

    static string Code(string c) => c == "zh" ? "zh-Hans" : c.StartsWith("zh", StringComparison.Ordinal) || c == "pt-BR" ? c : Services.Languages.Base(c);

    public async Task<(IReadOnlyList<string>, string?)> Translate(IReadOnlyList<string> texts, string? from, string to, CancellationToken ct)
    {
        var body = new JsonObject { ["q"] = Read.List(texts), ["source"] = from == null ? "auto" : Code(from), ["target"] = Code(to), ["format"] = "html" };
        if (key != null) body["api_key"] = key;
        var r = await Call(HttpMethod.Post, "/translate", body, ct);
        var (text, found) = (r.Get("translatedText"), r.Get("detectedLanguage"));
        if (found is JsonArray a) found = a.FirstOrDefault();
        return (text is JsonArray all ? [.. all.Select(x => x.Str())] : [text.Str()], Services.Languages.Norm(found.Get("language").Str()));
    }

    public async Task<Tongues> Languages(CancellationToken ct) => Read.Tongues(await Call(HttpMethod.Get, "/languages", null, ct), "code");
}

/// <summary>A language model behind an OpenAI-compatible address: Ollama, LM Studio, llama.cpp, or a paid one with a key.</summary>
sealed class LlmTranslator(Wire _wire, string? _key, string model) : ITranslator
{
    string _model = model.Trim();

    public string Id => "llm";
    public string Company => _wire.Host;
    public bool Online => !_wire.Local;
    public string Key => $"llm {_wire.Base} {_model}";
    public TagStyle Tags => TagStyle.Plain;
    // one paragraph at a time: small models lose count of a list
    public (int, int, int) Limits => (1, 4000, _wire.Local ? 2 : 4);

    Task<JsonNode> Call(HttpMethod m, string path, JsonNode? body, CancellationToken ct) =>
        _wire.Json(m, path, body, h => { if (_key != null) h.TryAddWithoutValidation("Authorization", "Bearer " + _key); }, Company, m == HttpMethod.Get ? 20 : 600, ct, _key);

    /// <summary>No model named: the first the server has.</summary>
    public async Task Ready(CancellationToken ct)
    {
        if (_model.Length == 0)
            _model = Read.Array((await Call(HttpMethod.Get, "/models", null, ct)).Get("data")).Select(x => x.Get("id").Str()).FirstOrDefault(x => x.Length > 0 && !x.Contains("embed", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException(L.En("The server at {0} has no model loaded", Company));
    }

    public async Task<(IReadOnlyList<string>, string?)> Translate(IReadOnlyList<string> texts, string? from, string to, CancellationToken ct)
    {
        var r = new List<string>();
        foreach (var t in texts)
        {
            var ask = $"Translate the following text{(from == null ? "" : " from " + Services.Languages.English(from))} into {Services.Languages.English(to)}."
                + (Regex.IsMatch(t, @"<\d+/?>") ? " Keep every numbered tag, like <1>…</1> or <2/>, around the words it belongs to." : "")
                + " Note that you should only output the translated result without any additional explanation:\n\n" + t;
            var body = new JsonObject { ["model"] = _model, ["temperature"] = 0, ["stream"] = false, ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = ask }) };
            var choice = Read.Array((await Call(HttpMethod.Post, "/chat/completions", body, ct)).Get("choices")).FirstOrDefault();
            var s = Regex.Replace(choice.Get("message").Get("content").Str(), @"^\s*<think>.*?</think>", "", RegexOptions.Singleline).Trim();
            if (s.StartsWith("```", StringComparison.Ordinal) && !t.Contains("```")) s = Regex.Replace(s, @"^```\w*\s*|\s*```$", "");
            if (s.Length > 1 && s[0] is '"' or '“' && s[^1] is '"' or '”' && t[0] is not ('"' or '“' or '«' or '„')) s = s[1..^1];
            // a model that chats, or repeats itself until it runs out
            if (s.Length == 0 || choice.Get("finish_reason").Str() == "length" || s.Length > 8 * t.Length + 200) throw new InvalidDataException(L.En("The model {0} didn't answer with a translation; try another one", _model));
            r.Add(s);
        }
        return (r, null);
    }

    /// <summary>Whatever we have a name for: only the model knows which of them it speaks.</summary>
    public Task<Tongues> Languages(CancellationToken ct) => Task.FromResult<Tongues>([.. Services.Languages.All.Select(c => new Tongue(c, Services.Languages.Name(c)))]);
}

/// <summary>Answers read without trusting their shape: what isn't there is empty.</summary>
static class Read
{
    public static JsonNode? Get(this JsonNode? n, string name) => (n as JsonObject)?[name];
    public static string Str(this JsonNode? n) => n is JsonValue v ? v.ToString() : "";
    public static JsonArray Array(JsonNode? n) => n as JsonArray ?? [];
    public static JsonArray List(IEnumerable<string> texts) => new([.. texts.Select(t => (JsonNode?)JsonValue.Create(t))]);

    public static Tongues Tongues(JsonNode? list, string code)
    {
        static bool Yes(JsonNode? n) => n is not JsonValue v || !v.TryGetValue(out bool b) || b;
        return [.. Array(list).Select(x => (Code: Languages.Norm(x.Get(code).Str()), X: x)).Where(x => x.Code != null).GroupBy(x => x.Code!)
            .Select(g => new Tongue(g.Key, Languages.Name(g.Key, g.First().X.Get("name").Str()), g.Any(x => Yes(x.X.Get("usable_as_source"))), g.Any(x => Yes(x.X.Get("usable_as_target")))))];
    }
}
