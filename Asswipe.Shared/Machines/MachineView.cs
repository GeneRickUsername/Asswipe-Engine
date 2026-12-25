using System.Numerics;
using Silk.NET.Maths;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Physics;

namespace Asswipe.Shared.Machines;

/// <summary>
/// The operating camera: over the operator's right shoulder, looking at the middle of the panel, wide enough that the whole
/// panel fits the screen. It stays at the shoulder if it can: from farther back the operator's head is in front of the panel. See machine-interaction/DESIGN.md section 6.
/// </summary>
public static class MachineView
{
    /// <summary>How far right of and above the neck the camera looks past (m).</summary>
    public const float ShoulderRight = 0.45f, ShoulderLift = 0.3f;
    /// <summary>Most the view leans away from facing the panel straight on (degrees), wherever the operator stands.</summary>
    public const float MaxLean = 40f;
    /// <summary>Widest the view opens (degrees) when a wall keeps the camera too close for the machine's own field of view.</summary>
    public const float MaxFov = 90f;
    /// <summary>How wide the view opens (degrees) before the camera moves back from the shoulder for a wide panel.</summary>
    public const float ShoulderFov = 75f;

    public readonly record struct View(Vector3D<double> Position, Quaternion Rotation, float FieldOfView);

    /// <param name="neck">The operator's neck (world).</param>
    /// <param name="up">The operator's up.</param>
    /// <param name="aspect">Screen width over height.</param>
    /// <param name="world">Pulls the camera in front of level geometry; null = no walls.</param>
    public static View Frame(in TransformComponent t, in MachineComponent m, Vector3D<double> neck, Vector3 up, float aspect, IWorldQuery? world)
    {
        var (_, normal, right, top, half) = Panel(in t, in m);
        var anchor = MachineInteraction.PickPoint(in t, in m);
        aspect = aspect > 0.1f ? aspect : 16f / 9f;

        // Toward a point over the right shoulder ("right" as seen facing the panel), kept within the lean cone.
        Vector3 to = (neck - anchor).ToFloat() + right * ShoulderRight + up * ShoulderLift;
        float shoulderDistance = to.Length();
        Vector3 dir = shoulderDistance > 1e-4f ? to / shoulderDistance : normal;
        float max = MaxLean * MathF.PI / 180f;
        float along = Vector3.Dot(dir, normal);
        if (along < MathF.Cos(max))
        {
            Vector3 side = dir - normal * along;
            dir = side.LengthSquared() > 1e-8f ? normal * MathF.Cos(max) + Vector3.Normalize(side) * MathF.Sin(max) : normal;
        }

        Vector3 forward = -dir;
        Vector3 camRight = Vector3.Normalize(Vector3.Cross(forward, top));
        Vector3 camUp = Vector3.Cross(camRight, forward);

        float margin = MathF.Max(1f, m.FrameMargin);
        float fov = Math.Clamp(m.ViewFov, 10f, MaxFov) * MathF.PI / 180f;
        float tanV = MathF.Tan(fov * 0.5f), tanH = tanV * aspect;

        // Open the view as far as the corners need from the shoulder.
        float widest = MathF.Max(tanV, MathF.Tan(ShoulderFov * MathF.PI / 360f)), needed = tanV;
        for (int i = 0; i < 4; i++)
        {
            var (x, y, z) = Corner(i);
            needed = MathF.Max(needed, MathF.Max(MathF.Abs(x) / aspect, MathF.Abs(y)) * margin / MathF.Max(0.05f, shoulderDistance + z));
        }
        tanV = MathF.Min(needed, widest);
        tanH = tanV * aspect;
        fov = 2f * MathF.Atan(tanV);

        // Nearest distance at which all four corners are inside the frustum, and never in front of the shoulder.
        float distance = shoulderDistance;
        for (int i = 0; i < 4; i++)
        {
            var (x, y, z) = Corner(i);
            distance = MathF.Max(distance, MathF.Max(MathF.Abs(x) * margin / tanH, MathF.Abs(y) * margin / tanV) - z);
        }

        // A wall behind the operator pulls the camera in; the view then opens up to keep the panel in frame.
        if (world != null && distance > shoulderDistance + 1e-3f)
        {
            float boom = distance - shoulderDistance;
            if (world.RaycastWorld(anchor + (dir * shoulderDistance).ToDouble(), dir, boom + 0.2f, out var wall))
            {
                float pulled = shoulderDistance + Math.Clamp(wall.Distance - 0.2f, 0f, boom);
                if (pulled < distance)
                {
                    distance = pulled;
                    for (int i = 0; i < 4; i++)
                    {
                        var (x, y, z) = Corner(i);
                        float depth = MathF.Max(0.05f, distance + z);
                        tanV = MathF.Max(tanV, MathF.Max(MathF.Abs(x) / aspect, MathF.Abs(y)) * margin / depth);
                    }
                    fov = MathF.Min(2f * MathF.Atan(tanV), MaxFov * MathF.PI / 180f);
                }
            }
        }

        // A camera looks along -Z.
        var basis = new Matrix4x4(
            camRight.X, camRight.Y, camRight.Z, 0f,
            camUp.X, camUp.Y, camUp.Z, 0f,
            -forward.X, -forward.Y, -forward.Z, 0f,
            0f, 0f, 0f, 1f);
        return new View(anchor + (dir * distance).ToDouble(), Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(basis)), fov * 180f / MathF.PI);

        // A corner of the panel in camera axes, measured from the panel's middle: right, up, depth away from the camera.
        (float X, float Y, float Z) Corner(int i)
        {
            Vector3 c = right * ((i & 1) == 0 ? -half.X : half.X) + top * ((i & 2) == 0 ? -half.Y : half.Y);
            return (Vector3.Dot(c, camRight), Vector3.Dot(c, camUp), Vector3.Dot(c, forward));
        }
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
