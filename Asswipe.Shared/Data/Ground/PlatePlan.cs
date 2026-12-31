using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Prototypes.Ground;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Ground;

/// <summary>
/// The plates of a planet: small cells spread evenly over it, each part of a plate. Plates grew outward from their first cell at
/// different speeds, so some are large and many are small. Each turns about an axis of its own, and where two push together
/// mountains rise.
/// </summary>
public sealed class PlatePlan
{
    /// <summary>What a place gets from its plates, as a share of the planet's height range.</summary>
    /// <param name="Height">From 0, the deepest, to about 1.</param>
    /// <param name="Rugged">How much of a mountain range it is, from 0 to 1.</param>
    public readonly record struct Crust(float Height, float Rugged);

    private const int Near = 24, Blocks = 48;

    private readonly Vector3[] _cells;
    private readonly int[] _plate;
    private readonly float[] _base;
    private readonly Vector3[] _spin;
    private readonly int[][] _near;
    private readonly float _spacing, _belt;
    private readonly GroundRulesPrototype _rules;
    private readonly float _sea;
    private readonly uint _seed;

    public PlatePlan(int plates, int cells, float seaLevel, double radius, int seed, GroundRulesPrototype rules)
    {
        (_rules, _sea, _seed) = (rules, seaLevel, (uint)seed);
        cells = Math.Max(cells, 24);
        plates = Math.Clamp(plates, 1, cells / 2);
        _spacing = MathF.Sqrt(4f * MathF.PI / cells);
        _belt = MathF.Min(rules.BeltShare, (float)(rules.BeltWidth / radius));
        _cells = new Vector3[cells];
        for (int i = 0; i < cells; i++)
        {
            double turn = i * Math.PI * (3 - Math.Sqrt(5)), y = 1 - (2.0 * i + 1) / cells, r = Math.Sqrt(Math.Max(0, 1 - y * y));
            _cells[i] = new Vector3((float)(r * Math.Cos(turn)), (float)y, (float)(r * Math.Sin(turn)));
        }

        var random = new Random(seed);
        _spin = new Vector3[plates];
        var speed = new float[plates];
        var level = new float[plates];
        for (int p = 0; p < plates; p++)
        {
            float y = 1f - 2f * random.NextSingle(), turn = MathF.Tau * random.NextSingle(), r = MathF.Sqrt(MathF.Max(0f, 1f - y * y));
            _spin[p] = new Vector3(r * MathF.Cos(turn), y, r * MathF.Sin(turn)) * (0.3f + 0.7f * random.NextSingle());
            speed[p] = 0.4f + 1.6f * random.NextSingle() * random.NextSingle();
            // From the bottom of the sea to highlands, whatever the sea level.
            level[p] = float.Lerp(seaLevel * 0.1f, seaLevel + (1f - seaLevel) * 0.55f, random.NextSingle());
        }
        _plate = Grow(plates, speed, random);
        _base = new float[cells];
        for (int i = 0; i < cells; i++) _base[i] = level[_plate[i]];
        _near = new int[CubeSphere.Sides * Blocks * Blocks][];
        Parallel.For(0, _near.Length, b =>
        {
            Vector3 middle = CubeSphere.Direction(b / (Blocks * Blocks), (b % Blocks + 0.5) * 2 / Blocks - 1, (b / Blocks % Blocks + 0.5) * 2 / Blocks - 1).ToFloat();
            var (found, off) = (new int[Near], new float[Near]);
            Array.Fill(off, float.MaxValue);
            for (int i = 0; i < cells; i++)
            {
                float d = (_cells[i] - middle).LengthSquared();
                if (d >= off[Near - 1]) continue;
                int at = Near - 1;
                for (; at > 0 && off[at - 1] > d; at--) (off[at], found[at]) = (off[at - 1], found[at - 1]);
                (off[at], found[at]) = (d, i);
            }
            _near[b] = found;
        });
    }

    private int[] Grow(int plates, float[] speed, Random random)
    {
        var plate = new int[_cells.Length];
        Array.Fill(plate, -1);
        var edge = new PriorityQueue<(int Cell, int Plate), (double, int)>();
        for (int p = 0; p < plates; p++)
        {
            int first;
            do first = random.Next(_cells.Length); while (edge.UnorderedItems.Any(e => e.Element.Cell == first));
            edge.Enqueue((first, p), (0, p));
        }
        while (edge.TryDequeue(out var at, out var when))
        {
            if (plate[at.Cell] >= 0) continue;
            plate[at.Cell] = at.Plate;
            for (int i = 0; i < _cells.Length; i++)
            {
                float off = (_cells[i] - _cells[at.Cell]).Length();
                if (plate[i] < 0 && off < _spacing * 1.7f) edge.Enqueue((i, at.Plate), (when.Item1 + off / speed[at.Plate] * (0.6 + 0.8 * random.NextDouble()), i));
            }
        }
        return plate;
    }

    /// <summary>The crust in a direction.</summary>
    public Crust At(Vector3 direction)
    {
        var wide = direction.ToDouble();
        // Borders wander instead of running straight.
        Vector3 bend = new(GroundNoise.At(wide * 7.0, _seed ^ 0x51u), GroundNoise.At(wide * 7.0, _seed ^ 0x52u), GroundNoise.At(wide * 7.0, _seed ^ 0x53u));
        bend += new Vector3(GroundNoise.At(wide * 19.0, _seed ^ 0x54u), GroundNoise.At(wide * 19.0, _seed ^ 0x55u), GroundNoise.At(wide * 19.0, _seed ^ 0x56u)) * 0.35f;
        Vector3 at = Vector3.Normalize(direction + bend * (_spacing * 0.6f));

        var (side, x, y) = CubeSphere.Place(at.ToDouble());
        int Block(double v) => Math.Clamp((int)((v + 1) * 0.5 * Blocks), 0, Blocks - 1);
        var near = _near[(side * Blocks + Block(y)) * Blocks + Block(x)];

        // How much each cell counts: all of it in its middle, and shared over the borders.
        int own = near[0];
        float nearest = float.MaxValue;
        foreach (int i in near) if ((_cells[i] - at).LengthSquared() is var off && off < nearest) (nearest, own) = (off, i);
        nearest = MathF.Sqrt(nearest);
        float sum = 0f, height = 0f, rough = 0f, push = 0f;
        foreach (int i in near)
        {
            float past = (_cells[i] - at).Length() - nearest;
            float share = MathF.Max(0f, 1f - past / (_spacing * 0.9f));
            share *= share;
            sum += share;
            height += _base[i] * share;
        }
        height /= sum;

        // Where each plate near here lies, smoothly, so nothing jumps from one of its cells to the next.
        Vector3 Middle(int plate, out float edge)
        {
            Vector3 middle = Vector3.Zero;
            edge = float.MaxValue;
            foreach (int i in near)
            {
                if (_plate[i] != plate) continue;
                float off = (_cells[i] - at).Length();
                edge = MathF.Min(edge, off);
                middle += (_cells[i] - at) * MathF.Exp((nearest - off) * 4f / _spacing);
            }
            return middle;
        }
        int mine = _plate[own];
        Vector3 here = Middle(mine, out _);
        for (int n = 0; n < near.Length; n++)
        {
            int other = _plate[near[n]];
            bool known = other == mine;
            for (int k = 0; k < n && !known; k++) known = _plate[near[k]] == other;
            if (known) continue;
            Vector3 there = Middle(other, out float edge);
            // Half the difference is how far the border is.
            float share = 1f - (edge - nearest) * 0.5f / _belt;
            if (share <= 0f) continue;
            share = share * share * (3f - 2f * share);
            Vector3 toward = Vector3.Normalize(there - here + at * 1e-6f);
            push += Vector3.Dot(Vector3.Cross(_spin[mine] - _spin[other], at), toward) * share;
        }
        float land = Math.Clamp((height - _sea + 0.08f) / 0.16f, 0f, 1f);
        if (push > 0f)
        {
            height += push * (_rules.Uplift * land - _rules.Trench * (1f - land));
            rough = push * land;
        }
        else
        {
            height += push * (_rules.Rift * land - _rules.Rift * 0.6f * (1f - land));
            rough = -push * 0.4f;
        }

        // Highlands, basins and coasts that don't follow the plates.
        float relief = 0f, size = 1f;
        for (int octave = 0; octave < 5; octave++, size *= 0.5f) relief += GroundNoise.At(wide * (2.7 / size), _seed ^ (uint)(0x70 + octave)) * size;
        height += relief * _rules.PlateRelief;
        rough += MathF.Max(0f, relief) * 0.35f + MathF.Max(0f, height - _sea - 0.25f) * 0.8f;
        return new Crust(MathF.Max(0f, height), Math.Clamp(rough * 1.4f, 0f, 1f));
    }
}
