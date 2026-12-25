using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Silk.NET.Maths;

namespace Asswipe.Shared.Machines;

/// <summary>
/// Where someone stands to operate a machine: in front of the middle of its controls and lamps, facing it; or in front of
/// its board bay to work on that. Also the way there, round the machine's own box.
/// </summary>
public static class MachineStand
{
    /// <summary>
    /// How far (m) from the panel the operator stands: change this to stand nearer or farther. In front of a machine that
    /// sticks out under its panel it is somewhat more. What the arms then don't reach, the operator leans over to (<see cref="WorkStance.Lean"/>).
    /// </summary>
    public const float Distance = 0.7f;
    /// <summary>Floating, there is no floor to lean from: it comes this much (m) nearer.</summary>
    public const float FloatNearer = 0.2f;
    /// <summary>How far (m) from the back of a board bay to crouch: the knees go in between.</summary>
    public const float BoardDistance = 0.95f;
    /// <summary>How near (m) the box the operator stands, and a walking body's middle comes at a corner.</summary>
    private const float Clearance = Distance - 0.15f, Corner = 0.45f;
    /// <summary>A way that passes the box nearer than this (m) is blocked.</summary>
    private const float Blocked = 0.3f;

    private static readonly QueryDescription Controls = new QueryDescription().WithAll<MachineControlComponent>();
    private static readonly QueryDescription Indicators = new QueryDescription().WithAll<MachineIndicatorComponent>();

    /// <summary>The spot, level with the machine's origin, and the way its panel (or its board bay) faces along the ground.</summary>
    public static (Vector3D<double> At, Vector3 Front) Spot(World world, Entity machine, bool board = false)
    {
        var t = machine.Get<TransformComponent>();
        var m = machine.Get<MachineComponent>();
        var bay = board ? machine.Get<BoardBayComponent>() : default;
        var front = (board ? bay.Normal : m.PanelNormal) with { Y = 0f };
        // A board that lies flat is worked on from its bottom edge.
        if (board && front.LengthSquared() <= 1e-4f) front = -bay.Up with { Y = 0f };
        front = front.LengthSquared() > 1e-4f ? Vector3.Normalize(front) : Vector3.UnitZ;
        var side = Vector3.Cross(Vector3.UnitY, front);

        var panel = (board ? bay.Center : m.PickCenter) * t.Scale;
        float across = Vector3.Dot(panel, side) + (board ? 0f : Middle(world, machine, in t, in m));
        float distance = Vector3.Dot(panel, front) + (board ? BoardDistance : Distance);
        if (MachineSolid.TryBox(in t, in m, out _, out var half))
            distance = MathF.Max(distance, Vector3.Dot(m.SolidCenter, front) + MathF.Abs(front.X) * half.X + MathF.Abs(front.Z) * half.Z + (board ? 0.35f : Clearance));

        var at = t.Position + Vector3.Transform(side * across + front * distance, t.Rotation).ToDouble();
        return (at, Vector3.Transform(front, t.Rotation));
    }

    /// <summary>How far right of the panel's middle the middle of what is on it is (m).</summary>
    private static float Middle(World world, Entity machine, in TransformComponent t, in MachineComponent m)
    {
        var (transform, info) = (t, m);
        var half = MachineView.Panel(in t, in m).HalfSize;
        float least = float.MaxValue, most = float.MinValue;
        void Add(Vector3 local)
        {
            var at = MachineCursor.PanelPoint(in transform, in info, local);
            if (MathF.Abs(at.X) > half.X || MathF.Abs(at.Y) > half.Y) return; // on another part of the machine
            (least, most) = (MathF.Min(least, at.X), MathF.Max(most, at.X));
        }
        world.Query(in Controls, (ref MachineControlComponent c) => { if (c.Machine == machine) Add(c.Pivot); });
        world.Query(in Indicators, (ref MachineIndicatorComponent i) => { if (i.Machine == machine) Add(i.Pivot); });
        return least <= most ? (least + most) * 0.5f : 0f;
    }

    /// <summary>The next point to walk to from here, and how long the whole way to the spot is (m, along the ground).</summary>
    /// <param name="board">To its board bay, not its controls.</param>
    /// <param name="avoid">The side of the machine (-1 or 1 along its X) not to go round by, or 0.</param>
    public static (Vector3D<double> Next, float Left) Way(World world, Entity machine, Vector3D<double> from, int avoid = 0, bool board = false)
    {
        var t = machine.Get<TransformComponent>();
        var m = machine.Get<MachineComponent>();
        var spot = Spot(world, machine, board).At;
        if (!MachineSolid.TryBox(in t, in m, out var center, out var half)) center = t.Position;
        var turn = Quaternion.Inverse(t.Rotation);
        Vector2 Flat(Vector3D<double> p) { var v = Vector3.Transform((p - center).ToFloat(), turn); return new(v.X, v.Z); }

        Vector2 here = Flat(from), there = Flat(spot), box = new(half.X, half.Z), corner = box + new Vector2(Corner);
        float Leg(Vector2 a, Vector2 b) => Vector2.Distance(a, b) + (half.X > 0f ? 100f * Inside(a, b, box + new Vector2(Blocked)) : 0f);

        Vector2 next = there;
        float best = Leg(here, there);
        Span<Vector2> corners = [corner, corner * new Vector2(1, -1), corner * new Vector2(-1, 1), -corner];
        bool clear = best <= Vector2.Distance(here, there) + 1e-3f;
        if (!clear && here.X * avoid > 0f)
        {
            // Out of the blocked side: back to its corner behind the machine, along the back, and up the other side.
            float behind = there.Y > 0f ? -corner.Y : corner.Y;
            Vector2 near = new(corner.X * avoid, behind), far = near * new Vector2(-1, 1), front = -near;
            bool back = (here.Y - behind) * -MathF.Sign(behind) > 0.1f;
            next = back ? near : far;
            best = (back ? Vector2.Distance(here, near) + Vector2.Distance(near, far) : Vector2.Distance(here, far)) +
                Vector2.Distance(far, front) + Vector2.Distance(front, there);
        }
        else if (!clear)
            foreach (var a in corners)
                foreach (var b in corners)
                {
                    if (a.X * avoid > 0f || b.X * avoid > 0f) continue;
                    float length = Leg(here, a) + Leg(a, b) + Leg(b, there);
                    // On reaching a corner, on to the one after it.
                    if (length < best) (best, next) = (length, Vector2.Distance(here, a) > 0.1f ? a : b);
                }

        var to = center + Vector3.Transform(new Vector3(next.X, 0f, next.Y), t.Rotation).ToDouble();
        return (next == there ? spot : to, best);
    }

    /// <summary>How much of a line (m) is inside a box about the origin.</summary>
    private static float Inside(Vector2 a, Vector2 b, Vector2 half)
    {
        Vector2 d = b - a;
        float from = 0f, to = 1f;
        for (int i = 0; i < 2; i++)
        {
            if (MathF.Abs(d[i]) < 1e-6f)
            {
                if (MathF.Abs(a[i]) >= half[i]) return 0f;
                continue;
            }
            float p = (-half[i] - a[i]) / d[i], q = (half[i] - a[i]) / d[i];
            (from, to) = (MathF.Max(from, MathF.Min(p, q)), MathF.Min(to, MathF.Max(p, q)));
        }
        return MathF.Max(0f, to - from) * d.Length();
    }
}
