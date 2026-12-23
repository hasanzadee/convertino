using System.Globalization;

namespace Convertino.Services;

/// <summary>What the Translate window shows and remembers, the same for WPF and Avalonia: they only draw it.</summary>
public sealed class TranslateForm
{
    readonly IReadOnlyList<string> _files;
    readonly TranslatePrefs _prefs = Settings.Current.Translate;
    IReadOnlyList<Tongue>? _known;
    bool _picked;

    public TranslateForm(IReadOnlyList<string> files)
    {
        _files = files;
        Engine = TranslateEngines.Known(_prefs.Engine) ? _prefs.Engine : "local";
        To = Translate.DefaultTo;
        Url = Engine == "llm" ? _prefs.LlmUrl : _prefs.LibreUrl;
        Model = _prefs.LlmModel;
        var other = Translate.Formats(files);
        bool same = files.All(Translatable.Handles);
        var own = files.Select(f => Kinds.Ext(f)).Distinct().ToList();
        Formats = [.. same ? new (string?, string)[] { (null, own.Count == 1 ? own[0].ToUpperInvariant() : L.T("Same as now")) } : [], .. other.Select(f => ((string?)f, f.ToUpperInvariant()))];
        As = Formats.Count > 0 ? Formats[0].Id : null;
    }

    public string Engine { get; private set; }
    public string To { get; private set; }
    /// <summary>Null: found out.</summary>
    public string? From { get; private set; }
    /// <summary>What the first file seems to be in.</summary>
    public string? Found { get; private set; }
    public string? As { get; set; }
    public string Url { get; set; }
    public string Model { get; set; }
    public IReadOnlyList<(string? Id, string Label)> Formats { get; }
    /// <summary>The list chooses the language it is in, not the one it goes to.</summary>
    public bool PickFrom { get; set; }

    public bool NeedsKey => TranslateEngines.All.First(e => e.Id == Engine).Key;
    public bool NeedsUrl => TranslateEngines.All.First(e => e.Id == Engine).Url;
    /// <summary>There is a key for what is chosen now, and for this address. Known a moment later: <see cref="LookForKey"/>.</summary>
    public bool KeyKept { get; private set; }
    public string KeyLabel => KeyKept ? L.T("API key (kept; type to change it)") : Engine is "libre" or "llm" ? L.T("API key, if it needs one") : L.T("API key");

    public void Use(string engine)
    {
        Engine = engine;
        Url = engine == "llm" ? _prefs.LlmUrl : _prefs.LibreUrl;
        _known = null;
        KeyKept = false;
    }

    /// <summary>The server the key is for: null for a company, empty for an address that isn't one yet.</summary>
    string? Server => NeedsUrl ? Wire.OriginOf(Url) ?? "" : null;
    static Task<bool> Has(string engine, string? server) => server == "" ? Task.FromResult(false) : Task.Run(() => Secrets.Has(engine, server));

    /// <summary>Is a key kept? Not asked in the window's own thread: the system's keychain can take seconds.</summary>
    public async Task LookForKey(CancellationToken ct, bool typing = false)
    {
        if (typing) { KeyKept = false; var now = Url; await Task.Delay(400, ct); if (Url != now) return; }
        if (!NeedsKey) return;
        var (engine, server) = (Engine, Server);
        bool has = await Has(engine, server);
        ct.ThrowIfCancellationRequested();
        if (engine == Engine && server == Server) KeyKept = has;
    }

    public void Pick(string? code) { _picked = true; if (PickFrom) From = code; else if (code != null) To = code; }

    public string FromLabel => L.T("From: {0}", From != null ? Languages.Name(From) : Found != null ? L.T("{0} (found out)", Languages.Name(Found)) : L.T("found out"));
    public string ToLabel => L.T("To: {0}", Languages.Name(To));

    /// <summary>Look at the first file, and ask the engine what it speaks. Asked without sending any text, and only where that was agreed to.</summary>
    public async Task Load(CancellationToken ct)
    {
        Found ??= await Translate.Sniff(_files[0], ct);
        // offered the language it is in already: rather the last other one
        if (!_picked && Found != null && Languages.Same(Found, To)) To = ((string[])[.. _prefs.Recent, L.Code, CultureInfo.InstalledUICulture.TwoLetterISOLanguageName, "en"]).FirstOrDefault(c => !Languages.Same(c, Found)) ?? To;
        var engine = Engine;
        try
        {
            if (engine is "local" or "llm") { _known = engine == "local" ? LocalTranslator.Known : null; return; }
            if (engine != "libre" && !await Has(engine, null) || engine == "libre" && _prefs.LibreUrl.Length == 0) return;
            var t = await TranslateEngines.Open(engine, _prefs, ct);
            if (t.Online && !_prefs.Agreed.Contains(t.Company)) return;
            var known = await t.Languages(ct);
            if (engine == Engine && known.Count > 0) _known = known;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Info($"translate window: languages of {engine}: {ex.Message}"); }
    }

    /// <summary>The languages with these letters in one of their names, the last used first, then by name.</summary>
    public List<(string Code, string Name, string Tip)> List(string search)
    {
        search = search.Trim();
        var known = (_known ?? [.. Languages.All.Select(c => new Tongue(c, Languages.Name(c)))]).Where(t => PickFrom ? t.Source : t.Target).DistinctBy(t => t.Code);
        static string Here(string code) { try { return CultureInfo.GetCultureInfo(code).DisplayName; } catch (CultureNotFoundException) { return ""; } }
        bool Fits(Tongue t) => search.Length == 0 || t.Code.StartsWith(search, StringComparison.OrdinalIgnoreCase)
            || new[] { t.Name, Languages.English(t.Code), Here(t.Code) }.Any(n => CultureInfo.InvariantCulture.CompareInfo.IndexOf(n, search, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
        int Used(string code) => _prefs.Recent.IndexOf(code) is >= 0 and var i ? i : 99;
        return [.. known.Where(Fits).OrderBy(t => PickFrom ? 0 : Used(t.Code)).ThenBy(t => t.Name, StringComparer.Create(CultureInfo.InvariantCulture, true))
            .Select(t => (t.Code, t.Name, Languages.English(t.Code) is { Length: > 0 } en && en != t.Name ? $"{en} ({t.Code})" : t.Code))];
    }

    /// <summary>Where the text goes, and what it costs: said before the button is pressed.</summary>
    public string Note
    {
        get
        {
            if ((From ?? Found) is { } now && Languages.Same(now, To)) return L.T("This is in {0} already", Languages.Name(To));
            if (Engine == "local")
            {
                long size = LocalTranslator.Needs(From ?? Found, To).Where(m => !m.Installed).Sum(m => m.Size);
                return L.T("Runs on this computer; the text is never sent anywhere.") + (size > 0 ? " " + L.T("Downloaded once: {0}.", Paths.HumanSize(size)) : "");
            }
            if (Engine is "google" or "deepl") return L.T("The text of the files is sent to {0} over the internet, under your own account and its prices.", Engine == "google" ? "Google" : "DeepL");
            return L.T("The text of the files is sent to this server. On your own computer it stays there; anywhere else you are asked first.");
        }
    }

    /// <summary>The window's answer, kept for next time. A key goes to the keychain of the system, never into the settings.</summary>
    public async Task<PetalAction> Choose(string key, CancellationToken ct)
    {
        var (engine, server) = (Engine, Server);
        if (NeedsUrl && Url.Trim().Length == 0) throw new ArgumentException(Engine == "llm" ? L.En("Enter the address of the AI model server") : L.En("Enter the address of the LibreTranslate server"));
        if (server == "") throw new ArgumentException(L.En("That doesn't look like a server address"));
        if (From != null && Languages.Same(From, To)) throw new ArgumentException(L.En("This is in {0} already", Languages.Name(To)));
        if (NeedsKey && key.Trim().Length > 0) await Task.Run(() => Secrets.Set(engine, key, server), ct);
        else if (server == null && NeedsKey && !await Has(engine, null)) throw new ArgumentException(L.En("{0} needs your own API key", engine == "google" ? "Google Cloud" : "DeepL"));
        ct.ThrowIfCancellationRequested();
        if (Engine == "llm") (_prefs.LlmUrl, _prefs.LlmModel) = (Url.Trim(), Model.Trim()); else if (Engine == "libre") _prefs.LibreUrl = Url.Trim();
        _prefs.Engine = Engine;
        _prefs.Used(To);
        Settings.Current.Save();
        // the size shown was for what the first file is in: where that's not known, or others may differ, it's asked again
        return Translate.Petal(new(To, From, Engine, As, Agreed: From != null || Found != null && _files.Count == 1));
    }
}
