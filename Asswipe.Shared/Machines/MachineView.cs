using System.Numerics;
using Silk.NET.Maths;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;

namespace Asswipe.Shared.Machines;

/// <summary>
/// The operating camera: close up to the middle of the panel and straight on, like at a board bay, so that the whole panel fills the
/// screen and the operator is behind the view, all but the arms. See machine-interaction/DESIGN.md section 6.
/// </summary>
public static class MachineView
{
    /// <summary>How near (m) the panel the camera is, unless a wide one needs more.</summary>
    public const float Distance = 0.9f;
    /// <summary>Widest the view opens (degrees).</summary>
    public const float MaxFov = 90f;
    /// <summary>Nothing farther than this (m) in front of the panel is shown: controls stick out less, and the operator's head leans in behind it.</summary>
    public const float Shown = 0.26f;

    /// <param name="Near">Nothing nearer the camera than this (m) is shown (0 = as the camera has it).</param>
    public readonly record struct View(Vector3D<double> Position, Quaternion Rotation, float FieldOfView, float Near = 0f);

    /// <param name="aspect">Screen width over height.</param>
    public static View Frame(in TransformComponent t, in MachineComponent m, float aspect)
    {
        var (anchor, normal, right, top, half) = Panel(in t, in m);
        aspect = aspect > 0.1f ? aspect : 16f / 9f;
        float across = MathF.Max(half.Y, half.X / aspect) * MathF.Max(1f, m.FrameMargin);
        float distance = MathF.Max(Distance, across / MathF.Tan(MaxFov * MathF.PI / 360f));
        float fov = Math.Clamp(2f * MathF.Atan(across / distance) * 180f / MathF.PI, MathF.Min(m.ViewFov, MaxFov), MaxFov);

        // A camera looks along -Z.
        var basis = new Matrix4x4(
            right.X, right.Y, right.Z, 0f,
            top.X, top.Y, top.Z, 0f,
            normal.X, normal.Y, normal.Z, 0f,
            0f, 0f, 0f, 1f);
        return new View(anchor + (normal * distance).ToDouble(), Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(basis)), fov, distance - Shown);
    }

    /// <summary>How far (m) in front of a board bay the camera is: nearer than the worker's head.</summary>
    public const float BoardDistance = 0.5f;

    /// <summary>The camera of someone working on a board: close up and straight on, the bay filling the screen.</summary>
    public static View FrameBoard(in BoardFrame bay, float aspect)
    {
        aspect = aspect > 0.1f ? aspect : 16f / 9f;
        float half = MathF.Max(BoardBays.HalfSize.Y, BoardBays.HalfSize.X / aspect) * 1.08f;
        float fov = MathF.Min(MaxFov, 2f * MathF.Atan(half / (BoardDistance - BoardBays.CoverLift)) * 180f / MathF.PI);
        return new View(bay.World(Vector2.Zero, BoardDistance), bay.Rotation, fov);
    }

    /// <summary>The panel in world space: its middle, facing, right and up (as seen by someone facing it) and half size.</summary>
    public static (Vector3D<double> Anchor, Vector3 Normal, Vector3 Right, Vector3 Up, Vector2 HalfSize) Panel(in TransformComponent t, in MachineComponent m)
    {
        var anchor = MachineInteraction.PickPoint(in t, in m);
        Vector3 local = m.PanelNormal.LengthSquared() > 1e-8f ? Vector3.Normalize(m.PanelNormal) : Vector3.UnitZ;
        Vector3 normal = Vector3.Normalize(Vector3.Transform(local, t.Rotation));
        // A panel on top of a console has its far edge as "up".
        Vector3 hint = Vector3.Transform(Vector3.UnitY, t.Rotation);
        if (MathF.Abs(Vector3.Dot(hint, normal)) > 0.99f) hint = Vector3.Transform(-Vector3.UnitZ, t.Rotation);
        Vector3 right = Vector3.Normalize(Vector3.Cross(hint, normal));
        Vector3 up = Vector3.Cross(normal, right);
        float scale = MathF.Max(MathF.Abs(t.Scale.X), MathF.Max(MathF.Abs(t.Scale.Y), MathF.Abs(t.Scale.Z)));
        return (anchor, normal, right, up, m.PanelHalfSize * scale);
    }
}
