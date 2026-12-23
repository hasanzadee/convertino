using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;

namespace Convertino.Services;

/// <summary>
/// Noise out of a voice recording, or out of a video's sound. "Denoise" uses ffmpeg's own filters and needs nothing else;
/// "Clean voice" runs DeepFilterNet3 (MIT / Apache-2.0), which also copes with noise that keeps changing.
/// </summary>
public static class Voice
{
    public static async Task Denoise(Job job)
    {
        int n = job.Inputs.Count;
        for (int i = 0; i < n; i++)
        {
            int k = i;
            var src = job.Inputs[i];
            NeedsSound(src);
            var filters = await Task.Run(() => Filters(src, job.Token), job.Token);
            var (dst, back) = Pcm.Back(src, "(denoised)");
            try
            {
                // the same arguments as for the model's sound, except that input 0 is the original's own track, filtered
                await Media.Run(["-vn", "-i", src, .. back[..^1], "-filter:a:0", filters, back[^1]], Media.Duration(src), p => job.Report(k, n, p), job.Token);
            }
            catch { Media.TryDelete(dst); throw; }
            job.Outputs.Add(dst);
        }
    }

    /// <summary>
    /// Rumble below the voice goes, then ffmpeg's spectral denoiser. That one is only as good as what it is told about the noise,
    /// so the noise is measured first: its loudness and its colour, from the quietest tenth of the recording.
    /// </summary>
    static string Filters(string src, CancellationToken ct)
    {
        const int Rate = 48000, Size = 2048, Bands = 15, Longest = Rate / Size * 1200; // 20 minutes tell enough
        // the filter's own 15 bands
        var centre = new double[Bands];
        centre[0] = 80;
        for (int i = 1; i < Bands; i++) centre[i] = Math.Round(1.5 * centre[i - 1] + 5);

        var seen = new List<(double Power, double[] Bands)>();
        var fft = new Fft(Size);
        float[] x = new float[Size], re = new float[Size], im = new float[Size], or = new float[Size], oi = new float[Size];
        using (var reader = new Pcm.Reader(src, Rate, 1, ct))
            while (seen.Count < Longest && reader.Read(x) == Size)
            {
                double power = 0;
                for (int i = 0; i < Size; i++)
                {
                    power += x[i] * x[i];
                    re[i] = x[i] * (0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / Size));
                }
                power /= Size;
                if (power < 1e-9) continue; // digital silence says nothing
                fft.Forward(re, im, or, oi);
                var b = new double[Bands];
                for (int i = 0; i < Bands; i++)
                {
                    int lo = Math.Max(1, (int)(centre[i] / 1.25 * Size / Rate)), hi = Math.Clamp((int)(centre[i] * 1.25 * Size / Rate), lo, Size / 2 - 1);
                    for (int k = lo; k <= hi; k++) b[i] += (or[k] * or[k] + oi[k] * oi[k]) / (0.375 * Size) / (hi - lo + 1);
                }
                seen.Add((power, b));
            }
        // the denoiser hands everything over 25 ms late: enough to see on lips
        // A track that starts later than the picture gets silence there first, or the cut below would pull all of it forward.
        const string Rumble = "aresample=async=1:first_pts=0,highpass=f=75", InStep = ",apad=pad_dur=0.025,atrim=start=0.025,asetpts=PTS-STARTPTS";
        if (seen.Count < 8) return Rumble + ",afftdn=nr=12" + InStep;
        double all = seen.Average(s => s.Power);
        var quiet = seen.OrderBy(s => s.Power).Take(Math.Max(4, seen.Count / 10)).ToList();
        var db = Enumerable.Range(0, Bands).Select(i => 10 * Math.Log10(quiet.Average(q => q.Bands[i]) + 1e-14)).ToArray();
        double floor = db.Order().ElementAt(Bands / 2);
        // no pauses at all: that is music or a steady tone, not noise between words, so tread lightly
        double lift = quiet.Average(q => q.Power) > all / 2 ? -12 : 2;
        string N(double d) => d.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        return $"{Rumble},afftdn=nr=20:nf={N(Math.Clamp(floor + lift, -80, -20))}:nt=custom:bn={string.Join(' ', db.Select(d => N(Math.Clamp(d - floor, -24, 24))))}" + InStep;
    }

    internal static void NeedsSound(string src)
    {
        if (!Media.HasAudio(src)) throw new InvalidDataException(L.En("{0} has no sound", Path.GetFileName(src)));
    }

    public static async Task Clean(Job job)
    {
        var sw = Stopwatch.StartNew();
        using var net = Open(Models.Get("voice").Path);
        int n = job.Inputs.Count;
        for (int i = 0; i < n; i++)
        {
            int k = i;
            var src = job.Inputs[i];
            NeedsSound(src);
            var info = await MediaInfo.Read(src, job.Token);
            var (dst, back) = Pcm.Back(src, "(clean voice)");
            try { await Task.Run(() => CleanOne(net, src, back, Math.Min(2, info.Audio?.Channels ?? 1), info.Duration, f => job.Report(k, n, f), job.Token), job.Token); }
            catch (OnnxRuntimeException) when (job.Token.IsCancellationRequested) { Media.TryDelete(dst); throw new OperationCanceledException(job.Token); }
            catch { Media.TryDelete(dst); throw; }
            job.Outputs.Add(dst);
        }
        job.Summary = Images.SizeSummary(job) + " · " + L.T("{0:0.0} s", sw.Elapsed.TotalSeconds);
    }

    internal static InferenceSession Open(string path)
    {
        using var o = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        o.IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
        return new InferenceSession(path, o);
    }

    static void CleanOne(InferenceSession net, string src, List<string> back, int channels, double seconds, Action<double> report, CancellationToken ct)
    {
        const int Hop = DeepFilter.Hop;
        using var reader = new Pcm.Reader(src, 48000, channels, ct);
        using var writer = new Pcm.Writer(48000, channels, back, ct);
        var nets = Enumerable.Range(0, channels).Select(_ => new DeepFilter(net, ct)).ToArray();
        var buf = new float[Hop * 100 * channels];
        var one = new float[Hop];
        long read = 0, written = 0;
        void Drain(bool last)
        {
            var parts = nets.Select(x => x.Take()).ToArray();
            int len = parts.Min(p => p.Length);
            if (last) len = (int)Math.Min(len, read - written);
            var mix = new float[len * channels];
            for (int c = 0; c < channels; c++) for (int i = 0; i < len; i++) mix[i * channels + c] = parts[c][i];
            writer.Write(mix);
            written += len;
        }
        while (true)
        {
            int got = reader.Read(buf) / channels;
            read += got;
            for (int at = 0; at < got; at += Hop)
                for (int c = 0; c < channels; c++)
                {
                    for (int i = 0; i < Hop; i++) one[i] = at + i < got ? buf[(at + i) * channels + c] : 0;
                    nets[c].Push(one);
                }
            if (got * channels < buf.Length) break;
            Drain(false);
            if (seconds > 0) report(read / 48000.0 / seconds);
        }
        foreach (var x in nets) x.Finish();
        Drain(true);
        writer.Finish();
    }

    /// <summary>
    /// The signal processing around the DeepFilterNet3 graph for one channel: 20 ms windows every 10 ms, a gain per ERB band, and a
    /// 5-tap complex filter over time for the lowest 96 bins (0–4.8 kHz). Runs in blocks with some of the past for the recurrent layers
    /// to settle on, so memory stays flat.
    /// </summary>
    sealed class DeepFilter(InferenceSession net, CancellationToken ct)
    {
        public const int Hop = 480;
        const int Size = 960, Bins = 481, Bands = 32, Low = 96, Order = 5, Ahead = 2;
        const int Block = 1000, Past = 300, Future = 6; // frames: 10 s, 3 s, 60 ms
        const float Alpha = 0.99f;
        // FFT bins per ERB band at 48 kHz, 960 points, at least 2 each
        static readonly int[] Widths = [2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 5, 5, 7, 7, 8, 10, 12, 13, 15, 18, 20, 24, 28, 31, 37, 42, 50, 56, 67];
        static readonly float[] Window = [.. Enumerable.Range(0, Size).Select(i => { double s = Math.Sin(Math.PI * (i + 0.5) / Size); return (float)Math.Sin(Math.PI / 2 * s * s); })];

        readonly Fft _fft = new(Size);
        readonly float[] _last = new float[Hop], _tail = new float[Hop];
        readonly float[] _mean = [.. Enumerable.Range(0, Bands).Select(i => -60 - 30f * i / (Bands - 1))];
        readonly float[] _unit = [.. Enumerable.Range(0, Low).Select(i => 0.001f + (0.0001f - 0.001f) * i / (Low - 1))];
        readonly float[] _re = new float[Size], _im = new float[Size], _or = new float[Size], _oi = new float[Size];
        readonly List<Frame> _frames = [];
        readonly List<float> _out = [];
        int _next;          // the first frame in _frames without a result yet
        bool _first = true; // the very first half window is the delay

        sealed record Frame(float[] Re, float[] Im, float[] Erb, float[] Spec);

        public void Push(float[] hop)
        {
            for (int i = 0; i < Hop; i++) { _re[i] = _last[i] * Window[i]; _re[Hop + i] = hop[i] * Window[Hop + i]; }
            hop.CopyTo(_last, 0);
            Array.Clear(_im);
            _fft.Forward(_re, _im, _or, _oi);
            var f = new Frame(new float[Bins], new float[Bins], new float[Bands], new float[Low * 2]);
            for (int i = 0; i < Bins; i++) { f.Re[i] = _or[i] / Size; f.Im[i] = _oi[i] / Size; }
            for (int b = 0, i = 0; b < Bands; b++)
            {
                float e = 0;
                for (int end = i + Widths[b]; i < end; i++) e += (f.Re[i] * f.Re[i] + f.Im[i] * f.Im[i]) / Widths[b];
                float db = 10 * MathF.Log10(e + 1e-10f);
                _mean[b] = db * (1 - Alpha) + _mean[b] * Alpha;
                f.Erb[b] = (db - _mean[b]) / 40;
            }
            for (int i = 0; i < Low; i++)
            {
                _unit[i] = MathF.Sqrt(f.Re[i] * f.Re[i] + f.Im[i] * f.Im[i]) * (1 - Alpha) + _unit[i] * Alpha;
                float k = 1 / MathF.Sqrt(_unit[i]);
                f.Spec[i] = f.Re[i] * k;
                f.Spec[Low + i] = f.Im[i] * k;
            }
            _frames.Add(f);
            if (_frames.Count - _next >= Block + Future) Run(Block);
        }

        public void Finish()
        {
            Push(new float[Hop]); // pushes the last real half window out
            if (_frames.Count > _next) Run(_frames.Count - _next);
        }

        public float[] Take() { var a = _out.ToArray(); _out.Clear(); return a; }

        void Run(int count)
        {
            ct.ThrowIfCancellationRequested();
            int t = _frames.Count;
            var erb = new float[t * Bands];
            var spec = new float[2 * t * Low];
            for (int i = 0; i < t; i++)
            {
                _frames[i].Erb.CopyTo(erb, i * Bands);
                Array.Copy(_frames[i].Spec, 0, spec, i * Low, Low);
                Array.Copy(_frames[i].Spec, Low, spec, (t + i) * Low, Low);
            }
            using var a = OrtValue.CreateTensorValueFromMemory(erb, [1, 1, t, Bands]);
            using var b = OrtValue.CreateTensorValueFromMemory(spec, [1, 2, t, Low]);
            using var ro = new RunOptions();
            using var reg = ct.Register(() => ro.Terminate = true);
            using var res = net.Run(ro, new Dictionary<string, OrtValue> { ["feat_erb"] = a, ["feat_spec"] = b }, ["erb_mask", "df_coefs"]);
            var mask = res[0].GetTensorDataAsSpan<float>();
            var coef = res[1].GetTensorDataAsSpan<float>();

            for (int i = _next; i < _next + count; i++)
            {
                var f = _frames[i];
                for (int band = 0, bin = 0; band < Bands; band++)
                    for (int end = bin + Widths[band]; bin < end; bin++) { _re[bin] = f.Re[bin] * mask[i * Bands + band]; _im[bin] = f.Im[bin] * mask[i * Bands + band]; }
                for (int bin = 0; bin < Low; bin++)
                {
                    float sr = 0, si = 0;
                    for (int o = 0; o < Order; o++)
                    {
                        int at = i + o - (Order - 1 - Ahead);
                        if (at < 0 || at >= t) continue;
                        int c = ((o * t + i) * Low + bin) * 2;
                        float xr = _frames[at].Re[bin], xi = _frames[at].Im[bin];
                        sr += xr * coef[c] - xi * coef[c + 1];
                        si += xr * coef[c + 1] + xi * coef[c];
                    }
                    _re[bin] = sr;
                    _im[bin] = si;
                }
                _im[0] = _im[Bins - 1] = 0;
                for (int bin = 1; bin < Bins - 1; bin++) { _re[Size - bin] = _re[bin]; _im[Size - bin] = -_im[bin]; }
                _fft.Inverse(_re, _im, _or, _oi);
                for (int s = 0; s < Hop; s++)
                {
                    if (!_first) _out.Add(_tail[s] + _or[s] * Window[s]);
                    _tail[s] = _or[Hop + s] * Window[Hop + s];
                }
                _first = false;
            }
            int drop = Math.Max(0, _next + count - Past);
            _frames.RemoveRange(0, drop);
            _next = _next + count - drop;
        }
    }
}
