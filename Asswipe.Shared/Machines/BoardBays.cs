using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Silk.NET.Maths;

namespace Asswipe.Shared.Machines;

/// <summary>A board's plane in the world: points on it are metres right and up of its middle, as seen facing it.</summary>
public readonly record struct BoardFrame(Vector3D<double> Center, Vector3 Right, Vector3 Up, Vector3 Normal)
{
    public Vector3D<double> World(Vector2 at, float lift = 0f) => Center + (Right * at.X + Up * at.Y + Normal * lift).ToDouble();

    /// <summary>Turns +X to the frame's right, +Y to its up and +Z out of it.</summary>
    public Quaternion Rotation => Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
        Right.X, Right.Y, Right.Z, 0f,
        Up.X, Up.Y, Up.Z, 0f,
        Normal.X, Normal.Y, Normal.Z, 0f,
        0f, 0f, 0f, 1f)));

    public static BoardFrame From(Vector3D<double> center, Quaternion rotation) => new(center,
        Vector3.Transform(Vector3.UnitX, rotation), Vector3.Transform(Vector3.UnitY, rotation), Vector3.Transform(Vector3.UnitZ, rotation));
}

/// <summary>Sizes and rules of a <see cref="BoardBayComponent"/>.</summary>
public static class BoardBays
{
    /// <summary>Half the size of the bay's opening and of its cover (m).</summary>
    public static readonly Vector2 HalfSize = new(0.49f, 0.3f);
    /// <summary>The board itself: the hooks are beside it, on the machine.</summary>
    public static readonly Vector2 BoardSize = new(0.8f, 0.48f);
    /// <summary>How far off the bay's back the board and the cover are (m).</summary>
    public const float BoardLift = 0.03f, CoverLift = 0.09f;
    /// <summary>How much further out the board comes when the mount lets go, and when it is pried all the way (m).</summary>
    public const float FreeLift = 0.015f, PryLift = 0.05f;
    /// <summary>The mount's bar: its height when up, how far it comes down, and how near it a hand must be (m).</summary>
    public const float MountTop = 0.278f, MountTravel = 0.06f, MountRadius = 0.022f;
    public const float ScrewRadius = 0.03f;

    public static readonly Vector2[] Screws = { new(-0.46f, 0.27f), new(0.46f, 0.27f), new(0.46f, -0.27f), new(-0.46f, -0.27f) };
    private static readonly int AllScrews = (1 << Screws.Length) - 1;

    public static BoardFrame FrameOf(in TransformComponent t, in BoardBayComponent bay)
    {
        var local = bay.Normal.LengthSquared() > 1e-8f ? Vector3.Normalize(bay.Normal) : Vector3.UnitZ;
        var normal = Vector3.Normalize(Vector3.Transform(local, t.Rotation));
        var right = Vector3.Cross(Vector3.UnitY, normal);
        right = right.LengthSquared() > 1e-6f ? Vector3.Normalize(right) : Vector3.Normalize(Vector3.Transform(Vector3.UnitX, t.Rotation));
        var center = t.Position + Vector3.Transform(bay.Center * t.Scale, t.Rotation).ToDouble();
        return new BoardFrame(center, right, Vector3.Cross(normal, right), normal);
    }

    public static bool Contains(Vector2 at) => MathF.Abs(at.X) <= HalfSize.X && MathF.Abs(at.Y) <= HalfSize.Y;

    /// <summary>The mount is down: the board can be held, pried out or slid in.</summary>
    public static bool Unlocked(in BoardBayComponent bay) => bay.Mount >= 0.5f;

    /// <summary>The board is in and the mount presses it to the hooks. Otherwise the machine does nothing.</summary>
    public static bool Connected(in BoardBayComponent bay) => !bay.BoardOut && !Unlocked(in bay);

    public static bool Unscrewed(in BoardBayComponent bay) => bay.ScrewsOut == AllScrews;

    /// <summary>The screw at a point, or -1.</summary>
    public static int ScrewAt(Vector2 at) => Array.FindIndex(Screws, s => Vector2.Distance(s, at) <= ScrewRadius);

    public static float MountHeight(float mount) => MountTop - mount * MountTravel;

    public static bool OnMount(in BoardBayComponent bay, Vector2 at) =>
        MathF.Abs(at.X) <= BoardSize.X / 2f && MathF.Abs(at.Y - MountHeight(bay.Mount)) <= MountRadius;

    /// <summary>Where the mount is after the hand that took it at height <paramref name="from"/> has moved to <paramref name="now"/>.</summary>
    public static float Dragged(float start, float from, float now) => Math.Clamp(start + (from - now) / MountTravel, 0f, 1f);

    /// <summary>How far the board stands off the bay's back.</summary>
    public static float LiftOf(in BoardBayComponent bay) => BoardLift + bay.Mount * FreeLift + bay.Pry * PryLift;
}
