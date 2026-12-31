using System.Numerics;

namespace Asswipe.Shared.Data.Ocean;

/// <param name="WindAngle">Which way the waves go in a tile, from its first axis (radians).</param>
/// <param name="Gravity">The pull at the surface (m/s²).</param>
/// <param name="Tiles">Widths of the three squares of waves (m), the largest first.</param>
public readonly record struct WaveSettings(float WindSpeed, float WindAngle, float Fetch, float Gravity, int Seed, Vector3 Tiles);

/// <summary>What a wave does to a point of the water.</summary>
/// <param name="Shift">How far it goes along the tile's axes, before <c>Choppiness</c> (m).</param>
/// <param name="Slope">How steep the surface is along the tile's axes.</param>
public readonly record struct WavePoint(float Height, Vector2 Shift, Vector2 Slope);

/// <summary>
/// The waves of a sea: how high each one is and how fast it goes, for wind over deep water (JONSWAP). There are three squares of waves
/// (cascades) that repeat, a large one with the swell down to one with ripples, and no wave is in two of them. The graphics card
/// adds them up with an FFT (ocean_fft.comp). It is the same on every machine for the same <see cref="WaveSettings"/>.
/// </summary>
public sealed class WaveSpectrum
{
    /// <summary>Waves along a side of a tile, and points the FFT gives.</summary>
    public const int Size = 256;
    public const int Cascades = 3;
    /// <summary>All waves are back where they began after this long (s), so that time stays small enough for floats.</summary>
    public const double Period = 1000;
    /// <summary>A tile leaves waves that fit less often than this into the next one to that one.</summary>
    private const float Handover = 6f;
    /// <summary>How much higher the peak of the JONSWAP spectrum is than that of a full-grown sea.</summary>
    private const float Peak = 3.3f;

    public WaveSettings Settings { get; }

    /// <summary>For each cascade, row (second axis) and column: the wave (xy) and the conjugate of the one that goes the other way (zw).</summary>
    public Vector4[] Amplitudes { get; } = new Vector4[Cascades * Size * Size];

    /// <summary>Radians per metre along both axes, and per second.</summary>
    public Vector3[] Waves { get; } = new Vector3[Cascades * Size * Size];

    /// <summary>For each cascade which waves aren't nothing.</summary>
    private readonly int[][] _real = new int[Cascades][];

    /// <summary>For each cascade the variance of the height (m²) and of the slope, and what waves it mostly has (radians per metre).</summary>
    public float[] HeightVariance { get; } = new float[Cascades];
    public float[] SlopeVariance { get; } = new float[Cascades];
    public float[] MainWave { get; } = new float[Cascades];

    /// <summary>The usual measure of a sea: about the mean of the highest third of its waves, from trough to crest (m).</summary>
    public float SignificantHeight => 4f * MathF.Sqrt(HeightVariance.Sum());

    public WaveSpectrum(in WaveSettings settings)
    {
        Settings = settings;
        for (int cascade = 0; cascade < Cascades; cascade++) Fill(cascade);
    }

    public float Tile(int cascade) => Settings.Tiles[cascade];

    private void Fill(int cascade)
    {
        float width = Tile(cascade), step = MathF.Tau / width;
        float from = cascade == 0 ? 0f : Handover * step, to = cascade == Cascades - 1 ? float.MaxValue : Handover * MathF.Tau / Tile(cascade + 1);
        var random = new Random(Settings.Seed * 31 + cascade);
        var along = new Vector2(MathF.Cos(Settings.WindAngle), MathF.Sin(Settings.WindAngle));
        var waves = new Vector2[Size * Size];
        int first = cascade * Size * Size;
        float weighted = 0f;
        for (int row = 0; row < Size; row++)
        for (int column = 0; column < Size; column++)
        {
            // Always drawn, so that a change of the wind doesn't reshuffle the sea.
            var chance = Gauss(random);
            // The one in the middle goes both ways at once and would not add up to real numbers.
            if (row == Size / 2 || column == Size / 2) continue;
            var wave = new Vector2(Signed(column), Signed(row)) * step;
            float number = wave.Length();
            float speed = MathF.Sqrt(Settings.Gravity * number);
            // In whole turns per period.
            speed = (float)(Math.Round(speed * Period / Math.Tau) * Math.Tau / Period);
            Waves[first + row * Size + column] = new Vector3(wave, speed);
            if (number <= 0f || number < from || number >= to) continue;
            float energy = Energy(wave, number, along) * step * step;
            waves[row * Size + column] = chance * MathF.Sqrt(energy) * 0.5f;
            HeightVariance[cascade] += energy;
            SlopeVariance[cascade] += energy * number * number;
            weighted += energy * number;
        }
        MainWave[cascade] = HeightVariance[cascade] > 0f ? weighted / HeightVariance[cascade] : step;
        for (int row = 0; row < Size; row++)
        for (int column = 0; column < Size; column++)
        {
            var back = waves[(Size - row) % Size * Size + (Size - column) % Size];
            Amplitudes[first + row * Size + column] = new Vector4(waves[row * Size + column], back.X, -back.Y);
        }
        _real[cascade] = Enumerable.Range(first, Size * Size).Where(i => Amplitudes[i] != Vector4.Zero).ToArray();
    }

    private static int Signed(int i) => i < Size / 2 ? i : i - Size;

    private static Vector2 Gauss(Random random)
    {
        float far = MathF.Sqrt(-2f * MathF.Log(1f - random.NextSingle())), turn = random.NextSingle() * MathF.Tau;
        return new Vector2(far * MathF.Cos(turn), far * MathF.Sin(turn));
    }

    /// <summary>Variance of the height per square of wave numbers (Hasselmann et al., 1973), going the wind's way.</summary>
    private float Energy(Vector2 wave, float number, Vector2 along)
    {
        float facing = Vector2.Dot(wave, along) / number, wind = MathF.Max(Settings.WindSpeed, 0.1f), gravity = Settings.Gravity;
        if (facing <= 0f) return 0f;
        float speed = MathF.Sqrt(gravity * number);
        float alpha = 0.076f * MathF.Pow(wind * wind / (Settings.Fetch * gravity), 0.22f), peak = 22f * MathF.Cbrt(gravity * gravity / (wind * Settings.Fetch));
        float off = (speed - peak) / ((speed <= peak ? 0.07f : 0.09f) * peak);
        float energy = alpha * gravity * gravity / MathF.Pow(speed, 5f) * MathF.Exp(-1.25f * MathF.Pow(peak / speed, 4f)) * MathF.Pow(Peak, MathF.Exp(-0.5f * off * off));
        // From per radian a second to per wave number, and spread over directions.
        return energy * (gravity / (2f * speed)) / number * (2f / MathF.PI) * facing * facing;
    }

    /// <summary>One cascade at a point of its tile (m), added up wave by wave. The graphics card has to agree with it. The last
    /// cascade has by far the most waves and is slow.</summary>
    public WavePoint At(int cascade, Vector2 place, double time)
    {
        float height = 0f;
        Vector2 shift = default, slope = default;
        foreach (int i in _real[cascade])
        {
            var amplitude = Amplitudes[i];
            var wave = new Vector2(Waves[i].X, Waves[i].Y);
            float turned = (float)(Waves[i].Z * (time % Period) % Math.Tau), phase = Vector2.Dot(wave, place);
            var (sin, cos) = MathF.SinCos(turned);
            // a e^-iwt + b e^iwt, and that times e^ikx.
            float re = amplitude.X * cos + amplitude.Y * sin + amplitude.Z * cos - amplitude.W * sin, im = amplitude.Y * cos - amplitude.X * sin + amplitude.W * cos + amplitude.Z * sin;
            (sin, cos) = MathF.SinCos(phase);
            float real = re * cos - im * sin, imaginary = re * sin + im * cos;
            height += real;
            shift -= wave / wave.Length() * imaginary;
            slope -= wave * imaginary;
        }
        return new WavePoint(height, shift, slope);
    }
}
