namespace Convertino.Services;

/// <summary>
/// The recorder's self-test: made-up pictures and a made-up tone through the real clock, encoder and files, so nothing on
/// the screen is ever read. "convertino record-selftest FOLDER [builtin] [gif] [sound] [discard] [hang] [full] [recover] [steps] [tool PROGRAM …] [WxH]", for tools/sound-smoke.sh.
/// Red, then green, then blue; the pause between green and blue shows magenta, which must not be in the video.
/// </summary>
public static class RecordTest
{
    sealed class Picture(int w, int h, Func<uint> colour) : IScreenSource
    {
        uint _last;
        public int Grabs, Changes;
        public bool Grab(byte[] bgra)
        {
            Grabs++;
            uint c = colour();
            if (c == _last) return false;
            Changes++;
            _last = c;
            var px = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(bgra.AsSpan(0, w * h * 4));
            px.Fill(c);
            // a white square in the top left corner: which way is up, and whether rows are straight
            for (int y = 0; y < h / 4; y++) px.Slice(y * w, w / 4).Fill(0xffffffff);
            return true;
        }
        public void Dispose() { }
    }

    /// <summary>440 Hz in packets of 10 ms, as sound cards send it.</summary>
    sealed class Tone : ISoundSource
    {
        volatile bool _end;
        Thread? _thread;
        public void Start(SoundLane lane)
        {
            _thread = new Thread(() =>
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var packet = new float[960];
                for (long n = 0; !_end; n += 480)
                {
                    for (int i = 0; i < 480; i++) packet[i * 2] = packet[i * 2 + 1] = .25f * MathF.Sin((n + i) * 440f * MathF.Tau / 48000);
                    lane.Add(packet);
                    double wait = (n + 480) / 48000.0 - clock.Elapsed.TotalSeconds;
                    if (wait > 0) Thread.Sleep(TimeSpan.FromSeconds(wait));
                }
            }) { IsBackground = true };
            _thread.Start();
        }
        public void Dispose() { _end = true; _thread?.Join(); }
    }

    /// <summary>A session over the made-up picture, for the tests of the bars and the one below.</summary>
    public static RecordSession Session(Spot area, bool sound = true)
    {
        uint n = 0xff204060;
        return new RecordSession(area, o => Recorder.Open(Recorder.Even(area.W), Recorder.Even(area.H), o, () => new Picture(Recorder.Even(area.W), Recorder.Even(area.H), () => n++), _ => new Tone())) { CanSound = sound, CanMic = sound };
    }

    /// <summary>The order of things around a recording: what Esc, Cancel, the shortcut and a pause do at each moment, and where the bar and the frame go.</summary>
    static async Task<int> Steps()
    {
        int failed = 0;
        void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) failed++; }
        int Files() => Directory.EnumerateFiles(Recordings.Folder).Count();

        var s = Session(new Spot(0, 0, 321, 201));
        Check(s.Area is { W: 320, H: 200 } && s.Stage == RecordStage.Ready && !s.Mic && RecordSession.Active == s, "ready, even size, microphone off");
        s.Escape();
        Check(await s.Done == null && RecordSession.Active == null && Files() == 0, "Esc before the start leaves nothing");

        s = Session(new Spot(0, 0, 320, 200));
        s.Toggle();
        await Task.Delay(1200);
        Check(s.Stage == RecordStage.Countdown && s.Count == 2, "the shortcut starts the countdown");
        s.Toggle();
        Check(await s.Done == null && RecordSession.Active == null, "the shortcut in the countdown cancels, as the tray's Stop recording does");

        s = Session(new Spot(0, 0, 320, 200));
        s.Start();
        await Task.Delay(300);
        s.Escape();
        Check(await s.Done == null && RecordSession.Active == null, "Esc during the countdown cancels");
        for (int i = 0; i < 50 && Files() > 0; i++) await Task.Delay(100);
        Check(Files() == 0, "and leaves no file");

        s = Session(new Spot(0, 0, 320, 200));
        Check(!s.Sound && s.Listening == null, "computer sound is off, nothing listens");
        s.Set(sound: true, mic: true);
        Check(s.Hint.Contains("microphone") && s.Hint.Contains("computer plays"), "said before the start: " + s.Hint);
        s.Start();
        while (s.Stage == RecordStage.Countdown) await Task.Delay(50);
        await Task.Delay(700);
        s.Escape();
        Check(s.Stage == RecordStage.Recording, "Esc while it records does nothing");
        Check(s.Listening == L.T("Microphone and computer sound are on"), "and while it records: " + s.Listening);
        s.PauseOrResume();
        var at = s.Elapsed;
        await Task.Delay(500);
        s.Escape();
        Check(s.Stage == RecordStage.Paused && s.Elapsed == at, "a pause stops the clock, Esc still does nothing");
        s.PauseOrResume();
        await Task.Delay(500);
        s.Toggle();
        var file = await s.Done;
        Check(file != null && File.Exists(file) && Files() == 1 && RecordSession.Active == null, $"the shortcut stops it: {Path.GetFileName(file)}");
        File.Delete(file!);

        s = Session(new Spot(0, 0, 320, 200));
        Check(!s.Mic && !s.Sound, "the microphone and the computer's sound are off again");
        s.Set(sound: true);
        Check(s.Listening == L.T("Computer sound is on"), s.Listening!);
        Check(!File.Exists(Paths.Settings) || !File.ReadAllText(Paths.Settings).Contains("\"Sound\": true"), "neither is remembered");
        s.Start();
        while (s.Stage == RecordStage.Countdown) await Task.Delay(50);
        await Task.Delay(300);
        s.Cancel();
        Check(await s.Done == null && Files() == 0, "Cancel throws the recording away");

        // what a system that asks for permission answers
        bool? allowed = null;
        s = new RecordSession(new Spot(0, 0, 320, 200), _ => null!) { CanMic = true, MicAllowed = () => allowed };
        s.Set(mic: true);
        Check(s.Listening == L.T("The microphone waits for your permission"), s.Listening!);
        allowed = false;
        Check(s.Listening == L.T("The microphone isn't allowed, so it isn't recorded") && s.Hint.Contains("isn't allowed"), s.Listening!);
        allowed = true;
        Check(s.Listening == L.T("Microphone is on"), s.Listening!);
        s.Cancel();
        await s.Done;

        var bad = new RecordSession(new Spot(0, 0, 100, 100), _ => throw new InvalidOperationException("no such device"));
        bad.Start();
        var error = "";
        try { await bad.Done; } catch (InvalidOperationException ex) { error = ex.Message; }
        Check(error == "no such device" && RecordSession.Active == null, "what can't be opened ends the countdown with the reason");
        try { _ = new RecordSession(new Spot(5, 5, 20, 300), _ => null!); Check(false, "tiny area"); } catch (InvalidOperationException ex) { Check(RecordSession.Active == null, ex.Message); }

        Spot left = new(0, 0, 1920, 1040), right = new(1920, 0, 2560, 1400);
        Spot[] both = [left, right];
        Check(RecordPlaces.Bar(new(100, 100, 800, 600), both, 500, 60, 10, false) is (250, 710, false), "bar below the area");
        Check(RecordPlaces.Bar(new(100, 500, 800, 520), both, 500, 60, 10, false) is (250, 430, false), "no room below: above");
        Check(RecordPlaces.Bar(new(0, 0, 800, 1040), both, 500, 60, 10, false) is (810, 490, false), "as high as the screen: beside");
        Check(RecordPlaces.Bar(new(0, 0, 1920, 1080), both, 500, 60, 10, false) is (2950, 1320, false), "whole screen: on the other one");
        Check(RecordPlaces.Bar(new(0, 0, 1920, 1080), both, 500, 60, 10, true) is (710, 960, false), "whole screen, kept out of the picture: on it");
        Check(RecordPlaces.Bar(new(0, 0, 1920, 1080), [left], 500, 60, 10, false) is (710, 960, true), "one screen, nothing to hide it: in the picture, and it says so");
        Check(RecordPlaces.Bar(new(-1500, 30, 200, 100), [new(-1920, 0, 1920, 1080), left], 500, 60, 10, false) is (-1650, 140, false), "a screen on the left has negative places");
        var frame = RecordPlaces.Frame(new(0, 100, 500, 300), both, 3, false);
        Check(frame.Count == 3 && frame.All(f => !f.Meets(new(0, 100, 500, 300))), "the frame stays outside the area; no strip where the screen ends");
        Check(RecordPlaces.Frame(new(0, 0, 1920, 1080), [new(0, 0, 1920, 1080)], 3, true).Count == 4, "a whole screen has its frame on its edges when it can be hidden");
        // cards on a small screen: long ones, some of them questions
        static string Bad(Spot[] works, int count, int tall, Func<int, bool> asks)
        {
            var cards = Enumerable.Range(0, count).Select(i => new CardStack.Card(works[i % works.Length], 360, tall + i * 7 % 40, 16, 10, asks(i))).ToList();
            var at = CardStack.Place(cards).Select((p, i) => new Spot(p.X, p.Y, cards[i].W, cards[i].H)).ToList();
            for (int i = 0; i < count; i++)
            {
                if (!cards[i].Work.Holds(at[i])) return $"card {i + 1} of {count} at {at[i]} is off its screen";
                for (int j = 0; j < count; j++)
                    if (i != j && asks(i) && at[i].Meets(at[j])) return $"question {i + 1} of {count} is covered by card {j + 1}";
            }
            return "";
        }
        Spot small = new(0, 0, 1366, 728);
        for (int n = 1; n <= 30; n++)
            foreach (var works in new Spot[][] { [small], [small, new(-1920, 40, 1920, 1000)], [new(0, 0, 1024, 560)] })
                foreach (var asks in new Func<int, bool>[] { _ => false, i => i == n - 1, i => i == 0, i => i % 9 == 4 })
                    if (Bad(works, n, 190, asks) is { Length: > 0 } wrong) { Check(false, wrong); n = 99; }
        Check(true, "up to thirty tall cards stay on small screens, no question is covered");
        var four = CardStack.Place([.. Enumerable.Repeat(new CardStack.Card(small, 360, 200, 16, 10, false), 4)]);
        Check(four is [(990, 512), (990, 302), (990, 92), (620, 512)], "the fourth tall card starts a second column");
        Console.WriteLine(failed == 0 ? "ALL PASS" : $"{failed} FAILED");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>
    /// A recording by another program, as on macOS, with a stand-in for it: "tool PROGRAM ARGUMENTS", where {} is the file.
    /// "hang" stops half-way for the test to kill the app; "limit" gives it two seconds.
    /// </summary>
    static async Task<int> Tool(string[] command, string[] how)
    {
        var r = new CommandRecording(command[0], part => command.Skip(1).Select(a => a == "{}" ? part : a), new RecordOptions(), how.Contains("limit") ? TimeSpan.FromSeconds(2) : null);
        r.Start();
        Console.WriteLine("recording " + r.Pid);
        if (how.Contains("hang")) { await Task.Delay(60_000); return 1; }
        if (how.Contains("limit")) await r.Ended.WaitAsync(TimeSpan.FromSeconds(20));
        else
        {
            await Task.Delay(2000);
            if (r.CanPause) { r.Pause(); await Task.Delay(1000); r.Resume(); await Task.Delay(2000); }
        }
        var file = await r.Save();
        Console.WriteLine($"{Path.GetFileName(file)}{(r.Note != null ? " note=" + r.Note.Replace('\n', '|') : "")}");
        return 0;
    }

    /// <summary>Texts for the snapshots of the card: a short one, what a reading left out, a recording that came back, and a question.</summary>
    public static IEnumerable<(string Title, string Text, string Icon, bool Ask)> Cards()
    {
        var left = new SpeakLeft();
        foreach (var (what, n) in new[] { (LeftOut.Notes, 340), (LeftOut.Marks, 27), (LeftOut.Edges, 210), (LeftOut.Hidden, 12), (LeftOut.Pages, 2), (LeftOut.PartPages, 1), (LeftOut.Images, 14), (LeftOut.Slides, 3), (LeftOut.Objects, 2), (LeftOut.Fields, 9), (LeftOut.Comments, 41), (LeftOut.SpeakerNotes, 120) }) left.Add(what, n);
        left.Unread("he", 58);
        yield return (L.T("Read aloud"), "David · 0:42", "speak", false);
        yield return (L.T("Read aloud"), $"David, Irina · 1:12:42. {left}", "speak", false);
        yield return (L.T("A recording was recovered"), L.T("Convertino was closed before it was saved. It is here: {0}", @"C:\Users\somebody\Videos\Convertino\Screen recording 2026-12-25 17.21.32.mp4"), "record", false);
        yield return (L.T("Download the voice {0}?", "Qamət · " + Languages.Name("az")), L.T("{0} is to be read by it. {1}, once; after that it works offline, on your computer.", "Səyahətnamə.epub", L.T("{0} from {1}", "141 MB", "models.silero.ai, raw.githubusercontent.com")), "speak", true);
    }

    public static async Task<int> Run(string[] args)
    {
        if (args.Length == 0) return 2;
        Recordings.FolderOverride = Path.GetFullPath(args[0]);
        if (args.Contains("steps")) return await Steps();
        if (args.Contains("recover"))
        {
            // as the next start of the app does, with its card
            Recordings.Recover((title, text) => Console.WriteLine($"card: {title} | {text}"));
            return 0;
        }
        if (Array.IndexOf(args, "tool") is var tool and > 0) return await Tool(args[(tool + 1)..], args[..tool]);
        int w = 640, h = 360;
        if (args.FirstOrDefault(a => a.Split('x') is [var x, var y] && int.TryParse(x, out _) && int.TryParse(y, out _)) is { } size) (w, h) = (int.Parse(size.Split('x')[0]), int.Parse(size.Split('x')[1]));
        uint colour = 0xffff0000;
        var picture = new Picture(w, h, () => colour);
        var r = new Recorder(picture, w, h, new RecordOptions(Gif: args.Contains("gif")), args.Contains("sound") ? [new Tone()] : null, args.Contains("builtin"));
        r.Start();
        await Task.Delay(1000);
        colour = 0xff00ff00;
        await Task.Delay(1000);
        if (args.Contains("hang")) { Console.WriteLine("recording"); await Task.Delay(60_000); }
        if (args.Contains("full")) { Console.WriteLine("recording"); await r.Ended.WaitAsync(TimeSpan.FromSeconds(90)); }
        r.Pause();
        await Task.Delay(60);
        colour = 0xffff00ff;
        await Task.Delay(1200);
        colour = 0xff0000ff;
        r.Resume();
        await Task.Delay(1000);
        if (args.Contains("discard")) { await r.Discard(); return Directory.EnumerateFileSystemEntries(Recordings.Folder).Any() ? 1 : 0; }
        r.Stop();
        double seconds = r.Elapsed.TotalSeconds;
        var file = await r.Save();
        Console.WriteLine(FormattableString.Invariant($"{Path.GetFileName(file)} {r.Pictures} {seconds:0.000} grabs={picture.Grabs} changes={picture.Changes}{(r.Note != null ? " note=" + r.Note.Replace('\n', '|') : "")}"));
        return 0;
    }
}
