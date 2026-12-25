namespace Convertino.Services;

/// <summary>
/// The recorder's self-test: made-up pictures and a made-up tone through the real clock, encoder and files, so nothing on
/// the screen is ever read. "convertino record-selftest FOLDER [builtin] [gif] [sound] [discard] [hang] [WxH]", for tools/sound-smoke.sh.
/// Red, then green, then blue; the pause between green and blue shows magenta, which must not be in the video.
/// </summary>
static class RecordTest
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

    public static async Task<int> Run(string[] args)
    {
        if (args.Length == 0) return 2;
        Recordings.FolderOverride = Path.GetFullPath(args[0]);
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
        Console.WriteLine(FormattableString.Invariant($"{Path.GetFileName(file)} {r.Pictures} {seconds:0.000} grabs={picture.Grabs} changes={picture.Changes}{(r.Note != null ? " note=" + r.Note : "")}"));
        return 0;
    }
}
