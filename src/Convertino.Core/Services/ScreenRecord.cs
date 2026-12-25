using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Convertino.Services;

/// <summary>The part of the screen being recorded, as each system reads it (or a made-up picture in the self-test).</summary>
public interface IScreenSource : IDisposable
{
    /// <summary>Puts what is on the screen now into the buffer (top-down BGRA, no gaps between rows); false: nothing changed since the last time.</summary>
    bool Grab(byte[] bgra);
    /// <summary>No more pictures will come (the shared window was closed), so the recording is finished.</summary>
    bool Ended => false;
}

/// <summary>A sound being recorded along: what the computer plays, or the microphone.</summary>
public interface ISoundSource : IDisposable { void Start(SoundLane lane); }

/// <summary>Where pictures (NV12, one per frame time) and sound (48 kHz stereo) become a video file.</summary>
public interface IVideoWriter : IDisposable
{
    void Picture(byte[] nv12);
    void Sound(ReadOnlySpan<short> stereo);
    /// <summary>Closes the file; the finished video is at the path given when it was made.</summary>
    void Finish();
}

/// <summary>What the user set in the bar before pressing Start.</summary>
public sealed record RecordOptions(bool Gif = false, bool Pointer = true, bool Sound = false, bool Mic = false);

/// <summary>
/// One recording, from the first picture to the finished file. A thread takes a picture for every frame time and
/// writes it: on a slow moment the last one is written again, so the video never runs fast or slow. A pause stops the
/// clock, and nothing is kept in memory but the picture at hand and a few seconds of sound.
/// </summary>
public sealed class Recorder : IRecording
{
    public const int Fps = 30, SoundRate = 48000;
    public static readonly TimeSpan MostVideo = TimeSpan.FromHours(3), MostGif = TimeSpan.FromMinutes(2);
    const long NeedToStart = 500L << 20, StopBelow = 200L << 20;
    /// <summary>What H.264 players and the encoder in Windows are sure to take.</summary>
    const int MostWidth = 4096, MostHeight = 2304;

    /// <summary>The encoder that comes with the system (Media Foundation), where the platform has one: path, width, height, with sound.</summary>
    public static Func<string, int, int, bool, IVideoWriter>? BuiltIn { get; set; }
    /// <summary>Whether a recording can become a file at all here, and a GIF.</summary>
    public static bool CanRecord => BuiltIn != null || Media.Available;
    public static bool CanGif => Media.Available;

    readonly IScreenSource _screen;
    readonly List<(ISoundSource Source, SoundLane Lane)> _sounds = [];
    readonly RecordOptions _options;
    readonly Stopwatch _clock = new();
    readonly ManualResetEventSlim _go = new(false);
    readonly int _w, _h, _shrink, _vw, _vh;
    readonly string _path, _part;
    readonly IVideoWriter _writer;
    readonly Thread _thread;
    readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    volatile bool _stop, _discard;
    Exception? _error;

    /// <summary>Why it stopped by itself, for the card at the end; null when the user stopped it.</summary>
    public string? Note { get; private set; }
    public bool Paused { get; private set; }
    public bool CanPause => true;
    /// <summary>What the computer slept through (or a stuck disk) isn't part of the recording.</summary>
    TimeSpan _lost;
    public TimeSpan Elapsed => _clock.Elapsed - _lost;
    public long Pictures { get; private set; }
    /// <summary>Completes when the recording ended for any reason; then <see cref="Save"/>.</summary>
    public Task Ended => _stopped.Task;

    /// <param name="width">Both even (see <see cref="Even"/>); what the source fills.</param>
    /// <param name="builtIn">Use the system's encoder even if ffmpeg is there (the self-test).</param>
    public Recorder(IScreenSource screen, int width, int height, RecordOptions options, IReadOnlyList<ISoundSource>? sounds = null, bool builtIn = false)
    {
        if (width < 2 || height < 2 || (width | height) % 2 != 0) throw new ArgumentException("size");
        (_screen, _w, _h, _options) = (screen, width, height, options);
        for (_shrink = 1; width / _shrink > MostWidth || height / _shrink > MostHeight;) _shrink++;
        (_vw, _vh) = (width / _shrink & ~1, height / _shrink & ~1);
        Recordings.Sweep();
        if (Recordings.Free(Recordings.Folder) < NeedToStart) throw new IOException(L.En("There isn't enough free space on the disk to record"));
        _path = Captures.NewPath("Screen recording", "mp4", Recordings.Folder);
        _part = Path.ChangeExtension(_path, Recordings.PartExt);
        foreach (var s in sounds ?? []) _sounds.Add((s, new SoundLane(() => Elapsed.TotalSeconds, () => !_clock.IsRunning)));
        _writer = builtIn || !Media.Available
            ? (BuiltIn ?? throw new InvalidOperationException(L.En("Recording the screen needs ffmpeg")))(_part, _vw, _vh, _sounds.Count > 0)
            : new FfmpegWriter(_part, _vw, _vh, _sounds.Count > 0);
        _thread = new Thread(Work) { IsBackground = true, Name = "Convertino recorder", Priority = ThreadPriority.AboveNormal };
    }

    /// <summary>Opens what is to be recorded; if one thing can't be, none stays open.</summary>
    public static Recorder Open(int width, int height, RecordOptions options, Func<IScreenSource> screen, Func<bool, ISoundSource> sound)
    {
        var opened = new List<IDisposable>();
        try
        {
            var sounds = new List<ISoundSource>();
            foreach (var mic in new[] { false, true })
                if (mic ? options.Mic : options.Sound) { sounds.Add(sound(mic)); opened.Add(sounds[^1]); }
            var picture = screen();
            opened.Add(picture);
            return new Recorder(picture, width, height, options, sounds);
        }
        catch { foreach (var o in opened) o.Dispose(); throw; }
    }

    /// <summary>H.264 stores colour for every second pixel, so an odd edge loses its last row.</summary>
    public static int Even(int size) => Math.Max(2, size & ~1);

    public void Start()
    {
        foreach (var (source, lane) in _sounds) source.Start(lane);
        _clock.Start();
        _go.Set();
        _thread.Start();
    }

    public void Pause()
    {
        if (Paused || _stop) return;
        Paused = true;
        _go.Reset();
        _clock.Stop();
    }

    public void Resume()
    {
        if (!Paused || _stop) return;
        Paused = false;
        _clock.Start();
        _go.Set();
    }

    public void Stop()
    {
        _clock.Stop();
        _stop = true;
        _go.Set();
        // never started: there is no thread to clean up behind it
        if (_thread.ThreadState.HasFlag(System.Threading.ThreadState.Unstarted)) Close();
    }

    void Close()
    {
        foreach (var (source, _) in _sounds) try { source.Dispose(); } catch (Exception ex) { Log.Error("recording: sound", ex); }
        try { _screen.Dispose(); } catch (Exception ex) { Log.Error("recording: screen", ex); }
        _stopped.TrySetResult();
    }

    void Work()
    {
        try
        {
            var bgra = new byte[_w * _h * 4];
            var nv12 = new byte[_vw * _vh * 3 / 2];
            var most = _options.Gif ? MostGif : MostVideo;
            long sound = 0;
            double checkedAt = 0, before = 0;
            bool any = false;
            while (true)
            {
                _go.Wait();
                bool last = _stop;
                double now = Elapsed.TotalSeconds;
                if (now - before > 5) { _lost += TimeSpan.FromSeconds(now - before); now = before; }
                before = now;
                // the picture at n / Fps is on screen until the next one is due, so the end rounds up
                long due = last ? Math.Max(1, (long)Math.Round(now * Fps)) : (long)(now * Fps) + 1;
                if (_discard) break;
                if (Pictures < due)
                {
                    if (_screen.Grab(bgra) || !any) { Nv12.From(bgra, _w, _h, _shrink, nv12, _vw, _vh); any = true; }
                    for (; Pictures < due && !_discard; Pictures++) _writer.Picture(nv12);
                }
                if (_sounds.Count > 0)
                {
                    // a moment behind: sound arrives in packets, later than it was heard
                    long until = last ? Pictures * SoundRate / Fps : (long)((now - .25) * SoundRate);
                    sound = Mix(sound, until);
                }
                if (last) break;
                if (now >= most.TotalSeconds) { Note = _options.Gif ? L.En("A GIF ends after {0} minutes", (int)most.TotalMinutes) : L.En("A recording ends after {0} hours", (int)most.TotalHours); Stop(); continue; }
                if (_screen.Ended) { Note = L.En("The desktop stopped sharing, so the recording ended"); Stop(); continue; }
                if (now - checkedAt > 2)
                {
                    checkedAt = now;
                    if (Recordings.Free(Recordings.Folder) < StopBelow) { Note = L.En("The disk is almost full, so the recording stopped"); Stop(); continue; }
                }
                double wait = Pictures / (double)Fps - Elapsed.TotalSeconds;
                if (wait > .001) Thread.Sleep(TimeSpan.FromSeconds(Math.Min(wait, .1)));
            }
        }
        catch (Exception ex)
        {
            _error = ex;
            Log.Error("recording", ex);
        }
        finally
        {
            Stop();
            Close();
        }
    }

    readonly float[] _mix = new float[4096 * 2];
    readonly short[] _pcm = new short[4096 * 2];

    long Mix(long from, long until)
    {
        while (from < until)
        {
            int n = (int)Math.Min(4096, until - from);
            Array.Clear(_mix, 0, n * 2);
            foreach (var (_, lane) in _sounds) lane.Take(from, _mix.AsSpan(0, n * 2));
            for (int i = 0; i < n * 2; i++) _pcm[i] = (short)Math.Clamp(_mix[i] * 32767f, -32768f, 32767f);
            _writer.Sound(_pcm.AsSpan(0, n * 2));
            from += n;
        }
        return from;
    }

    /// <summary>Stops if it still runs and gives the finished file; an error leaves what was recorded before it, when there is something.</summary>
    public async Task<string> Save(CancellationToken ct = default)
    {
        Stop();
        await Ended;
        return await Task.Run(async () =>
        {
            try { _writer.Finish(); }
            catch (Exception ex)
            {
                _error ??= ex;
                Log.Error("recording: finish", ex);
            }
            finally { _writer.Dispose(); }
            if (!Recordings.Whole(_part))
            {
                Recordings.Remove(_part);
                throw _error ?? new IOException(L.En("Nothing was recorded"));
            }
            if (_error != null) Note = L.En("The recording stopped early: {0}", _error.Message);
            if (!_options.Gif) { await Recordings.Complete(_part, _path, ct); return _path; }
            var gif = Paths.Unique(Recordings.Folder, Path.GetFileNameWithoutExtension(_path), "gif");
            try { await Recordings.ToGif(_part, gif, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // the video is there, so nothing is lost
                Log.Error("recording: gif", ex);
                Note = L.En("It couldn't become a GIF, so it is a video");
                await Recordings.Complete(_part, _path, ct);
                return _path;
            }
            Recordings.Remove(_part);
            return gif;
        }, CancellationToken.None);
    }

    /// <summary>Throws the recording away.</summary>
    public async Task Discard()
    {
        _discard = true;
        Stop();
        await Ended;
        await Task.Run(() => { _writer.Dispose(); Recordings.Remove(_part); });
    }
}

/// <summary>
/// The last seconds of one sound, on the clock of the recording. Packets come late and in lumps, and a computer that is
/// silent sends none at all: each goes behind the one before it, unless that is far from when it was heard.
/// </summary>
public sealed class SoundLane(Func<double> now, Func<bool> paused)
{
    const int Seconds = 4, Far = Recorder.SoundRate / 8;
    readonly float[] _ring = new float[Recorder.SoundRate * Seconds * 2];
    long _end;

    /// <summary>48 kHz stereo that was heard just now.</summary>
    public void Add(ReadOnlySpan<float> stereo)
    {
        if (paused()) return;
        int n = stereo.Length / 2;
        if (n > Recorder.SoundRate) { stereo = stereo[^(Recorder.SoundRate * 2)..]; n = Recorder.SoundRate; }
        lock (_ring)
        {
            long at = Math.Max(0, (long)(now() * Recorder.SoundRate) - n);
            if (_end - at > Far) return; // a sound card running fast: leave one packet out
            if (at - _end > Far)
            {
                for (long i = Math.Max(_end, at - _ring.Length / 2); i < at; i++) { int o = (int)(i % (_ring.Length / 2)) * 2; _ring[o] = _ring[o + 1] = 0; }
                _end = at;
            }
            for (int i = 0; i < n; i++, _end++)
            {
                int o = (int)(_end % (_ring.Length / 2)) * 2;
                (_ring[o], _ring[o + 1]) = (stereo[i * 2], stereo[i * 2 + 1]);
            }
        }
    }

    /// <summary>Adds the sound from this moment on to a mix; what hasn't come is silence.</summary>
    public void Take(long from, Span<float> mix)
    {
        lock (_ring)
            for (int i = 0; i < mix.Length / 2; i++)
            {
                long at = from + i;
                if (at >= _end) return;
                if (at < _end - _ring.Length / 2) continue;
                int o = (int)(at % (_ring.Length / 2)) * 2;
                mix[i * 2] += _ring[o];
                mix[i * 2 + 1] += _ring[o + 1];
            }
    }
}

/// <summary>Screen pixels as encoders want them: BT.709, video range, colour at half size.</summary>
public static class Nv12
{
    /// <param name="shrink">Takes every n-by-n block as one pixel, for screens larger than a video may be.</param>
    public static void From(byte[] bgra, int w, int h, int shrink, byte[] nv12, int vw, int vh)
    {
        if (shrink > 1) { bgra = Shrink(bgra, w, shrink, vw, vh); w = vw; }
        Parallel.For(0, vh / 2, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8) }, pair =>
        {
            int row = pair * 2;
            var a = MemoryMarshal.Cast<byte, uint>(bgra.AsSpan(row * w * 4, w * 4));
            var b = MemoryMarshal.Cast<byte, uint>(bgra.AsSpan((row + 1) * w * 4, w * 4));
            var ya = nv12.AsSpan(row * vw, vw);
            var yb = nv12.AsSpan((row + 1) * vw, vw);
            var uv = nv12.AsSpan(vw * vh + pair * vw, vw);
            for (int x = 0; x + 1 < ya.Length && x + 1 < a.Length && x + 1 < b.Length && x + 1 < yb.Length && x + 1 < uv.Length; x += 2)
            {
                uint p = a[x], q = a[x + 1], r = b[x], s = b[x + 1];
                ya[x] = Luma(p); ya[x + 1] = Luma(q); yb[x] = Luma(r); yb[x + 1] = Luma(s);
                int bl = (int)((p & 255) + (q & 255) + (r & 255) + (s & 255));
                int gr = (int)((p >> 8 & 255) + (q >> 8 & 255) + (r >> 8 & 255) + (s >> 8 & 255));
                int re = (int)((p >> 16 & 255) + (q >> 16 & 255) + (r >> 16 & 255) + (s >> 16 & 255));
                uv[x] = (byte)((-6596 * re - 22189 * gr + 28785 * bl + (128 << 18) + (1 << 17)) >> 18);
                uv[x + 1] = (byte)((28785 * re - 26146 * gr - 2639 * bl + (128 << 18) + (1 << 17)) >> 18);
            }
        });
    }

    static byte Luma(uint p) => (byte)((4064 * (p & 255) + 40254 * (p >> 8 & 255) + 11966 * (p >> 16 & 255) + (16 << 16) + (1 << 15)) >> 16);

    static byte[] Shrink(byte[] src, int w, int by, int vw, int vh)
    {
        var dst = new byte[vw * vh * 4];
        Parallel.For(0, vh, y =>
        {
            for (int x = 0; x < vw; x++)
                for (int c = 0; c < 3; c++)
                {
                    int sum = 0;
                    for (int j = 0; j < by; j++)
                        for (int i = 0; i < by; i++) sum += src[((y * by + j) * w + x * by + i) * 4 + c];
                    dst[(y * vw + x) * 4 + c] = (byte)(sum / (by * by));
                }
        });
        return dst;
    }
}

/// <summary>
/// ffmpeg reading raw pictures from a pipe. The file is written in fragments, so it plays up to where a crash cut it;
/// sound goes to a WAV next to it and is added at the end, when the video is copied into an ordinary MP4.
/// </summary>
sealed class FfmpegWriter : IVideoWriter
{
    readonly Process _p;
    readonly StringBuilder _err = new();
    readonly FileStream? _wav;
    long _samples;
    static string? _codec;

    public FfmpegWriter(string part, int w, int h, bool sound)
    {
        var psi = new ProcessStartInfo(Media.Exe) { RedirectStandardInput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardErrorEncoding = Encoding.UTF8 };
        string[] colour = ["-color_range", "tv", "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709"];
        string[] codec = Codec() switch
        {
            // quick enough for a whole screen while people work, and sharp on text
            "libx264" => ["libx264", "-preset", "superfast", "-crf", "20", "-tune", "zerolatency", "-pix_fmt", "yuv420p"],
            var other => [other, "-b:v", Math.Clamp(w * (long)h * 5, 2_000_000, 24_000_000).ToString(), "-pix_fmt", "yuv420p"],
        };
        foreach (var a in (string[])["-hide_banner", "-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "nv12", "-video_size", $"{w}x{h}", "-framerate", Recorder.Fps.ToString(), .. colour,
            "-i", "pipe:0", "-c:v", .. codec, "-g", (Recorder.Fps * 5).ToString(), .. colour, "-movflags", "+frag_keyframe+empty_moov+default_base_moof", "-f", "mp4", part]) psi.ArgumentList.Add(a);
        _p = Process.Start(psi) ?? throw new IOException("ffmpeg");
        _p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (_err) if (_err.Length < 2000) _err.Append(e.Data).Append(' '); };
        _p.BeginErrorReadLine();
        if (sound) { _wav = new FileStream(Recordings.SoundOf(part), FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16); Header(); }
    }

    /// <summary>x264 where ffmpeg has it (some Linux builds don't).</summary>
    static string Codec()
    {
        if (_codec != null) return _codec;
        var psi = new ProcessStartInfo(Media.Exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-hide_banner", "-v", "error", "-encoders" }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new IOException("ffmpeg");
        p.ErrorDataReceived += (_, _) => { };
        p.BeginErrorReadLine();
        var all = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return _codec = new[] { "libx264", "libopenh264" }.FirstOrDefault(c => all.Contains(" " + c + " ")) ?? throw new InvalidOperationException(L.En("This ffmpeg can't write H.264 video"));
    }

    void Header()
    {
        long bytes = Math.Min(_samples * 4, uint.MaxValue - 36);
        using var m = new MemoryStream();
        using var w = new BinaryWriter(m);
        w.Write("RIFF"u8); w.Write((uint)(36 + bytes)); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2);
        w.Write(Recorder.SoundRate); w.Write(Recorder.SoundRate * 4); w.Write((short)4); w.Write((short)16); w.Write("data"u8); w.Write((uint)bytes);
        w.Flush();
        _wav!.Position = 0;
        _wav.Write(m.GetBuffer(), 0, (int)m.Length);
        _wav.Position = 44 + _samples * 4;
    }

    IOException Failed() { lock (_err) return new(L.En("ffmpeg failed: {0}", _err.ToString().Trim())); }

    public void Picture(byte[] nv12)
    {
        try { _p.StandardInput.BaseStream.Write(nv12); }
        catch (IOException) { _p.WaitForExit(3000); throw Failed(); }
    }

    public void Sound(ReadOnlySpan<short> stereo) { _wav?.Write(MemoryMarshal.AsBytes(stereo)); _samples += stereo.Length / 2; }

    public void Finish()
    {
        if (_wav != null) { Header(); _wav.Dispose(); }
        try { _p.StandardInput.Close(); } catch (IOException) { }
        // a last picture on a busy disk; it can't be more than a few seconds of work
        if (!_p.WaitForExit(60_000)) throw new IOException(L.En("ffmpeg failed: {0}", "timeout"));
        if (_p.ExitCode != 0) throw Failed();
    }

    public void Dispose()
    {
        _wav?.Dispose();
        try { if (!_p.HasExited) { _p.Kill(true); _p.WaitForExit(3000); } } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        _p.Dispose();
    }
}

/// <summary>Videos/Convertino, where recordings go, and what an interrupted one left there.</summary>
public static class Recordings
{
    internal const string PartExt = ".part.mp4";

    /// <summary>Self-tests point this at their own folder (or CONVERTINO_VIDEOS).</summary>
    public static string? FolderOverride { get; set; } = Environment.GetEnvironmentVariable("CONVERTINO_VIDEOS") is { Length: > 0 } dir ? dir : null;

    public static string Folder { get { var dir = Place; Directory.CreateDirectory(dir); return dir; } }

    /// <summary>The same without making it.</summary>
    internal static string Place
    {
        get
        {
            var dir = FolderOverride;
            if (string.IsNullOrEmpty(dir))
            {
                var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos, Environment.SpecialFolderOption.DoNotVerify);
                if (string.IsNullOrEmpty(videos)) videos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), OperatingSystem.IsMacOS() ? "Movies" : "Videos");
                dir = Path.Combine(videos, "Convertino");
            }
            return dir;
        }
    }

    internal static string SoundOf(string part) => part[..^PartExt.Length] + ".part.wav";

    /// <summary>Free bytes for this user; a drive that won't say counts as roomy.</summary>
    internal static long Free(string dir)
    {
        try
        {
            // the mounted folder the path is in, not just "/"
            var full = Path.GetFullPath(dir);
            var drive = OperatingSystem.IsWindows() ? new DriveInfo(Path.GetPathRoot(full)!)
                : DriveInfo.GetDrives().Where(d => full.StartsWith(d.Name, StringComparison.Ordinal)).MaxBy(d => d.Name.Length);
            return drive is { IsReady: true, TotalSize: > 0 } ? drive.AvailableFreeSpace : long.MaxValue;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return long.MaxValue; }
    }

    internal static void Remove(string part) { Media.TryDelete(part); Media.TryDelete(SoundOf(part)); }

    /// <summary>
    /// What a crash or a power cut left: a video that plays is kept under its own name, the rest goes. A file touched in
    /// the last minute may belong to a recording still running. Not for the thread of the windows: it may run ffmpeg.
    /// </summary>
    public static void Sweep()
    {
        try
        {
            var dir = new DirectoryInfo(Folder);
            foreach (var f in dir.EnumerateFiles("*" + PartExt))
            {
                if (f.LastWriteTimeUtc > DateTime.UtcNow.AddMinutes(-1)) continue;
                if (Whole(f.FullName)) { Task.Run(() => Complete(f.FullName, Paths.Unique(dir.FullName, f.Name[..^PartExt.Length], "mp4"), default)).GetAwaiter().GetResult(); Log.Info($"recording: kept the unfinished {f.Name}"); }
                else Remove(f.FullName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("sweep recordings", ex); }
    }

    /// <summary>At the start of the app: <see cref="Sweep"/>, without making the folder for people who never record.</summary>
    public static void Recover() { if (Directory.Exists(Place)) Sweep(); }

    /// <summary>An MP4 with its table of contents and some pictures: without the first, nothing can play it.</summary>
    internal static bool Whole(string mp4)
    {
        try
        {
            using var f = new FileStream(mp4, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            bool moov = false, data = false;
            var head = new byte[16];
            while (f.Position + 8 <= f.Length)
            {
                long at = f.Position;
                f.ReadExactly(head, 0, 8);
                long size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(head);
                var type = Encoding.ASCII.GetString(head, 4, 4);
                if (size == 1) { if (f.Position + 8 > f.Length) break; f.ReadExactly(head, 8, 8); size = System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(head.AsSpan(8)); }
                moov |= type == "moov" && at + size <= f.Length;
                data |= type == "mdat" && size > 16;
                if (size == 0) size = f.Length - at;
                if (size < 8) break;
                f.Position = at + size;
            }
            return moov && data;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The recorded file as an ordinary MP4 with its sound, nothing encoded again; without ffmpeg it is one already.</summary>
    internal static async Task Complete(string part, string path, CancellationToken ct)
    {
        var wav = SoundOf(part);
        bool sound = File.Exists(wav) && new FileInfo(wav).Length > 44;
        if (Media.Available)
            try
            {
                string[] with = sound ? ["-ignore_length", "1", "-i", wav, "-map", "0:v:0", "-map", "1:a:0", "-c:a", "aac", "-b:a", "160k"] : ["-map", "0"];
                await Media.Run(["-i", part, .. with, "-c:v", "copy", "-movflags", "+faststart", path], 0, null, ct);
                Remove(part);
                return;
            }
            catch (Exception ex) when (ex is IOException) { Log.Error("recording: finish", ex); Media.TryDelete(path); }
        File.Move(part, path);
        Media.TryDelete(wav);
    }

    /// <summary>Two passes, the colours first: one pass would hold every picture in memory until the end.</summary>
    internal static async Task ToGif(string video, string gif, CancellationToken ct)
    {
        var palette = Path.Combine(Paths.Temp, $"palette-{Guid.NewGuid():N}.png");
        const string size = "fps=15,scale='min(1280,iw)':-2:flags=lanczos";
        try
        {
            await Media.Run(["-i", video, "-vf", size + ",palettegen=stats_mode=full", palette], 0, null, ct);
            await Media.Run(["-i", video, "-i", palette, "-lavfi", size + "[v];[v][1:v]paletteuse=dither=bayer:bayer_scale=5:diff_mode=rectangle", "-loop", "0", gif], 0, null, ct);
        }
        catch { Media.TryDelete(gif); throw; }
        finally { Media.TryDelete(palette); }
    }
}
