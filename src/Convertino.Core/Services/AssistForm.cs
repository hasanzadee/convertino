using System.IO;

namespace Convertino.Services;

/// <summary>What the "Do it" and "Ask" windows show about the model and where it runs, the same for WPF and Avalonia: they only draw it.</summary>
public sealed class AssistForm
{
    readonly Sent _what;
    AssistantPrefs Prefs => Settings.Current.Assistant;

    public AssistForm(Sent what)
    {
        _what = what;
        Engine = Assistant.Chosen is { Length: > 0 } c ? c : Settings.Current.Assistant.Engine == "llm" ? "llm" : "local";
        Model = Assistant.Local;
        (Url, LlmModel) = (Environment.GetEnvironmentVariable(Secrets.Place("llm")) is { Length: > 0 } now ? now : Settings.Current.Translate.LlmUrl, Settings.Current.Translate.LlmModel);
        Graphics = Prefs.Graphics;
    }

    /// <summary>"local" or "llm".</summary>
    public string Engine { get; set; }
    public string Model { get; set; }
    public bool Graphics { get; set; }
    public string Url { get; set; }
    public string LlmModel { get; set; }

    /// <summary>A model is ready: the choice needn't take up the window.</summary>
    public static bool Ready => Assistant.Chosen != "";

    public static IEnumerable<(string Id, string Label)> Engines => [("local", L.T("On this computer")), ("llm", L.T("My own server or a company"))];
    public static IEnumerable<(string Id, string Label)> Sizes =>
        [(Assistant.Better, Size(L.T("Better"), Assistant.Better)), (Assistant.Small, Size(L.T("Small"), Assistant.Small))];
    static string Size(string label, string id) => $"{label} · {(Assistant.Installed(id) ? L.T("here") : Paths.HumanSize(Assistant.Needs(id)))}";

    /// <summary>One line for when the choice is folded away.</summary>
    public string Short => Engine == "local" ? L.T("{0}, on this computer", System.Text.RegularExpressions.Regex.Replace(Models.Get(Model).Name, @"\s*\(.*\)$", "")) : Host is { Length: > 0 } h ? h : L.T("My own server or a company");

    string Host { get { try { return new Uri(Wire.OriginOf(Url) ?? "").Host; } catch (UriFormatException) { return ""; } } }

    /// <summary>Where the words go, and what it costs: said before the button is pressed.</summary>
    public string Note
    {
        get
        {
            if (Engine == "llm") return _what == Sent.Request
                ? L.T("Your words and the types and number of the files go to this server. On your own computer they stay there; anywhere else you are asked first.")
                : L.T("The text of the document goes to this server. On your own computer it stays there; anywhere else you are asked first.");
            long size = Assistant.Needs(Model);
            return L.T("Runs on this computer; nothing is sent anywhere.") + (size > 0 ? " " + L.T("Downloaded once: {0}.", Paths.HumanSize(size)) : "") + " "
                + (Model == Assistant.Better ? L.T("Takes about 5 GB of memory while it works.") : L.T("Takes about 3 GB of memory while it works; makes more mistakes.")) + (Llama.Room(Models.Get(Model)) is { } lack ? " " + L.Saved(lack) : "");
        }
    }

    /// <summary>Is a key kept for this address? The system's keychain can take seconds, so never in the window's own thread.</summary>
    public async Task<bool> HasKey(CancellationToken ct)
    {
        var origin = Wire.OriginOf(Url);
        return origin != null && await Task.Run(() => Secrets.Has("llm", origin), ct);
    }

    /// <summary>Keep the choice and get the model ready. A download (with its size) and sending anything out are asked about with <paramref name="ask"/>.</summary>
    public async Task<Chat> Open(string key, Func<string, string, string, string, string?, Task<bool>> ask, Action<double> report, CancellationToken ct)
    {
        if (Engine == "llm")
        {
            if (Environment.GetEnvironmentVariable(Secrets.Place("llm")) is not { Length: > 0 })
            {
                if (Url.Trim().Length == 0) throw new ArgumentException(L.En("Enter the address of the AI model server"));
                if (Wire.OriginOf(Url) is not { } origin) throw new ArgumentException(L.En("That doesn't look like a server address"));
                if (key.Trim().Length > 0) await Task.Run(() => Secrets.Set("llm", key, origin), ct);
                (Settings.Current.Translate.LlmUrl, Settings.Current.Translate.LlmModel) = (Url.Trim(), LlmModel.Trim());
            }
        }
        (Prefs.Engine, Prefs.Model, Prefs.Graphics) = (Engine, Model, Graphics);
        Settings.Current.Save();
        var job = new Job { Inputs = [], Action = Catalog.Tool("assistant", "Assistant", "wand", "Assistant", _ => Task.CompletedTask), Token = ct, Ask = ask, OnProgress = report };
        return await Assistant.Open(job, _what, Engine, Engine == "local" ? Model : null);
    }
}
