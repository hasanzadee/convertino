using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Convertino.Services;

/// <summary>
/// Runs the small translation models of Firefox (Marian transformers: a 6-layer encoder, a 2 or 4-layer decoder with an SSRU
/// instead of self-attention, one vocabulary of 32 000 pieces) in plain C#: no native library, so on every processor the app
/// runs on. The weights come as 8-bit integers and are widened once; words are chosen greedily, as Firefox does.
/// </summary>
sealed class Marian
{
    const int Heads = 8, MaxTokens = 256;

    readonly Dictionary<string, float[]> _w = new(StringComparer.Ordinal);
    readonly int _d, _ff, _enc, _dec, _vocab;
    readonly float[] _src, _tgt, _bias;
    readonly float[] _pos;
    readonly Pieces _in, _out;

    /// <summary>One sentence's translation. Pairs of character ranges: which stretch of the source each piece of the result came from.</summary>
    public sealed record Result(string Text, IReadOnlyList<Link> Links)
    {
        /// <summary>Something of the source seems to be missing.</summary>
        public bool Lost { get; init; }
    }
    public readonly record struct Link(int At, int End, int From, int To);

    public Marian(string model, string vocab, string? targetVocab)
    {
        _in = new Pieces(Unpack(vocab));
        _out = targetVocab == null ? _in : new Pieces(Unpack(targetVocab));
        var b = Unpack(model);
        int n = checked((int)BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(8))), o = 16;
        var head = new (int Name, ulong Type, int Dims, long Bytes)[n];
        for (int i = 0; i < n; i++, o += 32)
        {
            ulong U(int at) => BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(o + at));
            head[i] = ((int)U(0), U(8), (int)U(16), (long)U(24));
        }
        var names = new string[n];
        for (int i = 0; i < n; i++) { names[i] = Encoding.UTF8.GetString(b, o, head[i].Name - 1); o += head[i].Name; }
        var shape = new int[n][];
        for (int i = 0; i < n; i++) { shape[i] = MemoryMarshal.Cast<byte, int>(b.AsSpan(o, 4 * head[i].Dims)).ToArray(); o += 4 * head[i].Dims; }
        o += 8 + (int)BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(o));
        var rows = new Dictionary<string, int[]>();
        for (int i = 0; i < n; i++)
        {
            int count = shape[i].Aggregate(1, (x, y) => x * y);
            var at = b.AsSpan(o, (int)head[i].Bytes);
            o += (int)head[i].Bytes;
            if (names[i].EndsWith("QuantMultA", StringComparison.Ordinal)) continue;
            rows[names[i]] = shape[i];
            if (head[i].Type == 0x404) _w[names[i]] = MemoryMarshal.Cast<byte, float>(at)[..count].ToArray();
            else if (head[i].Type == 0x4101) // int8, the one multiplier after the values
            {
                float m = 1 / BinaryPrimitives.ReadSingleLittleEndian(at[count..]);
                var q = MemoryMarshal.Cast<byte, sbyte>(at)[..count];
                var f = new float[count];
                int r = shape[i][0], c = shape[i][1];
                if (names[i].EndsWith("Wemb", StringComparison.Ordinal)) for (int k = 0; k < count; k++) f[k] = q[k] * m;
                else for (int k = 0; k < count; k++) f[k % r * c + k / r] = q[k] * m; // all but the vocabulary is stored by columns
                _w[names[i]] = f;
            }
        }
        _src = _w.GetValueOrDefault("Wemb") ?? _w["encoder_Wemb"];
        _tgt = _w.GetValueOrDefault("Wemb") ?? _w["decoder_Wemb"];
        _bias = _w["decoder_ff_logit_out_b"];
        _vocab = _bias.Length;
        _d = _tgt.Length / _vocab;
        _ff = rows["encoder_l1_ffn_W1"][1];
        while (_w.ContainsKey($"encoder_l{_enc + 1}_self_Wq")) _enc++;
        while (_w.ContainsKey($"decoder_l{_dec + 1}_rnn_W")) _dec++;
        _pos = new float[(4 * MaxTokens + 32) * _d];
        for (int p = 0, h = _d / 2; p < _pos.Length / _d; p++)
            for (int i = 0; i < h; i++)
            {
                double a = p * Math.Exp(-Math.Log(10000) * i / (h - 1));
                _pos[p * _d + i] = (float)Math.Sin(a);
                _pos[p * _d + h + i] = (float)Math.Cos(a);
            }
    }

    static byte[] Unpack(string path)
    {
        using var z = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var ms = new MemoryStream();
        z.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>How many pieces a sentence takes; more than <see cref="Limit"/> is too much for one go.</summary>
    public int Length(string text) => _in.Encode(text).Count;
    public const int Limit = MaxTokens - 1;

    sealed class State
    {
        public List<Pieces.Token> Source = [];
        public int N;
        public float[][] Keys = [], Values = [], Cell = [];
        public float[] Input = [], Hidden = [];
        public readonly List<int> Words = [];
        public readonly List<int> From = [];
        public float[] Attention = [];
    }

    /// <summary>A handful of sentences together: the vocabulary's 32 000 rows are then read once for all of them.</summary>
    public Result[] Translate(IReadOnlyList<string> texts, CancellationToken ct)
    {
        var all = new State[texts.Count];
        for (int i = 0; i < all.Length; i++)
        {
            all[i] = new() { Source = _in.Encode(texts[i]) };
            ct.ThrowIfCancellationRequested();
            Encode(all[i]);
        }
        var live = all.Where(s => s.N > 1).ToList();
        for (int step = 0; live.Count > 0; step++)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var s in live) Step(s, step);
            var best = Choose(live);
            for (int i = live.Count - 1; i >= 0; i--)
            {
                var s = live[i];
                int w = best[i];
                if (w == _out.End || s.Words.Count >= 3 * s.N + 10 || s.Words.Count >= 4 * MaxTokens) { live.RemoveAt(i); continue; }
                s.Words.Add(w);
                int from = 0; // the last piece is the end mark
                for (int k = 1; k < s.N - 1; k++) if (s.Attention[k] > s.Attention[from]) from = k;
                s.From.Add(from);
                Embed(_tgt, w, s.Input);
            }
        }
        return [.. all.Select(s =>
        {
            var (text, ends) = _out.Decode(s.Words);
            var links = new List<Link>(ends.Count);
            for (int k = 0, at = 0; k < ends.Count; at = ends[k++]) if (ends[k] > at) links.Add(new(at, ends[k], s.Source[s.From[k]].At, s.Source[s.From[k]].End));
            return new Result(text, links) { Lost = Lost(s) || Skipped(texts[Array.IndexOf(all, s)], text, links) };
        })];
    }

    /// <summary>The models now and then leave out the end of a long sentence, or go round in circles: a stretch of words nothing came from gives it away.</summary>
    static bool Lost(State s)
    {
        int n = s.N - 1, gap = 0, at = -1;
        if (Repeats(s.Words, 6) && !Repeats([.. s.Source.Select(x => x.Id)], 3)) return true;
        if (n < 16) return false;
        if (s.Words.Count >= 3 * s.N + 10) return true;
        foreach (int k in s.From.Order().Append(n)) { gap = Math.Max(gap, k - at - 1); at = Math.Max(at, k); }
        // the full stop at the end is always there, whatever is missing before it
        int last = s.From.Where(k => k < n - 1).DefaultIfEmpty(-1).Max();
        return n - 2 - last > 3 || gap > Math.Max(8, n / 5) || s.Words.Count * 3 < n;
    }

    /// <summary>A name in the middle of a Japanese or Chinese list that no word came from.</summary>
    static bool Skipped(string text, string said, List<Link> links)
    {
        if (text.Count(c => c is '、' or '，') < 3) return false;
        int at = 0;
        foreach (var item in text.Split('、', '，'))
        {
            int e = at + item.Length;
            if (item.Length > 1 && !links.Any(l => l.To > at && l.From < e && said.AsSpan(l.At, l.End - l.At).Trim() is { Length: > 1 } w && char.IsLetter(w[0]))) return true;
            at = e + 1;
        }
        return false;
    }

    /// <summary>Do so many pieces in a row come twice?</summary>
    static bool Repeats(List<int> w, int n)
    {
        var seen = new HashSet<(int, int, int, int, int, int)>();
        for (int i = 0; i + n <= w.Count; i++) if (!seen.Add((w[i], w[i + 1], w[i + 2], n > 3 ? w[i + 3] : 0, n > 4 ? w[i + 4] : 0, n > 5 ? w[i + 5] : 0))) return true;
        return false;
    }

    void Embed(float[] table, int word, Span<float> to)
    {
        float m = MathF.Sqrt(_d);
        var row = table.AsSpan(word * _d, _d);
        for (int i = 0; i < _d; i++) to[i] = row[i] * m;
    }

    void Encode(State s)
    {
        if (s.Source.Count > Limit) s.Source.RemoveRange(Limit, s.Source.Count - Limit);
        int n = s.N = s.Source.Count + 1, d = _d;
        var x = new float[n * d];
        for (int i = 0; i < n; i++) { Embed(_src, i < n - 1 ? s.Source[i].Id : _in.End, x.AsSpan(i * d, d)); Add(x.AsSpan(i * d, d), _pos.AsSpan(i * d, d)); }
        var q = new float[n * d];
        var y = new float[n * d];
        var h = new float[_ff];
        for (int l = 1; l <= _enc; l++)
        {
            var p = $"encoder_l{l}_self";
            for (int i = 0; i < n; i++) Linear(x.AsSpan(i * d, d), p + "_Wq", p + "_bq", q.AsSpan(i * d, d));
            var (k, v) = Memory(x, n, p);
            for (int i = 0; i < n; i++) { Attend(q.AsSpan(i * d, d), k, v, n, p, y.AsSpan(i * d, d), null); Join(x.AsSpan(i * d, d), y.AsSpan(i * d, d), p + "_Wo_ln"); }
            p = $"encoder_l{l}_ffn";
            for (int i = 0; i < n; i++) Feed(x.AsSpan(i * d, d), p, h, y.AsSpan(i * d, d));
        }
        s.Keys = new float[_dec][];
        s.Values = new float[_dec][];
        s.Cell = new float[_dec][];
        for (int l = 0; l < _dec; l++) { (s.Keys[l], s.Values[l]) = Memory(x, n, $"decoder_l{l + 1}_context"); s.Cell[l] = new float[d]; }
        s.Input = new float[d]; // nothing before the first word
        s.Hidden = new float[d];
        s.Attention = new float[n];
    }

    void Step(State s, int step)
    {
        int d = _d;
        Span<float> a = stackalloc float[d], b = stackalloc float[d], q = stackalloc float[d];
        var ff = new float[_ff];
        var x = s.Hidden.AsSpan();
        s.Input.CopyTo(x);
        Add(x, _pos.AsSpan(step * d, d));
        for (int l = 0; l < _dec; l++)
        {
            var p = $"decoder_l{l + 1}_rnn";
            Linear(x, p + "_Wf", p + "_bf", a);
            Linear(x, p + "_W", null, b);
            var c = s.Cell[l];
            for (int i = 0; i < d; i++)
            {
                float f = 1 / (1 + MathF.Exp(-a[i]));
                c[i] = f * c[i] + (1 - f) * b[i];
                b[i] = Math.Max(0, c[i]);
            }
            Join(x, b, p + "_ffn_ln");
            p = $"decoder_l{l + 1}_context";
            Linear(x, p + "_Wq", p + "_bq", q);
            // the first head of the last layer was trained to point at the source word
            Attend(q, s.Keys[l], s.Values[l], s.N, p, b, l == _dec - 1 ? s.Attention : null);
            Join(x, b, p + "_Wo_ln");
            Feed(x, $"decoder_l{l + 1}_ffn", ff, b);
        }
    }

    void Feed(Span<float> x, string p, float[] h, Span<float> y)
    {
        Linear(x, p + "_W1", p + "_b1", h);
        for (int i = 0; i < h.Length; i++) h[i] = Math.Max(0, h[i]);
        Linear(h, p + "_W2", p + "_b2", y);
        Join(x, y, p + "_ffn_ln");
    }

    /// <summary>Keys and values, one head after the other.</summary>
    (float[] K, float[] V) Memory(float[] x, int n, string p)
    {
        int d = _d, w = d / Heads;
        var k = new float[n * d];
        var v = new float[n * d];
        Span<float> t = stackalloc float[d];
        for (int i = 0; i < n; i++)
        {
            Linear(x.AsSpan(i * d, d), p + "_Wk", p + "_bk", t);
            for (int h = 0; h < Heads; h++) t.Slice(h * w, w).CopyTo(k.AsSpan((h * n + i) * w));
            Linear(x.AsSpan(i * d, d), p + "_Wv", p + "_bv", t);
            for (int h = 0; h < Heads; h++) t.Slice(h * w, w).CopyTo(v.AsSpan((h * n + i) * w));
        }
        return (k, v);
    }

    void Attend(ReadOnlySpan<float> q, float[] keys, float[] values, int n, string p, Span<float> y, float[]? first)
    {
        int w = _d / Heads;
        float scale = 1 / MathF.Sqrt(w);
        Span<float> a = n <= 512 ? stackalloc float[n] : new float[n], t = stackalloc float[_d];
        t.Clear();
        for (int h = 0; h < Heads; h++)
        {
            float max = float.MinValue, sum = 0;
            for (int i = 0; i < n; i++) max = Math.Max(max, a[i] = Dot(q.Slice(h * w, w), keys.AsSpan((h * n + i) * w, w)) * scale);
            for (int i = 0; i < n; i++) sum += a[i] = MathF.Exp(a[i] - max);
            for (int i = 0; i < n; i++) { a[i] /= sum; if (a[i] > 1e-6f) Axpy(a[i], values.AsSpan((h * n + i) * w, w), t.Slice(h * w, w)); }
            if (h == 0 && first != null) a.CopyTo(first);
        }
        Linear(t, p + "_Wo", p + "_bo", y);
    }

    /// <summary>x = normalised (x + y).</summary>
    void Join(Span<float> x, ReadOnlySpan<float> y, string p)
    {
        float[] scale = _w[p + "_scale"], bias = _w[p + "_bias"];
        float mean = 0, dev = 0;
        for (int i = 0; i < x.Length; i++) mean += x[i] += y[i];
        mean /= x.Length;
        for (int i = 0; i < x.Length; i++) { float v = x[i] -= mean; dev += v * v; }
        dev = 1 / MathF.Sqrt(dev / x.Length + 1e-6f);
        for (int i = 0; i < x.Length; i++) x[i] = x[i] * dev * scale[i] + bias[i];
    }

    int[] Choose(List<State> live)
    {
        const int Block = 128;
        var best = new int[live.Count];
        var top = new float[live.Count];
        Array.Fill(top, float.MinValue);
        for (int from = 0; from < _vocab; from += Block)
        {
            int to = Math.Min(_vocab, from + Block);
            for (int s = 0; s < live.Count; s++)
            {
                var h = live[s].Hidden.AsSpan();
                for (int w = from; w < to; w++)
                {
                    float v = Dot(h, _tgt.AsSpan(w * _d, _d)) + _bias[w];
                    if (v > top[s] && w != _out.Unknown) { top[s] = v; best[s] = w; }
                }
            }
        }
        return best;
    }

    // ---------- arithmetic ----------

    /// <summary>y = x · W + b, four rows of W at a time.</summary>
    void Linear(ReadOnlySpan<float> x, string weights, string? bias, Span<float> y)
    {
        var w = _w[weights];
        int c = y.Length, r = x.Length, step = Vector<float>.Count;
        if (bias != null) _w[bias].CopyTo(y); else y.Clear();
        ref float o = ref MemoryMarshal.GetReference(y);
        ref float m = ref MemoryMarshal.GetArrayDataReference(w);
        int k = 0;
        for (; k + 4 <= r; k += 4)
        {
            if (x[k] == 0 && x[k + 1] == 0 && x[k + 2] == 0 && x[k + 3] == 0) continue; // half of them, after a ReLU
            Vector<float> a = new(x[k]), b = new(x[k + 1]), d = new(x[k + 2]), e = new(x[k + 3]);
            ref float r0 = ref Unsafe.Add(ref m, k * c), r1 = ref Unsafe.Add(ref r0, c), r2 = ref Unsafe.Add(ref r1, c), r3 = ref Unsafe.Add(ref r2, c);
            for (int i = 0; i + step <= c; i += step) // every width here is a multiple of 16
            {
                nuint at = (nuint)i;
                var v = Vector.LoadUnsafe(ref o, at);
                v = Vector.MultiplyAddEstimate(a, Vector.LoadUnsafe(ref r0, at), v);
                v = Vector.MultiplyAddEstimate(b, Vector.LoadUnsafe(ref r1, at), v);
                v = Vector.MultiplyAddEstimate(d, Vector.LoadUnsafe(ref r2, at), v);
                v = Vector.MultiplyAddEstimate(e, Vector.LoadUnsafe(ref r3, at), v);
                v.StoreUnsafe(ref o, at);
            }
        }
    }

    static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        int n = Vector<float>.Count, i = 0;
        ref float x = ref MemoryMarshal.GetReference(a), y = ref MemoryMarshal.GetReference(b);
        Vector<float> s = default, t = default;
        for (; i + 2 * n <= a.Length; i += 2 * n)
        {
            s = Vector.MultiplyAddEstimate(Vector.LoadUnsafe(ref x, (nuint)i), Vector.LoadUnsafe(ref y, (nuint)i), s);
            t = Vector.MultiplyAddEstimate(Vector.LoadUnsafe(ref x, (nuint)(i + n)), Vector.LoadUnsafe(ref y, (nuint)(i + n)), t);
        }
        float r = Vector.Sum(s + t);
        for (; i < a.Length; i++) r += a[i] * b[i];
        return r;
    }

    static void Axpy(float k, ReadOnlySpan<float> x, Span<float> y)
    {
        int n = Vector<float>.Count, i = 0;
        var v = new Vector<float>(k);
        for (; i + n <= x.Length; i += n) Vector.MultiplyAddEstimate(v, new Vector<float>(x[i..]), new Vector<float>(y[i..])).CopyTo(y[i..]);
        for (; i < x.Length; i++) y[i] += k * x[i];
    }

    static void Add(Span<float> x, ReadOnlySpan<float> y) { for (int i = 0; i < x.Length; i++) x[i] += y[i]; }

    // ---------- words ----------

    /// <summary>A SentencePiece vocabulary (unigram): text to numbered pieces and back, as the library itself does it.</summary>
    internal sealed class Pieces
    {
        public readonly record struct Token(int Id, int At, int End);

        const char Space = '\u2581';
        readonly List<(string Text, float Score, int Kind)> _all = [];
        readonly Dictionary<string, int> _find = new(StringComparer.Ordinal);
        readonly Dictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> _span;
        readonly int[] _bytes = new int[256];
        readonly int _longest;
        readonly float _rare;
        readonly uint[] _trie = [];
        readonly byte[] _forms = [];
        public int End { get; }
        public int Unknown { get; } = -1;

        public Pieces(byte[] proto)
        {
            Array.Fill(_bytes, -1);
            float min = 0;
            foreach (var (field, _, body) in Fields(proto))
                if (field == 1)
                {
                    string text = ""; float score = 0; int kind = 1;
                    foreach (var (f, num, b) in Fields(body))
                        if (f == 1) text = Encoding.UTF8.GetString(b);
                        else if (f == 2) score = BitConverter.Int32BitsToSingle((int)num);
                        else if (f == 3) kind = (int)num;
                    int id = _all.Count;
                    _all.Add((text, score, kind));
                    if (kind == 1) { _find[text] = id; min = Math.Min(min, score); _longest = Math.Max(_longest, text.Length); }
                    else if (kind == 2) Unknown = id;
                    else if (kind == 6) _bytes[Convert.ToInt32(text[3..5], 16)] = id;
                    else if (text == "</s>") End = id;
                }
                else if (field == 3)
                    foreach (var (f, _, b) in Fields(body))
                        if (f == 2 && b.Length > 4)
                        {
                            int size = BinaryPrimitives.ReadInt32LittleEndian(b);
                            _trie = MemoryMarshal.Cast<byte, uint>(b.AsSpan(4, size)).ToArray();
                            _forms = b[(4 + size)..];
                        }
            _rare = min - 10;
            _span = _find.GetAlternateLookup<ReadOnlySpan<char>>();
        }

        static IEnumerable<(int Field, ulong Number, byte[] Body)> Fields(byte[] b)
        {
            int o = 0;
            ulong Var() { ulong v = 0; for (int s = 0; ; s += 7) { byte x = b[o++]; v |= (ulong)(x & 0x7F) << s; if (x < 0x80) return v; } }
            while (o < b.Length)
            {
                ulong key = Var();
                switch (key & 7)
                {
                    case 0: yield return ((int)(key >> 3), Var(), []); break;
                    case 1: o += 8; break;
                    case 2: { int n = (int)Var(); yield return ((int)(key >> 3), 0, b[o..(o + n)]); o += n; break; }
                    case 5: yield return ((int)(key >> 3), BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o)), []); o += 4; break;
                    default: throw new InvalidDataException("vocabulary");
                }
            }
        }

        /// <summary>The longest replacement in the normalisation table (NFKC and a few more) that starts here: a Darts double array over UTF-8.</summary>
        (int Length, int Form) Rule(ReadOnlySpan<byte> s)
        {
            if (_trie.Length == 0) return default;
            static uint Offset(uint u) => (u >> 10) << (int)((u & (1u << 9)) >> 6);
            (int, int) found = default;
            uint at = Offset(_trie[0]);
            for (int i = 0; i < s.Length; i++)
            {
                at ^= s[i];
                if (at >= _trie.Length || (_trie[at] & ((1u << 31) | 0xFF)) != s[i]) break;
                bool leaf = (_trie[at] >> 8 & 1) == 1;
                at ^= Offset(_trie[at]);
                if (leaf) found = (i + 1, (int)(_trie[at] & ((1u << 31) - 1)));
            }
            return found;
        }

        /// <summary>Normalised text with spaces as ▁, and where each character came from.</summary>
        (string, List<int>) Normal(string text)
        {
            var sb = new StringBuilder();
            var from = new List<int>();
            var utf = Encoding.UTF8.GetBytes(text);
            var index = new int[utf.Length + 1]; // byte → character
            for (int c = 0, b = 0; c < text.Length;)
            {
                int w = char.IsHighSurrogate(text[c]) && c + 1 < text.Length && char.IsLowSurrogate(text[c + 1]) ? 2 : 1;
                int k = Encoding.UTF8.GetByteCount(text.AsSpan(c, w));
                for (int i = 0; i < k; i++) index[b + i] = c;
                b += k;
                c += w;
            }
            index[utf.Length] = text.Length;
            bool space = true; // none doubled, none at the start
            sb.Append(Space);
            from.Add(0);
            for (int i = 0; i < utf.Length;)
            {
                var (len, form) = Rule(utf.AsSpan(i));
                string s;
                if (len > 0) { int e = Array.IndexOf(_forms, (byte)0, form); s = Encoding.UTF8.GetString(_forms, form, e - form); }
                else { len = utf[i] < 0x80 ? 1 : utf[i] < 0xE0 ? 2 : utf[i] < 0xF0 ? 3 : 4; s = Encoding.UTF8.GetString(utf, i, Math.Min(len, utf.Length - i)); }
                foreach (var ch in s)
                {
                    if (ch == ' ') { if (space) continue; space = true; sb.Append(Space); }
                    else { space = false; sb.Append(ch); }
                    from.Add(index[i]);
                }
                i += len;
            }
            while (sb.Length > 0 && sb[^1] == Space) { sb.Length--; from.RemoveAt(from.Count - 1); }
            from.Add(text.Length);
            return (sb.ToString(), from);
        }

        public List<Token> Encode(string text)
        {
            var (s, from) = Normal(text);
            var r = new List<Token>();
            if (s.Length == 0) return r;
            var best = new float[s.Length + 1];
            var prev = new (int At, int Id)[s.Length + 1];
            Array.Fill(best, float.MinValue);
            best[0] = 0;
            for (int i = 0; i < s.Length; i++)
            {
                if (best[i] == float.MinValue) continue;
                int one = char.IsHighSurrogate(s[i]) && i + 1 < s.Length ? 2 : 1;
                bool single = false;
                for (int n = 1; n <= _longest && i + n <= s.Length; n++)
                    if (_span.TryGetValue(s.AsSpan(i, n), out int id))
                    {
                        single |= n == one;
                        if (best[i] + _all[id].Score is var v && v > best[i + n]) { best[i + n] = v; prev[i + n] = (i, id); }
                    }
                if (!single && best[i] + _rare > best[i + one]) { best[i + one] = best[i] + _rare; prev[i + one] = (i, -1); }
            }
            for (int e = s.Length; e > 0; e = prev[e].At)
            {
                var (at, id) = prev[e];
                int a = from[at], b = from[e];
                if (s[at] == Space && at + 1 < e) a = from[at + 1]; // the word, without the space before it
                if (id >= 0) { r.Add(new(id, a, b)); continue; }
                if (_bytes[0] < 0) // an older vocabulary, without the 256 single bytes
                {
                    if (r.Count > 0 && r[^1].Id == Unknown) r[^1] = r[^1] with { At = a }; else r.Add(new(Unknown, a, b));
                    continue;
                }
                var raw = Encoding.UTF8.GetBytes(s, at, e - at);
                for (int k = raw.Length - 1; k >= 0; k--) r.Add(new(_bytes[raw[k]], a, b));
            }
            r.Reverse();
            return r;
        }

        /// <summary>The text, and where in it each piece ends.</summary>
        public (string Text, List<int> Ends) Decode(List<int> ids)
        {
            var sb = new StringBuilder();
            var ends = new List<int>(ids.Count);
            var raw = new List<byte>();
            void Flush() { if (raw.Count > 0) { sb.Append(Encoding.UTF8.GetString([.. raw])); raw.Clear(); } }
            foreach (var id in ids)
            {
                var (t, _, kind) = _all[id];
                if (kind == 6) raw.Add(Convert.ToByte(t[3..5], 16));
                else
                {
                    Flush();
                    if (kind == 1) { t = t.Replace(Space, ' '); sb.Append(sb.Length == 0 ? t.TrimStart(' ') : t); }
                }
                ends.Add(sb.Length);
            }
            Flush();
            if (ends.Count > 0) ends[^1] = sb.Length;
            return (sb.ToString(), ends);
        }
    }
}
