using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;

namespace Convertino.Services;

/// <summary>
/// A song into voice and music with Spleeter's 2-stem model (Deezer, MIT): two networks each estimate one part's
/// spectrogram, and their ratio is the mask. The music is the song minus the voice, so the two add up to the original
/// exactly. Works through the song in 12-second windows; memory doesn't grow with its length.
/// </summary>
public static class Vocals
{
    const int Rate = 44100, Size = 4096, Hop = 1024, Bins = Size / 2 + 1, NetBins = 1024, NetFrames = 512, Edge = 64, Step = NetFrames - 2 * Edge;

    public static async Task Run(Job job)
    {
        var sw = Stopwatch.StartNew();
        var m = Models.Get("vocals");
        using var voice = Voice.Open(m.Path);
        using var music = Voice.Open(m.PathOf(m.More[0].File));
        int n = job.Inputs.Count;
        for (int i = 0; i < n; i++)
        {
            int k = i;
            var src = job.Inputs[i];
            Voice.NeedsSound(src);
            // a WAV stays WAV, everything else is kept without loss as FLAC
            var ext = Kinds.Ext(src) == "wav" ? "wav" : "flac";
            var a = Paths.Beside(src, ext, "(vocals)");
            var b = Paths.Beside(src, ext, "(music)");
            double seconds = Media.Duration(src);
            try { await Task.Run(() => Split(voice, music, src, a, b, seconds, f => job.Report(k, n, f), job.Token), job.Token); }
            catch (OnnxRuntimeException) when (job.Token.IsCancellationRequested) { Clear(); throw new OperationCanceledException(job.Token); }
            catch { Clear(); throw; }
            job.Outputs.Add(a);
            job.Outputs.Add(b);
            void Clear() { Media.TryDelete(a); Media.TryDelete(b); }
        }
        job.Summary = L.T("Vocals and music") + " · " + L.T("{0:0.0} s", sw.Elapsed.TotalSeconds);
    }

    static readonly float[] Window = [.. Enumerable.Range(0, Size).Select(i => (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / Size)))];

    sealed class Frame
    {
        // left and right go through one complex FFT: x = left + i·right
        public readonly float[] Re = new float[Size], Im = new float[Size];
        /// <summary>Left, then right: magnitudes of the bins the networks look at.</summary>
        public readonly float[] Mag = new float[2 * NetBins];
    }

    static void Split(InferenceSession voice, InferenceSession music, string src, string dstVoice, string dstMusic, double seconds, Action<double> report, CancellationToken ct)
    {
        string[] codec(string dst) => dst.EndsWith(".wav") ? ["-c:a", "pcm_s16le", dst] : ["-c:a", "flac", "-sample_fmt", "s16", dst];
        using var reader = new Pcm.Reader(src, Rate, 2, ct);
        using var outVoice = new Pcm.Writer(Rate, 2, codec(dstVoice), ct);
        using var outMusic = new Pcm.Writer(Rate, 2, codec(dstMusic), ct);
        var fft = new Fft(Size);
        var frames = new List<Frame>();             // frames[0] is number `start`
        int start = 0, next = 0;
        var pending = new List<float>();            // the song, interleaved, from the first sample not written yet
        float[] window = new float[Size * 2];       // the last Size samples, interleaved; begins as silence
        float[] sumL = new float[Size], sumR = new float[Size];
        float[] re = new float[Size], im = new float[Size], or = new float[Size], oi = new float[Size];
        long read = 0, written = 0, emitted = 0;
        var hop = new float[Hop * 2];
        bool ended = false;

        void Analyse()
        {
            Array.Copy(window, Hop * 2, window, 0, (Size - Hop) * 2);
            hop.CopyTo(window, (Size - Hop) * 2);
            for (int i = 0; i < Size; i++) { re[i] = window[i * 2] * Window[i]; im[i] = window[i * 2 + 1] * Window[i]; }
            var f = new Frame();
            fft.Forward(re, im, f.Re, f.Im);
            for (int b = 0; b < NetBins; b++)
            {
                int c = (Size - b) % Size;
                float lr = (f.Re[b] + f.Re[c]) / 2, li = (f.Im[b] - f.Im[c]) / 2, rr = (f.Im[b] + f.Im[c]) / 2, ri = (f.Re[c] - f.Re[b]) / 2;
                f.Mag[b] = MathF.Sqrt(lr * lr + li * li);
                f.Mag[NetBins + b] = MathF.Sqrt(rr * rr + ri * ri);
            }
            frames.Add(f);
        }

        // frames [next, next + count) get their mask from a window that reaches Edge frames further on both sides
        void Block(int count)
        {
            var x = new float[2 * NetFrames * NetBins];
            for (int t = 0; t < NetFrames; t++)
            {
                int at = next - Edge + t - start;
                if (at < 0 || at >= frames.Count) continue;
                Array.Copy(frames[at].Mag, 0, x, t * NetBins, NetBins);
                Array.Copy(frames[at].Mag, NetBins, x, (NetFrames + t) * NetBins, NetBins);
            }
            float[] Estimate(InferenceSession s)
            {
                using var input = OrtValue.CreateTensorValueFromMemory(x, [2, 1, NetFrames, NetBins]);
                using var ro = new RunOptions();
                using var reg = ct.Register(() => ro.Terminate = true);
                using var res = s.Run(ro, new Dictionary<string, OrtValue> { [s.InputMetadata.Keys.First()] = input }, [s.OutputMetadata.Keys.First()]);
                return res[0].GetTensorDataAsSpan<float>().ToArray();
            }
            var v = Estimate(voice);
            var m = Estimate(music);
            var gain = new float[2][];
            gain[0] = new float[Bins];
            gain[1] = new float[Bins];
            for (int k = 0; k < count; k++)
            {
                var f = frames[next + k - start];
                for (int c = 0; c < 2; c++)
                {
                    int row = (c * NetFrames + Edge + k) * NetBins;
                    float high = 0;
                    for (int b = 0; b < NetBins; b++)
                    {
                        float p = v[row + b] * v[row + b], q = m[row + b] * m[row + b];
                        gain[c][b] = (p + 1e-10f) / (p + q + 2e-10f);
                        if (b >= NetBins * 3 / 4) high += gain[c][b];
                    }
                    // the model stops at 11 kHz: what is above follows the bins just below
                    Array.Fill(gain[c], high / (NetBins / 4), NetBins, Bins - NetBins);
                }
                for (int b = 0; b < Size; b++)
                {
                    int c = (Size - b) % Size, g = Math.Min(b, c);
                    float lr = (f.Re[b] + f.Re[c]) / 2 * gain[0][g], li = (f.Im[b] - f.Im[c]) / 2 * gain[0][g];
                    float rr = (f.Im[b] + f.Im[c]) / 2 * gain[1][g], ri = (f.Re[c] - f.Re[b]) / 2 * gain[1][g];
                    re[b] = lr - ri;
                    im[b] = li + rr;
                }
                fft.Inverse(re, im, or, oi);
                // Hann twice at 75 % overlap adds up to 1.5
                const float Norm = 1f / Size / 1.5f;
                for (int i = 0; i < Size; i++) { sumL[i] += or[i] * Window[i] * Norm; sumR[i] += oi[i] * Window[i] * Norm; }
                // the first three hops are the silence before the song
                if (emitted++ >= Size / Hop - 1) Emit();
                Array.Copy(sumL, Hop, sumL, 0, Size - Hop); Array.Clear(sumL, Size - Hop, Hop);
                Array.Copy(sumR, Hop, sumR, 0, Size - Hop); Array.Clear(sumR, Size - Hop, Hop);
            }
            next += count;
            int drop = next - Edge - start;
            if (drop > 0) { frames.RemoveRange(0, drop); start += drop; }
        }

        void Emit()
        {
            int len = (int)Math.Min(Hop, read - written);
            if (len <= 0) return;
            var a = new float[len * 2];
            var b = new float[len * 2];
            for (int i = 0; i < len; i++)
            {
                a[i * 2] = sumL[i];
                a[i * 2 + 1] = sumR[i];
                b[i * 2] = pending[i * 2] - sumL[i];
                b[i * 2 + 1] = pending[i * 2 + 1] - sumR[i];
            }
            pending.RemoveRange(0, len * 2);
            outVoice.Write(a);
            outMusic.Write(b);
            written += len;
        }

        while (!ended)
        {
            int got = reader.Read(hop);
            if (got < hop.Length) { Array.Clear(hop, got, hop.Length - got); ended = true; }
            pending.AddRange(got == hop.Length ? hop : hop[..got]);
            read += got / 2;
            Analyse();
            if (start + frames.Count - next >= Step + Edge)
            {
                Block(Step);
                if (seconds > 0) report((double)written / Rate / seconds);
            }
        }
        Array.Clear(hop);
        for (int i = 0; i < Size / Hop - 1; i++) Analyse();
        while (written < read && next < start + frames.Count) Block(Math.Min(Step, start + frames.Count - next));
        outVoice.Finish();
        outMusic.Finish();
    }
}
