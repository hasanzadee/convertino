namespace Convertino.Services;

/// <summary>A recording in the making: <see cref="Recorder"/>, or a program of the system that does it all (macOS).</summary>
public interface IRecording
{
    TimeSpan Elapsed { get; }
    bool CanPause { get; }
    string? Note { get; }
    /// <summary>Completes when it ended for any reason.</summary>
    Task Ended { get; }
    void Start();
    void Pause();
    void Resume();
    void Stop();
    Task<string> Save(CancellationToken ct = default);
    Task Discard();
}

/// <summary>What the bar remembers for the next time. Computer sound and the microphone aren't here on purpose: they are off until switched on, every time.</summary>
public sealed class RecordPrefs
{
    public bool Gif { get; set; }
    public bool Pointer { get; set; } = true;
}

public enum RecordStage { Ready, Countdown, Recording, Paused, Saving, Over }

/// <summary>
/// What happens between picking an area and the finished file, for the bars of both UIs: they show it and call these
/// methods, all on their own thread. Nothing records before <see cref="Start"/> and the countdown, and Esc only ends
/// what isn't running yet.
/// </summary>
public sealed class RecordSession
{
    /// <summary>The one on screen; there is never a second.</summary>
    public static RecordSession? Active { get; private set; }
    /// <summary>It was opened, began or ended (the tray menu says "stop" meanwhile).</summary>
    public static event Action? ActiveChanged;

    readonly Func<RecordOptions, IRecording> _open;
    readonly CancellationTokenSource _cancel = new();
    readonly TaskCompletionSource<string?> _done = new();
    IRecording? _recording;

    public Spot Area { get; }
    public RecordStage Stage { get; private set; }
    /// <summary>Seconds until it starts.</summary>
    public int Count { get; private set; }
    public bool Gif { get; private set; }
    public bool Pointer { get; private set; }
    public bool Sound { get; private set; }
    public bool Mic { get; private set; }
    public bool CanSound { get; init; }
    public bool CanMic { get; init; }
    /// <summary>Whether the system lets the microphone be heard: true, false, null while it still asks. Not set: opening it tells.</summary>
    public Func<bool?>? MicAllowed { get; init; }
    bool HasSound => Sound && CanSound && !Gif;
    bool HasMic => Mic && CanMic && !Gif;

    /// <summary>What is being heard at this moment, for the bar while it records; null when nothing is.</summary>
    public string? Listening
    {
        get
        {
            bool? allowed = HasMic ? MicAllowed == null ? true : MicAllowed() : null;
            if (HasMic && allowed == true) return HasSound ? L.T("Microphone and computer sound are on") : L.T("Microphone is on");
            var mic = !HasMic ? null : allowed == false ? L.T("The microphone isn't allowed, so it isn't recorded") : L.T("The microphone waits for your permission");
            var sound = HasSound ? L.T("Computer sound is on") : null;
            return mic == null ? sound : sound == null ? mic : mic + " · " + sound;
        }
    }

    public bool CanPause => _recording?.CanPause == true;
    public TimeSpan Elapsed => _recording?.Elapsed ?? default;
    /// <summary>Why it ended by itself or what else to know about the file; stored text (<see cref="L.Saved"/>).</summary>
    /// <summary>What the user has to know about the file, a line for each thing; <see cref="Said"/> for the screen.</summary>
    public string? Note { get; private set; }
    internal static string? Both(string? a, string? b) => a == null ? b : b == null ? a : a + "\n" + b;
    public static string Said(string note) => string.Join("\n", note.Split('\n').Select(L.Saved));
    /// <summary>The finished file, null when it was cancelled; throws with a message for a card.</summary>
    public Task<string?> Done => _done.Task;
    public event Action? Changed;

    /// <param name="area">No size: the desktop asks which screen or window it is to be, when the recording starts.</param>
    /// <param name="open">Prepares a recording of the area with these options, not on the UI's thread; it starts when told.</param>
    public RecordSession(Spot area, Func<RecordOptions, IRecording> open)
    {
        if (Active != null) throw new InvalidOperationException();
        if (area.W > 0)
        {
            // what the encoder in Windows takes at least
            if (area.W < 64 || area.H < 64) throw new InvalidOperationException(L.En("That area is too small to record"));
            area = area with { W = Recorder.Even(area.W), H = Recorder.Even(area.H) };
        }
        Area = area;
        _open = open;
        var p = Settings.Current.Record;
        (Gif, Pointer) = (p.Gif && Recorder.CanGif, p.Pointer);
        Active = this;
        ActiveChanged?.Invoke();
    }

    public void Set(bool? gif = null, bool? pointer = null, bool? sound = null, bool? mic = null)
    {
        if (Stage != RecordStage.Ready) return;
        (Gif, Pointer, Sound, Mic) = (gif ?? Gif, pointer ?? Pointer, sound ?? Sound, mic ?? Mic);
        var p = Settings.Current.Record;
        (p.Gif, p.Pointer) = (Gif, Pointer);
        Settings.Current.Save();
        Changed?.Invoke();
    }

    /// <summary>What the bar says under its buttons before the start.</summary>
    public string Hint => Gif ? L.T("A GIF has no sound, grows quickly and ends after {0} minutes. For anything longer take MP4.", (int)Recorder.MostGif.TotalMinutes)
        : HasMic && MicAllowed?.Invoke() == false ? L.T("The microphone isn't allowed. Allow Convertino in System Settings → Privacy & Security → Microphone.")
        : HasMic ? HasSound ? L.T("The microphone and what the computer plays will be recorded.") : L.T("The microphone will be recorded.")
        : HasSound ? L.T("What the computer plays will be recorded.")
        : L.T("Saved in {0}. The shortcut stops the recording too.", Path.GetFileName(Path.GetDirectoryName(Recordings.Place)!) + Path.DirectorySeparatorChar + Path.GetFileName(Recordings.Place));

    public async void Start()
    {
        if (Stage != RecordStage.Ready) return;
        Stage = RecordStage.Countdown;
        Task<IRecording>? opening = null;
        try
        {
            var options = new RecordOptions(Gif, Pointer, CanSound && Sound && !Gif, CanMic && Mic && !Gif);
            // meanwhile, so a missing microphone or a full disk is known before anybody begins to talk
            opening = Task.Run(() => _open(options));
            if (Area.W == 0) { Changed?.Invoke(); await Task.WhenAny(opening, Task.Delay(-1, _cancel.Token)); if (opening.IsCompleted) await opening; }
            for (Count = 3; Count > 0; Count--)
            {
                Changed?.Invoke();
                await Task.WhenAny(Task.Delay(1000, _cancel.Token), opening.ContinueWith(t => t.IsFaulted || t.IsCanceled ? Task.CompletedTask : Task.Delay(-1, _cancel.Token)).Unwrap());
                _cancel.Token.ThrowIfCancellationRequested();
                if (opening.IsFaulted || opening.IsCanceled) await opening;
            }
            _recording = await opening;
            _cancel.Token.ThrowIfCancellationRequested();
            _recording.Start();
            Stage = RecordStage.Recording;
            Log.Info($"recording {Area.W}×{Area.H} at {Area.X},{Area.Y}: {options}");
            Changed?.Invoke();
            ActiveChanged?.Invoke();
            await _recording.Ended;
            if (Stage == RecordStage.Over) return; // thrown away
            Stage = RecordStage.Saving;
            Changed?.Invoke();
            var file = await _recording.Save();
            Note = _recording.Note;
            long size = new FileInfo(file).Length;
            Log.Info($"recording saved: {file}, {Paths.HumanSize(size)}{(Note != null ? ", " + Note : "")}");
            if (Note == null && file.EndsWith(".gif") && size > 25L << 20) Note = L.En("This GIF is {0}: an MP4 would be much smaller", Paths.HumanSize(size));
            End(() => _done.TrySetResult(file));
        }
        catch (OperationCanceledException)
        {
            // Esc or Cancel during the countdown: what was being prepared goes away when it is ready
            if (opening != null) _ = opening.ContinueWith(async t => { if (t.IsCompletedSuccessfully) await t.Result.Discard(); });
            End(() => _done.TrySetResult(null));
        }
        catch (Exception ex) { End(() => _done.TrySetException(ex)); }
    }

    void End(Action result)
    {
        Stage = RecordStage.Over;
        if (Active == this) Active = null;
        Changed?.Invoke();
        result();
        ActiveChanged?.Invoke();
    }

    public void PauseOrResume()
    {
        if (!CanPause) return;
        if (Stage == RecordStage.Recording) { _recording!.Pause(); Stage = RecordStage.Paused; }
        else if (Stage == RecordStage.Paused) { _recording!.Resume(); Stage = RecordStage.Recording; }
        else return;
        Changed?.Invoke();
    }

    public void Stop() { if (Stage is RecordStage.Recording or RecordStage.Paused) _recording!.Stop(); else if (Stage == RecordStage.Countdown) Cancel(); }

    /// <summary>The shortcut and the tray: starts what is ready, stops what runs, and in the countdown nothing begins.</summary>
    public void Toggle() { if (Stage == RecordStage.Ready) Start(); else Stop(); }

    /// <summary>Esc from anywhere on the desktop: people press it for a hundred reasons while they record, so then it does nothing.</summary>
    public void Escape() { if (Stage is RecordStage.Ready or RecordStage.Countdown) Cancel(); }

    /// <summary>Nothing is kept.</summary>
    public async void Cancel()
    {
        switch (Stage)
        {
            case RecordStage.Ready: End(() => _done.TrySetResult(null)); break;
            case RecordStage.Countdown: _cancel.Cancel(); break;
            case RecordStage.Recording or RecordStage.Paused:
                End(() => { });
                try { await _recording!.Discard(); } catch (Exception ex) { Log.Error("recording: discard", ex); }
                _done.TrySetResult(null);
                break;
        }
    }

    /// <summary>The app is quitting: what was recorded so far becomes a file first.</summary>
    public static void FinishNow()
    {
        if (Active is not { Stage: RecordStage.Recording or RecordStage.Paused, _recording: { } r } s) return;
        s.Stage = RecordStage.Over;
        try { Task.Run(() => r.Save()).Wait(TimeSpan.FromSeconds(30)); }
        catch (Exception ex) { Log.Error("recording: quit", ex); }
    }
}

/// <summary>A rectangle in physical pixels.</summary>
public readonly record struct Spot(int X, int Y, int W, int H)
{
    public int Right => X + W;
    public int Bottom => Y + H;
    public bool Holds(Spot o) => o.X >= X && o.Y >= Y && o.Right <= Right && o.Bottom <= Bottom;
    public bool Meets(Spot o) => o.X < Right && o.Right > X && o.Y < Bottom && o.Bottom > Y;
    public bool Has(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;
}

/// <summary>Where the bar and the frame go: beside the recorded area, never on it unless the system can keep them out of the picture or there is no other place.</summary>
public static class RecordPlaces
{
    /// <param name="screens">Every monitor, without its taskbar.</param>
    /// <param name="hidden">The system leaves the bar out of the picture wherever it is.</param>
    /// <returns>The top left corner, and whether the bar will be in the recording.</returns>
    public static (int X, int Y, bool InPicture) Bar(Spot area, IReadOnlyList<Spot> screens, int w, int h, int gap, bool hidden)
    {
        var home = screens.OrderByDescending(s => Overlap(s, area)).First();
        int x = Math.Clamp(area.X + (area.W - w) / 2, home.X + gap, Math.Max(home.X + gap, home.Right - w - gap));
        foreach (var y in new[] { area.Bottom + gap, area.Y - gap - h })
            if (home.Holds(new Spot(x, y, w, h))) return (x, y, false);
        int middle = Math.Clamp(area.Y + (area.H - h) / 2, home.Y + gap, Math.Max(home.Y + gap, home.Bottom - h - gap));
        foreach (var side in new[] { area.Right + gap, area.X - gap - w })
            if (home.Holds(new Spot(side, middle, w, h))) return (side, middle, false);
        int low = home.Bottom - h - gap * 2;
        if (hidden) return (x, low, false);
        foreach (var other in screens)
            if (other != home && other.W >= w && other.H >= h && !other.Meets(area)) return (other.X + (other.W - w) / 2, other.Bottom - h - gap * 2, false);
        return (x, low, true);
    }

    static long Overlap(Spot a, Spot b) => Math.Max(0L, Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X)) * Math.Max(0, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y));

    /// <summary>Four strips around the area. An edge of the screen has no outside: there the strip lies on the picture if it stays out of the recording, or is left out.</summary>
    public static List<Spot> Frame(Spot a, IReadOnlyList<Spot> screens, int thick, bool hidden)
    {
        var frame = new List<Spot>();
        void Add(Spot outside, Spot inside)
        {
            if (screens.Any(s => s.Holds(outside))) frame.Add(outside);
            else if (hidden) frame.Add(inside);
        }
        Add(new(a.X, a.Y - thick, a.W, thick), new(a.X, a.Y, a.W, thick));
        Add(new(a.X, a.Bottom, a.W, thick), new(a.X, a.Bottom - thick, a.W, thick));
        Add(new(a.X - thick, a.Y, thick, a.H), new(a.X, a.Y, thick, a.H));
        Add(new(a.Right, a.Y, thick, a.H), new(a.Right - thick, a.Y, thick, a.H));
        return frame;
    }
}
