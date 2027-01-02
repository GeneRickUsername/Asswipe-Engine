using System.Numerics;
using Asswipe.Shared.Prototypes.Nature;

namespace Asswipe.Shared.Nature;

/// <summary>
/// Grows a plant from its design. The same design and seed always make the same plant, and every part of it throws its own dice, so
/// that changing the leaves leaves the trunk as it is.
/// </summary>
public sealed class PlantGrower
{
    private const float Degrees = MathF.PI / 180f, GoldenAngle = 2.39996f;
    private const int StemSides = 9, ThinSides = 5, TwigSides = 4, RootSides = 6;
    /// <summary>Parts of a plant that dice are thrown for.</summary>
    private enum Part { Trunk = 1, Root, Branch, Leaf, Vine, Bloom }

    private readonly PlantDesignPrototype _design;
    private readonly PlantPiece _leaf, _petal;
    private readonly GrownPlant _plant = new();
    private readonly List<Vector3> _anchors = [];

    private PlantGrower(PlantDesignPrototype design, PlantPiece? leaf, PlantPiece? petal) =>
        (_design, _leaf, _petal) = (design, leaf ?? (design.Kind is PlantKind.Palm or PlantKind.Flower ? PlantPiece.Plain : PlantPiece.Small), petal ?? PlantPiece.Small);

    /// <param name="leaf">What the leaves are made of. Null: a plain one that the shape is painted on.</param>
    public static GrownPlant Grow(PlantDesignPrototype design, PlantPiece? leaf = null, PlantPiece? petal = null)
    {
        var grower = new PlantGrower(design, leaf, petal);
        switch (design.Kind)
        {
            case PlantKind.Palm: grower.Palm(); break;
            case PlantKind.Tree: grower.Tree(); break;
            case PlantKind.Vine: grower.Vines(); break;
            case PlantKind.Bush: grower.Bush(); break;
            case PlantKind.Flower: grower.Flowers(); break;
        }
        grower._plant.Shade(design.Kind is PlantKind.Tree or PlantKind.Bush ? 0.5f : 0.75f);
        return grower._plant;
    }

    private Random Dice(Part part, int index = 0) => new(HashCode(_design.Seed, (int)part, index));

    /// <summary>Not <see cref="System.HashCode"/>, which differs each time the game starts.</summary>
    private static int HashCode(int seed, int part, int index)
    {
        uint h = (uint)seed * 2654435761u ^ (uint)part * 2246822519u ^ (uint)index * 3266489917u;
        h = (h ^ h >> 15) * 2246822519u;
        return (int)((h ^ h >> 13) & 0x7FFFFFFF);
    }

    private static float Between(Random dice, float low, float high) => low + (high - low) * dice.NextSingle();
    private static Vector3 Flat(float angle) => new(MathF.Cos(angle), 0f, MathF.Sin(angle));
    private static Vector3 Lean(float heading, float fromUp) => Flat(heading) * MathF.Sin(fromUp) + Vector3.UnitY * MathF.Cos(fromUp);

    private float Sway(Vector3 at)
    {
        float up = Math.Clamp(at.Y / MathF.Max(0.1f, _design.Height), 0f, 1f);
        return up * up;
    }

    // ---- Trees and palms --------------------------------------------------------------------------------

    private (Vector3[] Line, float[] Radii) Trunk(float flare, float top)
    {
        const int Points = 14;
        var dice = Dice(Part.Trunk);
        var (way, wave) = (Flat(dice.NextSingle() * MathF.Tau), dice.NextSingle() * MathF.Tau);
        var aside = Vector3.Cross(Vector3.UnitY, way);
        var (line, radii) = (new Vector3[Points], new float[Points]);
        for (int i = 0; i < Points; i++)
        {
            // Closer together at the foot, where the trunk gets wider.
            float s = MathF.Pow(i / (Points - 1f), 1.5f), crook = _design.Crook * _design.StemRadius * 2f * s;
            line[i] = Vector3.UnitY * (_design.Height * s) + way * (_design.Bend * _design.Height * s * s + crook * MathF.Sin(s * 7f + wave)) + aside * (crook * MathF.Sin(s * 9f + wave * 2f));
            radii[i] = _design.StemRadius * (1f - (1f - top) * s + flare * MathF.Exp(-s * 14f));
        }
        line[0] -= Vector3.UnitY * _design.StemRadius;
        _plant.Stems.Tube(line, radii, StemSides + 3, 2f, Sway);
        _plant.StemCount++;
        return (line, radii);
    }

    private void Palm()
    {
        var (line, radii) = Trunk(0.55f, 0.65f);
        RootsOf(line);
        var (top, axis) = (line[^1], PlantMesh.Direction(line, line.Length - 1));
        var lean = Quaternion.Normalize(new Quaternion(Vector3.Cross(Vector3.UnitY, axis), 1f + axis.Y));
        int count = Math.Max(0, _design.Leaves);
        for (int i = 0; i < count; i++)
        {
            var dice = Dice(Part.Leaf, i);
            // The youngest stand up in the middle and the oldest hang down.
            float age = (i + 0.5f) / count, heading = i * GoldenAngle + Between(dice, -0.2f, 0.2f);
            var along = Vector3.Transform(Lean(heading, (12f + 88f * MathF.Pow(age, 0.8f)) * Degrees), lean);
            Leaf(top + along * radii[^1] * 0.5f, along, Between(dice, 0.85f, 1.1f) * (0.72f + 0.28f * MathF.Sin(age * MathF.PI)), Between(dice, 0.8f, 1.2f) * (0.6f + 0.6f * age), dice);
            if (i % 2 == 0) _anchors.Add(top + along * (_design.LeafLength * 0.18f));
        }
        BloomsAt([.. Enumerable.Range(0, Math.Max(1, _design.Blooms)).Select(i => (top, Lean(i * GoldenAngle + 1f, 75f * Degrees)))], _design.LeafLength * 0.12f);
        VinesOn(line, radii);
    }

    private void Tree()
    {
        var (line, radii) = Trunk(0.8f, 0.35f);
        RootsOf(line);
        var ends = new List<(Vector3 At, Vector3 Way)>();
        int count = Math.Max(0, _design.Branches);
        for (int i = 0; i < count; i++)
        {
            var dice = Dice(Part.Branch, i);
            float s = count == 1 ? 1f : _design.BranchStart + (1f - _design.BranchStart) * (i / (count - 1f));
            var (from, radius) = On(line, radii, s * 0.98f);
            // The higher ones stand up more, which makes the crown round.
            float fromUp = _design.BranchAngle * Degrees * Between(dice, 0.85f, 1.15f) * (1.1f - 0.45f * i / count);
            Branch(from, Lean(i * GoldenAngle + Between(dice, -0.3f, 0.3f), fromUp), _design.BranchLength * Between(dice, 0.8f, 1.15f), radius * 0.6f, _design.Splits, ends, dice);
        }
        if (count == 0) ends.Add((line[^1], Vector3.UnitY));
        int leaf = 0;
        foreach (var (at, way) in ends) Clump(at, way, ref leaf);
        BloomsAt(ends, _design.LeafLength * 0.7f);
        VinesOn(line, radii);
    }

    private void Branch(Vector3 from, Vector3 way, float length, float radius, int splits, List<(Vector3, Vector3)> ends, Random dice)
    {
        const int Points = 7;
        var (line, radii) = (new Vector3[Points], new float[Points]);
        float crook = _design.Crook;
        var (at, heading) = (from, way);
        for (int i = 0; i < Points; i++)
        {
            (line[i], radii[i]) = (at, MathF.Max(0.006f, radius * (1f - 0.6f * i / (Points - 1f))));
            heading = Vector3.Normalize(heading + new Vector3(Between(dice, -crook, crook), 0.1f + Between(dice, -crook, crook) * 0.5f, Between(dice, -crook, crook)));
            at += heading * (length / (Points - 1));
        }
        _plant.Stems.Tube(line, radii, ThinSides, 1f, Sway);
        _plant.StemCount++;
        _anchors.Add(line[Points / 2]);
        _anchors.Add(line[^2]);
        ends.Add((line[^1], heading));
        if (splits <= 0) return;
        float turn = dice.NextSingle() * MathF.Tau;
        for (int i = 0; i < 2; i++)
        {
            int on = 3 + i;
            var (along, side) = (PlantMesh.Direction(line, on), Vector3.Zero);
            var (sin, cos) = MathF.SinCos(turn + i * MathF.PI + Between(dice, -0.4f, 0.4f));
            side = PlantMesh.Across(along);
            side = side * cos + Vector3.Cross(along, side) * sin;
            Branch(line[on], Vector3.Normalize(along + side * 0.9f), length * 0.62f, radii[on] * 0.75f, splits - 1, ends, dice);
        }
    }

    private void RootsOf(Vector3[] trunk)
    {
        float r = _design.StemRadius;
        for (int i = 0; i < _design.Roots; i++)
        {
            var dice = Dice(Part.Root, i);
            float heading = MathF.Tau * (i + Between(dice, -0.25f, 0.25f)) / _design.Roots, reach = _design.RootReach * r * Between(dice, 0.75f, 1.2f), turn = Between(dice, -0.5f, 0.5f);
            const int Points = 9;
            var (line, radii) = (new Vector3[Points], new float[Points]);
            for (int k = 0; k < Points; k++)
            {
                // Down the side of the trunk, out over the ground and into it.
                float s = k / (Points - 1f), high = 2.1f * r * MathF.Pow(1f - s, 2.2f) + 0.15f * r - 0.9f * r * s * s * s;
                line[k] = Flat(heading + turn * s * s) * (r * 0.45f + reach * s) + Vector3.UnitY * high;
                radii[k] = r * (0.7f - 0.52f * MathF.Sqrt(s));
            }
            _plant.Stems.Tube(line, radii, RootSides, 1f, _ => 0f);
            _plant.StemCount++;
        }
    }

    private static (Vector3 At, float Radius) On(Vector3[] line, float[] radii, float share)
    {
        // By height, since the points aren't evenly apart.
        float high = line[^1].Y * share;
        int i = 0;
        while (i < line.Length - 2 && line[i + 1].Y < high) i++;
        float s = Math.Clamp((high - line[i].Y) / MathF.Max(1e-4f, line[i + 1].Y - line[i].Y), 0f, 1f);
        return (Vector3.Lerp(line[i], line[i + 1], s), radii[i] + (radii[i + 1] - radii[i]) * s);
    }

    // ---- Vines ------------------------------------------------------------------------------------------

    private void VinesOn(Vector3[] trunk, float[] radii)
    {
        float thick = MathF.Max(0.012f, _design.StemRadius * 0.11f), leaf = MathF.Min(1f, 0.22f / MathF.Max(0.05f, _design.LeafLength));
        for (int i = 0; i < _design.WrappingVines; i++)
        {
            var dice = Dice(Part.Vine, i);
            const int Points = 48;
            float turns = Between(dice, 2f, 3.5f) * (dice.Next(2) == 0 ? 1f : -1f), first = dice.NextSingle() * MathF.Tau, top = Between(dice, 0.65f, 0.92f);
            var line = new Vector3[Points];
            for (int k = 0; k < Points; k++)
            {
                float s = k / (Points - 1f);
                var (at, radius) = On(trunk, radii, s * top);
                line[k] = at + Flat(first + turns * MathF.Tau * s) * (radius + thick * 0.5f);
            }
            Vine(line, thick, _plant.Vines, leaf, 9, dice);
        }
        for (int i = 0; i < _design.HangingVines && _anchors.Count > 0; i++)
        {
            var dice = Dice(Part.Vine, 1000 + i);
            var from = _anchors[dice.Next(_anchors.Count)];
            const int Points = 16;
            float length = MathF.Min(from.Y - 0.3f, _design.Height * Between(dice, 0.3f, 0.75f)), wave = dice.NextSingle() * MathF.Tau;
            if (length < 0.3f) continue;
            var (way, line) = (Flat(wave), new Vector3[Points]);
            for (int k = 0; k < Points; k++)
            {
                float s = k / (Points - 1f), curl = MathF.Max(0f, s - 0.85f) * 6f;
                line[k] = from + Vector3.UnitY * (-length * s + curl * curl * 0.12f) + way * (0.1f * length * MathF.Sin(s * 4f + wave) * s + curl * 0.12f);
            }
            Vine(line, thick, _plant.Vines, leaf, 7, dice);
        }
    }

    /// <summary>A long thin stem with leaves on it.</summary>
    private void Vine(Vector3[] line, float thick, PlantMesh mesh, float leafSize, int leaves, Random dice)
    {
        mesh.Tube(line, [.. line.Select((_, i) => thick * (1f - 0.65f * i / (line.Length - 1f)))], ThinSides, 1f, Sway);
        _plant.StemCount++;
        LeavesAlong(line, 0.1f, 0.95f, leaves, leafSize, dice);
    }

    private void Vines()
    {
        int count = Math.Max(1, _design.Stems);
        var tips = new List<(Vector3, Vector3)>();
        for (int i = 0; i < count; i++)
        {
            var dice = Dice(Part.Vine, i);
            const int Points = 36;
            float heading = i * GoldenAngle + Between(dice, -0.4f, 0.4f), size = Between(dice, 0.65f, 1.1f);
            float turned = (90f - _design.Spread * Between(dice, 0.5f, 1.2f)) * Degrees, step = _design.Height * size * 1.35f / Points, wave = dice.NextSingle() * MathF.Tau;
            var (out_, aside) = (Flat(heading), Vector3.Cross(Flat(heading), Vector3.UnitY));
            float way = dice.Next(3) == 0 ? 1f : -1f;
            var at = Flat(heading) * (_design.StemRadius * 2.5f * MathF.Sqrt(i)) - Vector3.UnitY * 0.05f;
            var line = new Vector3[Points];
            for (int k = 0; k < Points; k++)
            {
                float s = k / (Points - 1f), curl = MathF.Max(0f, (s - 0.5f) * 2f);
                line[k] = at;
                // It wanders at first, then turns ever tighter.
                turned += (_design.Crook * 2.2f * MathF.Cos(s * 11f + wave) * (1f - curl) + way * _design.Curl * MathF.Tau * 2f * curl * 2f) / Points;
                float stride = step * (1f - 0.72f * curl);
                at += (out_ * MathF.Cos(turned) + Vector3.UnitY * MathF.Sin(turned)) * stride + aside * (stride * (0.35f * MathF.Sin(s * 5f + wave) * (1f - curl) + 0.16f * curl));
                if (at.Y < _design.StemRadius && k > 2) at.Y = _design.StemRadius;
            }
            Vine(line, _design.StemRadius, _plant.Stems, 1f, _design.Leaves, dice);
            tips.Add((line[Points * 2 / 5], Vector3.Normalize(aside * way + Vector3.UnitY * 0.8f + out_ * 0.4f)));
            tips.Add((line[Points / 5], Vector3.Normalize(-aside * way + Vector3.UnitY * 0.8f + out_ * 0.3f)));
        }
        // Blooms stand on short stalks of their own.
        BloomsAt([.. tips.Where((_, i) => i % 2 == 0), .. tips.Where((_, i) => i % 2 == 1)], _design.BloomSize * 1.2f);
    }

    // ---- Bushes and flowers -----------------------------------------------------------------------------

    private Vector3[] Shoot(int i, int count, Random dice)
    {
        const int Points = 9;
        float heading = i * GoldenAngle + Between(dice, -0.3f, 0.3f), out_ = count == 1 ? 0f : MathF.Sqrt((i + 0.5f) / count);
        float lean = _design.Spread * Degrees * out_, length = _design.Height * (1f - 0.25f * out_) * Between(dice, 0.8f, 1.1f);
        var line = new Vector3[Points];
        var at = Flat(heading) * (_design.StemRadius * 3f * out_) - Vector3.UnitY * 0.03f;
        float crook = _design.Crook * 0.5f;
        for (int k = 0; k < Points; k++)
        {
            line[k] = at;
            float s = k / (Points - 1f);
            heading += Between(dice, -crook, crook);
            at += Lean(heading, lean + _design.Bend * 1.6f * s) * (length / (Points - 1));
        }
        return line;
    }

    private void Bush()
    {
        int count = Math.Max(1, _design.Stems);
        var tips = new List<(Vector3, Vector3)>();
        for (int i = 0; i < count; i++)
        {
            var dice = Dice(Part.Trunk, i);
            var line = Shoot(i, count, dice);
            _plant.Stems.Tube(line, [.. line.Select((_, k) => _design.StemRadius * (1f - 0.08f * k))], TwigSides, 1f, Sway);
            _plant.StemCount++;
            LeavesAlong(line, 0.22f, 1f, _design.Leaves, 1f, Dice(Part.Leaf, i));
            tips.Add((line[^1], PlantMesh.Direction(line, line.Length - 1)));
        }
        BloomsAt(tips, _design.LeafLength * 0.45f);
    }

    private void Flowers()
    {
        int count = Math.Max(1, _design.Stems);
        var tips = new List<(Vector3, Vector3)>();
        for (int i = 0; i < count; i++)
        {
            var line = Shoot(i, count, Dice(Part.Trunk, i));
            _plant.Stems.Tube(line, [.. line.Select((_, k) => _design.StemRadius * (1f - 0.05f * k))], ThinSides, 1f, Sway);
            _plant.StemCount++;
            tips.Add((line[^1], PlantMesh.Direction(line, line.Length - 1)));
        }
        // The leaves stand around the foot.
        for (int i = 0; i < _design.Leaves; i++)
        {
            var dice = Dice(Part.Leaf, i);
            var along = Lean(i * GoldenAngle, Between(dice, 25f, 65f) * Degrees);
            Leaf(along * (_design.StemRadius * 2f), along, Between(dice, 0.7f, 1.1f), 1f, dice);
        }
        BloomsAt(tips, 0f);
    }

    // ---- Leaves and blooms ------------------------------------------------------------------------------

    private void Leaf(Vector3 foot, Vector3 along, float size, float droop, Random dice)
    {
        // The upper side is up, whichever way the leaf points, with a little roll.
        var side = Vector3.Cross(along, Vector3.UnitY);
        side = side.LengthSquared() > 1e-4f ? Vector3.Normalize(side) : Flat(dice.NextSingle() * MathF.Tau);
        var face = Vector3.Cross(side, along);
        face = Vector3.Normalize(face + side * Between(dice, -0.3f, 0.3f));
        _plant.Leaves.Stick(_leaf, foot, along, face, _design.LeafLength * size, _design.LeafWidth * size, _design.Droop * droop * Degrees, _design.Fold, Sway(foot), 1f);
        _plant.LeafCount++;
    }

    /// <summary>A ball of leaves around the end of a branch.</summary>
    private void Clump(Vector3 at, Vector3 way, ref int index)
    {
        for (int i = 0; i < _design.Leaves; i++)
        {
            var dice = Dice(Part.Leaf, index++);
            float up = 1f - 1.5f * (i + 0.5f) / _design.Leaves, flat = MathF.Sqrt(MathF.Max(0f, 1f - up * up));
            var out_ = Vector3.Normalize(Flat(i * GoldenAngle + Between(dice, -0.4f, 0.4f)) * flat + Vector3.UnitY * up + way * 0.35f);
            Leaf(at - way * (_design.LeafLength * 0.5f * dice.NextSingle()), out_, Between(dice, 0.75f, 1.15f), Between(dice, 0.7f, 1.3f), dice);
        }
    }

    private void LeavesAlong(Vector3[] line, float from, float to, int count, float size, Random dice)
    {
        for (int i = 0; i < count; i++)
        {
            float s = (from + (to - from) * (i + 0.5f) / count) * (line.Length - 1);
            int k = Math.Min((int)s, line.Length - 2);
            var (at, along) = (Vector3.Lerp(line[k], line[k + 1], s - k), PlantMesh.Direction(line, k));
            var side = PlantMesh.Across(along);
            var (sin, cos) = MathF.SinCos(i * GoldenAngle + Between(dice, -0.4f, 0.4f));
            side = side * cos + Vector3.Cross(along, side) * sin;
            Leaf(at, Vector3.Normalize(side + along * 0.55f), size * Between(dice, 0.75f, 1.1f), Between(dice, 0.7f, 1.2f), dice);
        }
    }

    /// <summary>Puts as many blooms as the design has on the places, each on a stalk.</summary>
    private void BloomsAt(List<(Vector3 At, Vector3 Way)> places, float stalk)
    {
        if (places.Count == 0) return;
        for (int i = 0; i < _design.Blooms; i++)
        {
            var dice = Dice(Part.Bloom, i);
            var (at, way) = places[i * Math.Max(1, places.Count / Math.Max(1, _design.Blooms)) % places.Count];
            // A second one on the same place goes another way.
            if (i >= places.Count) way = Vector3.Normalize(way + Flat(dice.NextSingle() * MathF.Tau) * 0.9f);
            if (stalk > 0f)
            {
                var end = at + way * stalk;
                float thick = MathF.Max(0.004f, MathF.Min(_design.StemRadius, _design.BloomSize * 0.1f));
                _plant.Vines.Tube([at, Vector3.Lerp(at, end, 0.5f) + Vector3.UnitY * stalk * 0.08f, end], [thick, thick * 0.9f, thick * 0.8f], ThinSides, 1f, Sway);
                at = end;
            }
            Bloom(at, way, _design.BloomSize * Between(dice, 0.8f, 1.1f), dice.NextSingle() * MathF.Tau);
        }
    }

    private void Bloom(Vector3 at, Vector3 way, float size, float turn)
    {
        float open = _design.Open * Degrees, sway = Sway(at);
        var side = PlantMesh.Across(way);
        var other = Vector3.Cross(way, side);
        for (int i = 0; i < _design.Petals; i++)
        {
            var (sin, cos) = MathF.SinCos(turn + MathF.Tau * i / _design.Petals);
            var (so, co) = MathF.SinCos(open * (i % 2 == 0 ? 1f : 0.85f));
            var out_ = side * cos + other * sin;
            // The upper side of a petal looks into the bloom, and the tips turn outward.
            _plant.Petals.Stick(_petal, at, way * co + out_ * so, way * so - out_ * co, size, size * _design.PetalWidth, open * 0.7f, 0.25f, sway, 0.3f);
        }
        _plant.Cores.Ball(at + way * (size * 0.1f), size * 0.13f, sway);
        _plant.BloomCount++;
    }
}
