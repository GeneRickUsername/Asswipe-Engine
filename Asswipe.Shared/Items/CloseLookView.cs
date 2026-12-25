using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Maps;
using Silk.NET.Maths;

namespace Asswipe.Shared.Items;

/// <summary>Someone looking at an item in first person: what their eyes see, and where the item and the hand are for it.</summary>
public static class CloseLookView
{
    /// <summary>Room left around the item (1 = none), and the widest and narrowest the view gets (degrees).</summary>
    private const float Margin = 1.15f, MaxFov = 130f, MinFov = 5f;

    public static bool Active(Entity character) => character.Has<LookingCloselyComponent>() && !character.Get<LookingCloselyComponent>().Leaving;

    /// <summary>The eyes of a character, from its place in its own space. Without a head to go by, over the camera's pivot.</summary>
    public static Vector3 EyesOf(Entity character, in CharacterRigComponent rig)
    {
        if (string.IsNullOrEmpty(rig.HeadBone) || !SkeletonHierarchy.BoneMap(character).TryGetValue(rig.HeadBone, out var head) || !SkeletonHierarchy.IsAlive(head))
            return Vector3.UnitY * rig.PoleHeight + rig.Eyes;
        var body = character.Get<TransformComponent>();
        var from = (SkeletonHierarchy.ComputeWorldMatrix(head).GetTranslation() - body.Position).ToFloat();
        return Vector3.Transform(from, Quaternion.Inverse(body.Rotation)) + rig.Eyes;
    }

    /// <summary>The camera in the eyes, looking a little down at the item.</summary>
    /// <param name="aspect">Screen width over height.</param>
    public static MachineView.View Camera(in TransformComponent body, Vector3 eyes, float tiltDegrees, in CloseLookComponent look, float aspect)
    {
        aspect = aspect > 0.1f ? aspect : 16f / 9f;
        // A camera looks along -Z, a body faces +Z.
        var local = Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitX, -(tiltDegrees + look.TiltDegrees) * MathF.PI / 180f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI));
        float half = MathF.Max(look.Size.Y, look.Size.X / aspect) * Margin / 2f;
        float fov = Math.Clamp(2f * MathF.Atan(half / MathF.Max(look.Distance, 0.05f)) * 180f / MathF.PI, MinFov, MaxFov);
        return new(body.Position + Vector3.Transform(eyes, body.Rotation).ToDouble(), Quaternion.Normalize(Quaternion.Concatenate(local, body.Rotation)), fov);
    }

    /// <summary>Where the item is in front of that camera, and where the hand that holds it there is.</summary>
    public static (Vector3D<double> At, Quaternion Turn, Vector3D<double> Hand) Item(in MachineView.View camera, in CloseLookComponent look, Vector3 scale)
    {
        var middle = camera.Position + Vector3.Transform(-Vector3.UnitZ * look.Distance, camera.Rotation).ToDouble();
        var turn = Quaternion.Normalize(Quaternion.Concatenate(MapMath.Euler(look.TurnDegrees), camera.Rotation));
        return (middle - Vector3.Transform(look.Center * scale, turn).ToDouble(), turn, middle + Vector3.Transform(look.Hand, camera.Rotation).ToDouble());
    }
}
