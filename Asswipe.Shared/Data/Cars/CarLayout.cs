using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Craft;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Prototypes.Cars;

namespace Asswipe.Shared.Data.Cars;

/// <summary>Physical layout, mass properties, wheels, tracks, and contact bounds of a continuous craft vehicle.</summary>
public sealed class CarLayout
{
    public readonly record struct Wheel(SpillCell Cell, Vector3 At, Vector3 Axis, bool Sprung, bool Driven, bool Steers);
    public readonly record struct Runner(SpillCell Cell, CarPart Part, Vector3 At, Vector3 Axis, bool Driven);

    public float Mass { get; private init; }
    public Vector3 Center { get; private init; }
    public Matrix4x4 InverseInertia { get; private init; }
    public IReadOnlyList<Wheel> Wheels { get; private init; } = [];
    public IReadOnlyList<Runner> Gear { get; private init; } = [];
    public int TankCount { get; private init; }
    public int Engines { get; private init; }
    public int DrivenWheels { get; private init; }
    public int DrivenTreads { get; private init; }
    public CardinalSide Forward { get; private init; }
    public Vector3 Min { get; private init; }
    public Vector3 Max { get; private init; }
    public IReadOnlyList<(Vector3 Min, Vector3 Max)> Boxes { get; private init; } = [];
    public IReadOnlyList<Vector3> Corners { get; private init; } = [];
    public IReadOnlyList<SpillCell> CornerCells { get; private init; } = [];

    public static CarLayout Lump(float mass, Vector3 center, Vector3 size, IReadOnlyList<Vector3> points)
    {
        Vector3 square = size * size, heavy = new Vector3(square.Y + square.Z, square.X + square.Z, square.X + square.Y) * (mass / 12f);
        return new CarLayout
        {
            Mass = mass, Center = center, InverseInertia = Matrix4x4.CreateScale(Vector3.One / Vector3.Max(heavy, new Vector3(1e-3f))), Forward = CardinalSide.North,
            Min = center - size * 0.5f, Max = center + size * 0.5f, Corners = points,
        };
    }

    public bool Carries(Vector3 feet, float beside) =>
        feet.X >= Min.X - beside && feet.X <= Max.X + beside &&
        feet.Z >= Min.Z - beside && feet.Z <= Max.Z + beside &&
        feet.Y >= Min.Y - 0.5f && feet.Y <= Max.Y + 4.0f;

    public bool Tops(Vector3 feet, float give)
    {
        foreach (var (min, max) in Boxes)
            if (feet.X > min.X && feet.X < max.X && feet.Z > min.Z && feet.Z < max.Z && feet.Y > max.Y - give) return true;
        return false;
    }

    /// <summary>Builds a <see cref="CarLayout"/> directly from a continuous <see cref="HullCageComponent"/> or <see cref="FrameGraphComponent"/> root entity.</summary>
    public static CarLayout OfCraft(Arch.Core.World world, Entity root, CardinalSide forward)
    {
        float mass = 400f;
        Vector3 center = Vector3.Zero;
        Vector3 min = new(-1.2f, -0.5f, -2.0f), max = new(1.2f, 1.4f, 2.0f);
        var boxes = new List<(Vector3 Min, Vector3 Max)>();

        if (root.IsAlive() && root.Has<HullCageComponent>())
        {
            ref var hc = ref root.Get<HullCageComponent>();
            var cage = CraftDesign.ResolveHull(ref hc);
            if (cage != null)
            {
                cage.ComputeMassProperties(out mass, out center, out min, out max);
                mass = MathF.Max(200f, mass);
                boxes.Add((min, max));
            }
        }
        else if (root.IsAlive() && root.Has<FrameGraphComponent>())
        {
            ref var fg = ref root.Get<FrameGraphComponent>();
            var graph = CraftDesign.ResolveFrame(ref fg);
            if (graph != null)
            {
                graph.ComputeMassProperties(out mass, out center);
                mass = MathF.Max(180f, mass);
                if (graph.Nodes.Count > 0)
                {
                    min = new(float.MaxValue); max = new(float.MinValue);
                    foreach (var n in graph.Nodes) { min = Vector3.Min(min, n.Position); max = Vector3.Max(max, n.Position); }
                    boxes.Add((min, max));
                }
            }
        }

        if (boxes.Count == 0) boxes.Add((min, max));

        // Gather nearby procedural tracks & wheels in the same craft frame
        var wheels = new List<Wheel>();
        var gear = new List<Runner>();
        if (root.IsAlive() && root.Has<TransformComponent>())
        {
            var rt = root.Get<TransformComponent>();
            var invRot = Quaternion.Inverse(rt.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(rt.Rotation) : Quaternion.Identity);
            float searchR = MathF.Max(8f, (max - min).Length());

            var wheelQ = new QueryDescription().WithAll<WheelAssemblyComponent, TransformComponent>();
            world.Query(in wheelQ, (Entity w, ref WheelAssemblyComponent wc, ref TransformComponent wt) =>
            {
                if ((wt.Position - rt.Position).Length > searchR) return;
                Vector3 local = Vector3.Transform((wt.Position - rt.Position).ToFloat(), invRot);
                Vector3 axis = local.X < 0f ? -Vector3.UnitX : Vector3.UnitX;
                wheels.Add(new Wheel(SpillCell.At(local), local, axis, Sprung: true, Driven: wc.Driven, Steers: wc.Steerable));
                min = Vector3.Min(min, local - new Vector3(0.3f, 0.1f, 0.3f));
                max = Vector3.Max(max, local + new Vector3(0.3f, 0.3f, 0.3f));
            });

            var trackQ = new QueryDescription().WithAll<TrackAssemblyComponent, TransformComponent>();
            world.Query(in trackQ, (Entity tr, ref TrackAssemblyComponent tc, ref TransformComponent tt) =>
            {
                if ((tt.Position - rt.Position).Length > searchR) return;
                Vector3 local = Vector3.Transform((tt.Position - rt.Position).ToFloat(), invRot);
                Vector3 axis = local.X < 0f ? -Vector3.UnitX : Vector3.UnitX;
                int stations = Math.Clamp(tc.RoadWheelCount, 2, 6);
                float halfLen = tc.Length * 0.42f;
                for (int i = 0; i < stations; i++)
                {
                    float z = float.Lerp(-halfLen, halfLen, stations == 1 ? 0.5f : (float)i / (stations - 1));
                    Vector3 pt = local + new Vector3(0f, 0f, z);
                    gear.Add(new Runner(SpillCell.At(pt), CarPart.Tread, pt, axis, Driven: true));
                    min = Vector3.Min(min, pt - new Vector3(0.3f, 0.1f, 0.3f));
                    max = Vector3.Max(max, pt + new Vector3(0.3f, 0.3f, 0.3f));
                }
            });
        }

        // Include powertrain + running gear mass so suspension stiffness & pitch/roll inertia match real vehicles
        mass = MathF.Max(750f, mass + wheels.Count * 55f + gear.Count * 80f);
        center = new Vector3(center.X, MathF.Min(center.Y, min.Y + 0.35f), center.Z);
        Vector3 size = Vector3.Max(max - min, new Vector3(1.2f, 0.8f, 1.8f));
        Vector3 sq = size * size;
        Vector3 inertia = Vector3.Max(new Vector3(sq.Y + sq.Z, sq.X + sq.Z, sq.X + sq.Y) * (mass / 12f), new Vector3(250f));

        // 8 hull contact corners
        var corners = new List<Vector3>(8);
        var cornerCells = new List<SpillCell>(8);
        for (int i = 0; i < 8; i++)
        {
            var c = new Vector3((i & 1) != 0 ? max.X : min.X, (i & 2) != 0 ? max.Y : min.Y, (i & 4) != 0 ? max.Z : min.Z);
            corners.Add(c);
            cornerCells.Add(SpillCell.At(c));
        }

        return new CarLayout
        {
            Mass = mass,
            Center = center,
            InverseInertia = Matrix4x4.CreateScale(Vector3.One / inertia),
            Wheels = wheels,
            Gear = gear,
            TankCount = 1,
            Engines = 1,
            DrivenWheels = wheels.Count(w => w.Driven),
            DrivenTreads = gear.Count(g => g.Part == CarPart.Tread && g.Driven),
            Forward = forward,
            Min = min,
            Max = max,
            Boxes = boxes,
            Corners = corners,
            CornerCells = cornerCells
        };
    }

    public static Vector3 AheadOf(CardinalSide forward) => forward.Normal();
    public static Vector3 LeftOf(CardinalSide forward) => Vector3.Cross(Vector3.UnitY, forward.Normal());
}
