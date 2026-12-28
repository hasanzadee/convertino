using System.Diagnostics;
using System.Runtime.InteropServices;
using Convertino.Services;

namespace Convertino;

/// <summary>What the computer plays, or the microphone, through PulseAudio or PipeWire's stand-in for it: their own recorder, or ffmpeg where only that is installed.</summary>
public sealed class PulseSound : ISoundSource
{
    static readonly string? Tool = Paths.Which("parec") ?? Media.FFmpeg;

    /// <summary>A sound server of this user, and something to listen to it with.</summary>
    public static bool Available => Tool != null && (Environment.GetEnvironmentVariable("PULSE_SERVER") is { Length: > 0 }
        || Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } run && File.Exists(Path.Combine(run, "pulse", "native")));

    readonly bool _mic;
    Process? _p;
    Thread? _thread;
    volatile bool _end;

    public PulseSound(bool microphone)
    {
        _mic = microphone;
        // a server that is there but has no such device says so at once: listen a moment before the recording depends on it
        _p = Open();
        if (_p.WaitForExit(400))
        {
            _p.Dispose();
            _p = null;
            throw new InvalidOperationException(microphone ? L.En("The microphone can't be used: check that one is connected and chosen in the sound settings") : L.En("The sound of the computer can't be recorded: no speakers or headphones are set up"));
        }
        Close();
    }

    Process Open()
    {
        var device = _mic ? "@DEFAULT_SOURCE@" : "@DEFAULT_MONITOR@";
        var psi = new ProcessStartInfo(Tool!) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var a in Path.GetFileName(Tool) == "parec"
            ? (string[])["--device=" + device, "--format=float32le", "--rate=48000", "--channels=2", "--latency-msec=40", "--raw", "--client-name=Convertino"]
            : ["-hide_banner", "-v", "error", "-nostdin", "-f", "pulse", "-name", "Convertino", "-fragment_size", "15360", "-i", device, "-f", "f32le", "-ac", "2", "-ar", "48000", "pipe:1"]) psi.ArgumentList.Add(a);
        var p = Process.Start(psi)!;
        p.ErrorDataReceived += (_, _) => { };
        p.BeginErrorReadLine();
        return p;
    }

    public void Start(SoundLane lane)
    {
        var p = _p = Open();
        _thread = new Thread(() =>
        {
            var buffer = new byte[960 * 8];
            int have = 0;
            try
            {
                while (!_end)
                {
                    int n = p.StandardOutput.BaseStream.Read(buffer, have, buffer.Length - have);
                    if (n <= 0) break;
                    have += n;
                    int whole = have / 8 * 8;
                    lane.Add(MemoryMarshal.Cast<byte, float>(buffer.AsSpan(0, whole)));
                    buffer.AsSpan(whole, have - whole).CopyTo(buffer);
                    have -= whole;
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            if (!_end) Log.Info("recording: sound stopped");
        }) { IsBackground = true, Name = "Convertino recorder sound" };
        _thread.Start();
    }

    void Close()
    {
        if (_p is not { } p) return;
        _p = null;
        try { p.Kill(true); p.WaitForExit(2000); } catch (InvalidOperationException) { }
        _thread?.Join(2000);
        p.Dispose();
    }

    public void Dispose() { _end = true; Close(); }
}
