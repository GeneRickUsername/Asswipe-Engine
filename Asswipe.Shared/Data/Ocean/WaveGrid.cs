using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Shared.Data.Ocean;

/// <summary>
/// The larger waves of a sea on a grid, worked out by the CPU for all that floats. Asking it is cheap however many things ask. It has the waves at two times a moment
/// apart and goes from one to the other, while another thread works out the one after them. The ripples of the last cascade are left out: they are too small to matter to a camera or a boat.
/// </summary>
public sealed class WaveGrid
{
    public const int Cascades = WaveSpectrum.Cascades - 1;
    /// <summary>Points along a side of a tile. The cascades that count have no waves that need more.</summary>
    public const int Size = 128;
    /// <summary>Seconds between two times that are worked out.</summary>
    public const double Step = 0.05;

    /// <summary>x and z the shift along the tile's axes, y the height (m).</summary>
    private sealed class Moment
    {
        public long At = long.MinValue;
        public readonly Vector3[] Points = new Vector3[Cascades * Size * Size];
    }

    private readonly record struct Wave(int Index, Vector4 Amplitude, Vector2 Way, float Speed);

    /// <summary>For each cascade the waves that aren't nothing.</summary>
    private readonly Wave[][] _waves = new Wave[Cascades][];
    /// <summary>Two grids of complex numbers, that <see cref="Make"/> works in: the real parts and the imaginary ones.</summary>
    private readonly float[] _firstRe = new float[Size * Size], _firstIm = new float[Size * Size], _secondRe = new float[Size * Size], _secondIm = new float[Size * Size];
    private readonly Vector2[] _turns = new Vector2[Size / 2];
    private Moment _from = new(), _to = new(), _next = new();
    /// <summary>Works out <see cref="_next"/>. Nothing else may touch that, or the grids it works in, until it is done.</summary>
    private Task _ahead = Task.CompletedTask;
    private float _share;

    public WaveSpectrum Spectrum { get; }
    /// <summary>How often someone needed waves of another time, for tests and tuning. Nobody should where there is no water.</summary>
    public int Moves { get; private set; }

    public WaveGrid(WaveSpectrum spectrum)
    {
        Spectrum = spectrum;
        for (int i = 0; i < _turns.Length; i++) _turns[i] = new Vector2(MathF.Cos(MathF.Tau * i / Size), MathF.Sin(MathF.Tau * i / Size));
        for (int cascade = 0; cascade < Cascades; cascade++)
        {
            var waves = new List<Wave>();
            for (int row = 0; row < WaveSpectrum.Size; row++)
            for (int column = 0; column < WaveSpectrum.Size; column++)
            {
                int i = (cascade * WaveSpectrum.Size + row) * WaveSpectrum.Size + column;
                int y = row < WaveSpectrum.Size / 2 ? row : row - WaveSpectrum.Size, x = column < WaveSpectrum.Size / 2 ? column : column - WaveSpectrum.Size;
                if (spectrum.Amplitudes[i] == Vector4.Zero || Math.Max(Math.Abs(x), Math.Abs(y)) >= Size / 2) continue;
                var wave = spectrum.Waves[i];
                waves.Add(new Wave((y & Size - 1) * Size + (x & Size - 1), spectrum.Amplitudes[i], Vector2.Normalize(new Vector2(wave.X, wave.Y)), wave.Z));
            }
            _waves[cascade] = waves.ToArray();
        }
    }

    /// <summary>Goes to a time (s). As long as time goes on evenly this costs nothing. After a jump it waits for the waves of then.</summary>
    public void MoveTo(double time)
    {
        long at = (long)Math.Floor(time / Step);
        _share = (float)(time / Step - at);
        if (_from.At == at && _to.At == at + 1) return;
        Moves++;
        _ahead.GetAwaiter().GetResult();
        // The shared clock may go back a little.
        if (_from.At == at + 1) (_from, _to) = (_to, _from);
        Bring(ref _from, at);
        Bring(ref _to, at + 1);
        if (_next.At == at + 2) return;
        var next = _next;
        _ahead = Task.Run(() => Make(next, at + 2));
    }

    /// <summary>Has one of the two moments be the one at a time: another that already is, or it is worked out.</summary>
    private void Bring(ref Moment moment, long at)
    {
        if (moment.At == at) return;
        if (_to.At == at) (moment, _to) = (_to, moment);
        else if (_next.At == at) (moment, _next) = (_next, moment);
        else Make(moment, at);
    }

    /// <summary>One cascade at a point of its tile (m): how far the water went, and how fast it goes there. x and z are along the tile's axes, y up.</summary>
    public (Vector3 Shift, Vector3 Speed) At(int cascade, Vector2 place)
    {
        var at = place / Spectrum.Tile(cascade) * Size;
        float left = MathF.Floor(at.X), top = MathF.Floor(at.Y);
        int x = (int)left & Size - 1, y = (int)top & Size - 1, right = x + 1 & Size - 1, below = y + 1 & Size - 1, start = cascade * Size * Size;
        float fx = at.X - left, fy = at.Y - top;
        Vector3 In(Vector3[] points) => Vector3.Lerp(Vector3.Lerp(points[start + y * Size + x], points[start + y * Size + right], fx), Vector3.Lerp(points[start + below * Size + x], points[start + below * Size + right], fx), fy);
        Vector3 before = In(_from.Points), after = In(_to.Points);
        return (Vector3.Lerp(before, after, _share), (after - before) / (float)Step);
    }

    private void Make(Moment to, long at)
    {
        double time = at * Step % WaveSpectrum.Period;
        for (int cascade = 0; cascade < Cascades; cascade++)
        {
            Array.Clear(_firstRe);
            Array.Clear(_firstIm);
            Array.Clear(_secondRe);
            Array.Clear(_secondIm);
            foreach (ref readonly var wave in _waves[cascade].AsSpan())
            {
                var (sin, cos) = MathF.SinCos((float)(wave.Speed * time % Math.Tau));
                var a = wave.Amplitude;
                float re = (a.X + a.Z) * cos + (a.Y - a.W) * sin, im = (a.Y + a.W) * cos + (a.Z - a.X) * sin;
                // As in ocean_fft.comp: every complex number carries two real results.
                _firstRe[wave.Index] = -im * wave.Way.X - im;
                _firstIm[wave.Index] = re * wave.Way.X + re;
                _secondRe[wave.Index] = -im * wave.Way.Y;
                _secondIm[wave.Index] = re * wave.Way.Y;
            }
            Transform(_firstRe, _firstIm);
            Transform(_secondRe, _secondIm);
            int start = cascade * Size * Size;
            for (int i = 0; i < Size * Size; i++) to.Points[start + i] = new Vector3(_firstRe[i], _firstIm[i], _secondRe[i]);
        }
        to.At = at;
    }

    /// <summary>An inverse FFT along both sides, without the division.</summary>
    private void Transform(float[] re, float[] im)
    {
        for (int side = 0; side < 2; side++)
        {
            Columns(re, im);
            Turn(re);
            Turn(im);
        }
    }

    /// <summary>Swaps rows and columns.</summary>
    private static void Turn(float[] grid)
    {
        for (int row = 0; row < Size; row++)
        for (int column = row + 1; column < Size; column++) (grid[row * Size + column], grid[column * Size + row]) = (grid[column * Size + row], grid[row * Size + column]);
    }

    /// <summary>Transforms every column. It takes whole rows at a time, so that the processor can do many columns at once.</summary>
    private void Columns(float[] re, float[] im)
    {
        for (int i = 1, j = 0; i < Size; i++)
        {
            int bit = Size >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i >= j) continue;
            Swap(re, i, j);
            Swap(im, i, j);
        }
        for (int half = 1; half < Size; half *= 2)
        for (int i = 0; i < half; i++)
        {
            var turn = _turns[i * (Size / 2 / half)];
            for (int start = i; start < Size; start += half * 2) Butterfly(Rows(re, start), Rows(im, start), Rows(re, start + half), Rows(im, start + half), turn);
        }
    }

    private static Span<Vector<float>> Rows(float[] grid, int row) => MemoryMarshal.Cast<float, Vector<float>>(grid.AsSpan(row * Size, Size));

    private static void Swap(float[] grid, int one, int other)
    {
        Span<float> a = grid.AsSpan(one * Size, Size), b = grid.AsSpan(other * Size, Size), kept = stackalloc float[Size];
        a.CopyTo(kept);
        b.CopyTo(a);
        kept.CopyTo(b);
    }

    private static void Butterfly(Span<Vector<float>> lowRe, Span<Vector<float>> lowIm, Span<Vector<float>> highRe, Span<Vector<float>> highIm, Vector2 turn)
    {
        Vector<float> cos = new(turn.X), sin = new(turn.Y);
        for (int i = 0; i < lowRe.Length; i++)
        {
            Vector<float> re = highRe[i] * cos - highIm[i] * sin, im = highRe[i] * sin + highIm[i] * cos, beforeRe = lowRe[i], beforeIm = lowIm[i];
            (lowRe[i], lowIm[i]) = (beforeRe + re, beforeIm + im);
            (highRe[i], highIm[i]) = (beforeRe - re, beforeIm - im);
        }
    }
}
