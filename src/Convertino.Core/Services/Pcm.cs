using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Convertino.Services;

/// <summary>Sound as a stream of samples in and out of ffmpeg, so an hour of it never has to sit in memory.</summary>
static class Pcm
{
    static Process Start(IEnumerable<string> args, bool write, StringBuilder err, CancellationToken ct, out CancellationTokenRegistration reg)
    {
        var psi = new ProcessStartInfo(Media.Exe)
        {
            RedirectStandardInput = write, RedirectStandardOutput = !write, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "-hide_banner", "-v", "error", "-nostdin", "-y" }.Concat(args)) psi.ArgumentList.Add(a);
        var p = new Process { StartInfo = psi };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (err) if (err.Length < 4000) err.Append(e.Data).Append(' '); };
        p.Start();
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        p.BeginErrorReadLine();
        reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        return p;
    }

    /// <summary>Waits until it is really gone: until then Windows won't let go of the half-made file.</summary>
    static void End(Process p)
    {
        try { if (!p.HasExited) p.Kill(true); } catch { }
        try { p.WaitForExit(3000); } catch { }
        p.Dispose();
    }

    static IOException Failed(StringBuilder err) { lock (err) return new(L.En("ffmpeg failed: {0}", err.ToString().Trim())); }

    /// <summary>The first sound track as interleaved floats.</summary>
    public sealed class Reader : IDisposable
    {
        readonly Process _p;
        readonly StringBuilder _err = new();
        readonly CancellationTokenRegistration _reg;
        readonly CancellationToken _ct;

        public Reader(string src, int rate, int channels, CancellationToken ct)
        {
            _ct = ct;
            // a track that starts late or has holes gets silence there, so it stays in step with the picture
            _p = Start(["-i", src, "-map", "0:a:0", "-af", "aresample=async=1:first_pts=0", "-ac", channels.ToString(), "-ar", rate.ToString(), "-f", "f32le", "pipe:1"], false, _err, ct, out _reg);
        }

        /// <summary>Fills the buffer; less only at the end.</summary>
        public int Read(Span<float> buffer)
        {
            var bytes = MemoryMarshal.AsBytes(buffer);
            int got = _p.StandardOutput.BaseStream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            _ct.ThrowIfCancellationRequested();
            if (got < bytes.Length)
            {
                _p.WaitForExit();
                _ct.ThrowIfCancellationRequested();
                if (_p.ExitCode != 0) throw Failed(_err);
            }
            return got / 4;
        }

        public void Dispose() { _reg.Dispose(); End(_p); }
    }

    /// <summary>Interleaved floats into a file. The arguments given come after the "-i pipe:0" input.</summary>
    public sealed class Writer : IDisposable
    {
        readonly Process _p;
        readonly StringBuilder _err = new();
        readonly CancellationTokenRegistration _reg;
        readonly CancellationToken _ct;

        public Writer(int rate, int channels, IEnumerable<string> args, CancellationToken ct)
        {
            _ct = ct;
            _p = Start(["-f", "f32le", "-ar", rate.ToString(), "-ac", channels.ToString(), "-i", "pipe:0", .. args], true, _err, ct, out _reg);
        }

        public void Write(ReadOnlySpan<float> samples)
        {
            _ct.ThrowIfCancellationRequested();
            try { _p.StandardInput.BaseStream.Write(MemoryMarshal.AsBytes(samples)); }
            catch (IOException) { _p.WaitForExit(3000); _ct.ThrowIfCancellationRequested(); throw Failed(_err); }
        }

        public void Finish()
        {
            try { _p.StandardInput.Close(); } catch (IOException) { }
            _p.WaitForExit();
            _ct.ThrowIfCancellationRequested();
            if (_p.ExitCode != 0) throw Failed(_err);
        }

        public void Dispose() { _reg.Dispose(); End(_p); }
    }

    /// <summary>
    /// Where a cleaned sound track goes: an audio file keeps its format, a video keeps its picture untouched.
    /// The arguments take the new sound as input 0 and add the original as input 1.
    /// </summary>
    public static (string Dst, List<string> Args) Back(string src, string suffix)
    {
        var ext = Kinds.Ext(src);
        if (Kinds.Of(src) != Kind.Video)
        {
            // a format we have no encoder for becomes FLAC
            if (Media.AudioCodecFor(ext).Length == 0) ext = "flac";
            var a = Paths.Beside(src, ext, suffix);
            return (a, ["-i", src, "-map", "0:a:0", "-map_metadata", "1", .. Media.AudioCodecFor(ext).Split(' '), a]);
        }
        if (ext is not ("mp4" or "mov" or "m4v" or "mkv" or "webm")) ext = "mkv";
        var v = Paths.Beside(src, ext, suffix);
        string[] codec = ext == "webm" ? ["-c:a:0", "libopus", "-b:a:0", "160k"] : ["-c:a:0", "aac", "-b:a:0", "192k"];
        // other languages and subtitles come along as they are; another container may not take the subtitles
        string[] subs = ext == Kinds.Ext(src) ? ["-map", "1:s?", "-c:s", "copy"] : [];
        return (v, ["-i", src, "-map", "1:v:0", "-map", "0:a:0", "-map", "1:a", "-map", "-1:a:0", .. subs, "-map_metadata", "1", "-c:v", "copy", "-c:a", "copy", .. codec, .. Cuts.FastStart(v), v]);
    }
}
