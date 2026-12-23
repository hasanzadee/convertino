namespace Convertino.Services;

/// <summary>A small complex FFT for the sizes the sound models use (960, 4096: factors 2, 3 and 5). Not thread-safe: one per thread.</summary>
sealed class Fft
{
    readonly int _n;
    readonly float[] _cos, _sin, _tr = new float[5], _ti = new float[5];

    public Fft(int n)
    {
        _n = n;
        int m = n;
        foreach (int p in new[] { 2, 3, 5 }) while (m % p == 0) m /= p;
        if (m != 1) throw new ArgumentException("size");
        _cos = new float[n];
        _sin = new float[n];
        for (int i = 0; i < n; i++) (_sin[i], _cos[i]) = ((float)Math.Sin(-2 * Math.PI * i / n), (float)Math.Cos(-2 * Math.PI * i / n));
    }

    public void Forward(float[] re, float[] im, float[] outRe, float[] outIm) => Step(_n, 1, re, im, 0, outRe, outIm, 0);

    /// <summary>Without the 1/n. Swapping the parts on both sides conjugates.</summary>
    public void Inverse(float[] re, float[] im, float[] outRe, float[] outIm) => Step(_n, 1, im, re, 0, outIm, outRe, 0);

    void Step(int n, int stride, float[] re, float[] im, int at, float[] or, float[] oi, int o)
    {
        if (n == 1) { or[o] = re[at]; oi[o] = im[at]; return; }
        int p = n % 4 == 0 ? 4 : n % 2 == 0 ? 2 : n % 3 == 0 ? 3 : 5, m = n / p;
        for (int k = 0; k < p; k++) Step(m, stride * p, re, im, at + k * stride, or, oi, o + k * m);
        for (int j = 0; j < m; j++)
        {
            for (int k = 0; k < p; k++)
            {
                int i = o + k * m + j, w = k * j * stride;
                float c = _cos[w], s = _sin[w];
                _tr[k] = or[i] * c - oi[i] * s;
                _ti[k] = or[i] * s + oi[i] * c;
            }
            if (p == 4)
            {
                float ar = _tr[0] + _tr[2], ai = _ti[0] + _ti[2], br = _tr[0] - _tr[2], bi = _ti[0] - _ti[2];
                float cr = _tr[1] + _tr[3], ci = _ti[1] + _ti[3], dr = _tr[1] - _tr[3], di = _ti[1] - _ti[3];
                int i = o + j;
                or[i] = ar + cr; oi[i] = ai + ci;
                or[i + m] = br + di; oi[i + m] = bi - dr;
                or[i + 2 * m] = ar - cr; oi[i + 2 * m] = ai - ci;
                or[i + 3 * m] = br - di; oi[i + 3 * m] = bi + dr;
                continue;
            }
            for (int q = 0; q < p; q++)
            {
                float sr = _tr[0], si = _ti[0];
                for (int k = 1; k < p; k++)
                {
                    int w = q * k % p * (_n / p);
                    sr += _tr[k] * _cos[w] - _ti[k] * _sin[w];
                    si += _tr[k] * _sin[w] + _ti[k] * _cos[w];
                }
                or[o + q * m + j] = sr;
                oi[o + q * m + j] = si;
            }
        }
    }
}
