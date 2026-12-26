namespace Convertino;

/// <summary>
/// What the panel is doing with the plugin catalogue, the same for both UI families: open or not, asking or not, what was
/// typed, what went wrong. Kept apart from the controls because the panel is rebuilt, and hides, while GitHub answers.
/// Everything here runs on the UI thread, and nothing is asked before <see cref="Agree"/>.
/// </summary>
/// <param name="changed">Draw the panel again.</param>
/// <param name="card">Show the card for this plugin; its answer installs it or not.</param>
public sealed class PluginDesk(Action changed, Action<Plugins.Staged> card)
{
    /// <summary>Longer lists are cut there; searching narrows them.</summary>
    public const int Most = 40;

    public bool Open { get; private set; }
    public string Words = "";
    public PluginCatalogue.View? List { get; private set; }
    /// <summary>GitHub is being asked for the list.</summary>
    public bool Asking { get; private set; }
    /// <summary>The plugin being fetched.</summary>
    public string? Getting { get; private set; }
    public string? Said;
    /// <summary>The plugin being switched, removed or let in. That waits for other Convertinos, so it's done beside the UI thread.</summary>
    public string? Busy { get; private set; }

    /// <summary>One change at a time; what went wrong ends up in <see cref="Said"/>.</summary>
    /// <param name="after">On the UI thread, before the panel is drawn again.</param>
    public async void Do(string id, Action change, Action? after = null)
    {
        if (Busy != null) return;
        (Busy, Said) = (id, null);
        changed();
        string? wrong = null;
        try { await Task.Run(change); }
        catch (Exception ex) { Log.Error($"plugin {id}", ex); wrong = Trouble(ex); }
        Busy = null;
        after?.Invoke();
        Said = wrong;
        changed();
    }

    static string Trouble(Exception ex) => ex is UnauthorizedAccessException ? L.T("No permission to change something in {0}", Paths.AppData) : Jobs.Friendly(ex);

    CancellationTokenSource _stop = new();

    public void Show()
    {
        Open = true;
        Said = null;
        if (PluginCatalogue.Allowed) _ = Load(false); else changed();
    }

    /// <summary>The first time: the user has read who is asked and said yes.</summary>
    public void Agree() => _ = Load(false, agree: true);

    public void Refresh() => _ = Load(true);

    public void Close()
    {
        _stop.Cancel();
        _stop = new();
        (Open, Asking, Getting, Words, Said) = (false, false, null, "", null);
        changed();
    }

    async Task Load(bool refresh, bool agree = false)
    {
        if (Asking) return;
        var ct = _stop.Token;
        (Asking, Said) = (true, null);
        List ??= PluginCatalogue.Last;
        changed();
        PluginCatalogue.View? got = null;
        string? wrong = null;
        try { got = await Task.Run(() => { if (agree) PluginCatalogue.Allow(); return PluginCatalogue.Load(refresh, ct); }, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Error("plugin catalogue", ex); wrong = Trouble(ex); }
        catch (OperationCanceledException) { }
        if (ct.IsCancellationRequested) return;
        (Asking, Said) = (false, wrong);
        if (got != null) List = got;
        changed();
    }

    /// <summary>The one click: fetch it, check it, and show the card. It's installed only by the yes on that.</summary>
    public async void Get(PluginCatalogue.Listed p)
    {
        if (Getting != null) return;
        var ct = _stop.Token;
        (Getting, Said) = (p.Id, null);
        changed();
        try
        {
            var staged = await Task.Run(() => PluginCatalogue.Get(p, null, ct), ct);
            if (ct.IsCancellationRequested) { staged.Dispose(); return; }
            Getting = null;
            card(staged);
            return;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception ex) { Log.Error($"plugin {p.Id}", ex); Said = Trouble(ex); }
        Getting = null;
        changed();
    }

    // ---------- the words of a row ----------

    /// <summary>Whose it is, first, because that's what a yes rests on.</summary>
    public static string Maker(PluginCatalogue.Listed p) => p.Ours ? L.T("by the Convertino project") : L.T("by {0}, not by the Convertino project", p.Author);

    public static string Facts(PluginCatalogue.Listed p) =>
        string.Join(" · ", new[] { Paths.HumanSize(p.Size), p.Licence, p.Network != null ? L.T("goes online") : null }.Where(x => x != null));

    /// <summary>Dev, for screenshots: "catalogue" is open, "catalogue=words" has searched, "catalogue:id" shows that one's card.</summary>
    public void Pretend(string what)
    {
        Open = true;
        if (!PluginCatalogue.Allowed) return;
        List = Task.Run(() => PluginCatalogue.Load()).GetAwaiter().GetResult();
        if (what.Split('=') is [_, var words]) Words = words;
        if (what.Split(':') is [_, var id]) card(Task.Run(() => PluginCatalogue.Get(List.Plugins.First(p => p.Id == id))).GetAwaiter().GetResult());
    }
}
