using System.Numerics;

namespace Asswipe.Shared.Data.Ocean;

/// <summary>
/// The larger waves of a sea on a grid, worked out by the CPU for all that floats. Asking it is cheap however many things ask. It has the waves at two times a moment
/// apart and goes from one to the other. The ripples of the last cascade are left out: they are too small to matter to a camera or a boat.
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

    private readonly record struct Wave(int Cascade, int Index, Vector4 Amplitude, Vector2 Way, float Speed);

    private readonly List<Wave> _waves = [];
    private readonly Complex32[] _first = new Complex32[Size * Size], _second = new Complex32[Size * Size], _line = new Complex32[Size];
    private readonly Complex32[] _turns = new Complex32[Size / 2];
    private Moment _from = new(), _to = new();
    private float _share;

    public WaveSpectrum Spectrum { get; }

    private readonly record struct Complex32(float Re, float Im)
    {
        public static Complex32 operator +(Complex32 a, Complex32 b) => new(a.Re + b.Re, a.Im + b.Im);
        public static Complex32 operator -(Complex32 a, Complex32 b) => new(a.Re - b.Re, a.Im - b.Im);
        public static Complex32 operator *(Complex32 a, Complex32 b) => new(a.Re * b.Re - a.Im * b.Im, a.Re * b.Im + a.Im * b.Re);
    }

    public WaveGrid(WaveSpectrum spectrum)
    {
        Spectrum = spectrum;
        for (int i = 0; i < _turns.Length; i++) _turns[i] = new Complex32(MathF.Cos(MathF.Tau * i / Size), MathF.Sin(MathF.Tau * i / Size));
        for (int cascade = 0; cascade < Cascades; cascade++)
        for (int row = 0; row < WaveSpectrum.Size; row++)
        for (int column = 0; column < WaveSpectrum.Size; column++)
        {
            int i = (cascade * WaveSpectrum.Size + row) * WaveSpectrum.Size + column;
            int y = row < WaveSpectrum.Size / 2 ? row : row - WaveSpectrum.Size, x = column < WaveSpectrum.Size / 2 ? column : column - WaveSpectrum.Size;
            if (spectrum.Amplitudes[i] == Vector4.Zero || Math.Max(Math.Abs(x), Math.Abs(y)) >= Size / 2) continue;
            var wave = spectrum.Waves[i];
            _waves.Add(new Wave(cascade, (y & Size - 1) * Size + (x & Size - 1), spectrum.Amplitudes[i], Vector2.Normalize(new Vector2(wave.X, wave.Y)), wave.Z));
        }
    }

    /// <summary>Goes to a time (s). It costs something only when a new moment has to be worked out.</summary>
    public void MoveTo(double time)
    {
        long at = (long)Math.Floor(time / Step);
        _share = (float)(time / Step - at);
        if (_to.At == at) (_from, _to) = (_to, _from);
        if (_from.At != at) Make(_from, at);
        if (_to.At != at + 1) Make(_to, at + 1);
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
        to.At = at;
        double time = at * Step % WaveSpectrum.Period;
        for (int cascade = 0; cascade < Cascades; cascade++)
        {
            Array.Clear(_first);
            Array.Clear(_second);
            foreach (var wave in _waves)
            {
                if (wave.Cascade != cascade) continue;
                var (sin, cos) = MathF.SinCos((float)(wave.Speed * time % Math.Tau));
                var a = wave.Amplitude;
                float re = (a.X + a.Z) * cos + (a.Y - a.W) * sin, im = (a.Y + a.W) * cos + (a.Z - a.X) * sin;
                // As in ocean_fft.comp: every complex number carries two real results.
                Complex32 x = new(-im * wave.Way.X, re * wave.Way.X);
                _first[wave.Index] = new Complex32(x.Re - im, x.Im + re);
                _second[wave.Index] = new Complex32(-im * wave.Way.Y, re * wave.Way.Y);
            }
            Transform(_first);
            Transform(_second);
            int start = cascade * Size * Size;
            for (int i = 0; i < Size * Size; i++) to.Points[start + i] = new Vector3(_first[i].Re, _first[i].Im, _second[i].Re);
        }
    }

    private void Transform(Complex32[] data)
    {
        for (int row = 0; row < Size; row++) Line(data.AsSpan(row * Size, Size));
        for (int column = 0; column < Size; column++)
        {
            for (int row = 0; row < Size; row++) _line[row] = data[row * Size + column];
            Line(_line);
            for (int row = 0; row < Size; row++) data[row * Size + column] = _line[row];
        }
    }

    /// <summary>An inverse FFT without the division.</summary>
    private void Line(Span<Complex32> line)
    {
        for (int i = 1, j = 0; i < Size; i++)
        {
            int bit = Size >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (line[i], line[j]) = (line[j], line[i]);
        }
        for (int half = 1; half < Size; half *= 2)
        for (int start = 0; start < Size; start += half * 2)
        for (int i = 0; i < half; i++)
        {
            Complex32 low = line[start + i], high = line[start + i + half] * _turns[i * (Size / 2 / half)];
            (line[start + i], line[start + i + half]) = (low + high, low - high);
        }
    }
}
