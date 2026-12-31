using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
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

    /// <summary>Returns the held item's <see cref="CloseLookComponent"/> if present, else the empty-hand fallback framing.</summary>
    public static CloseLookComponent EffectiveLook(in LookingCloselyComponent looking)
    {
        if (SkeletonHierarchy.IsAlive(looking.Item) && looking.Item.Has<CloseLookComponent>())
            return looking.Item.Get<CloseLookComponent>();
        var fb = looking.FallbackLook;
        return fb.Distance > 0.01f ? fb : LookingCloselyComponent.DefaultEmptyHandLook;
    }

    /// <summary>
    /// Computes the true anatomical world-space eye origin for a character:
    /// - When <paramref name="preferRightEye"/> is true (first-person weapon sighting), selects the working right eye
    ///   (<c>Offset.X &lt; -0.005</c>, matching <see cref="Asswipe.Shared.Systems.Body.BodySenses.TrySightEye"/>), falling back to the left eye if the right eye is lost.
    /// - Otherwise averages all live intact <see cref="OrganKind.Eye"/> organs (midpoint between both eyes, or the exact center of the remaining eye if one is missing/lost).
    /// - Falls back to <see cref="BodyComponent.Organs"/> eye definitions on the live head bone, or <see cref="CharacterRigComponent.Eyes"/> transformed by the head bone's world orientation.
    /// Returns false only if the character has no live head/eye skeleton bones yet.
    /// </summary>
    public static bool TryWorldEyes(Entity character, in CharacterRigComponent rig, out Vector3D<double> worldEye, bool preferRightEye = false)
    {
        worldEye = default;
        if (!SkeletonHierarchy.IsAlive(character) || !character.Has<TransformComponent>()) return false;

        var bones = SkeletonHierarchy.BoneMap(character);
        if (bones.Count == 0) return false;

        const float SideThreshold = 0.005f;

        static bool TryBonePose(Dictionary<string, Entity> map, string boneName, out Vector3D<double> pos, out Quaternion rot)
        {
            pos = default;
            rot = Quaternion.Identity;
            if (string.IsNullOrEmpty(boneName) || !map.TryGetValue(boneName, out var bone) || !SkeletonHierarchy.IsAlive(bone))
                return false;
            var wm = SkeletonHierarchy.ComputeWorldMatrix(bone);
            pos = wm.GetTranslation();
            rot = RotationOf(wm);
            return true;
        }

        // 1. Live spawned Eye organ entities: prefer right eye for weapon sighting, or average functional eyes for general/B-menu view
        if (character.Has<BodyComponent>())
        {
            var bodyComp = character.Get<BodyComponent>();
            if (bodyComp.OrganEntities is { Count: > 0 } organEnts)
            {
                Vector3D<double> functionalSum = Vector3D<double>.Zero;
                int functionalCount = 0;
                Vector3D<double> anyEyeSum = Vector3D<double>.Zero;
                int anyEyeCount = 0;
                Vector3D<double> rightEyePos = default;
                bool hasRightFunctional = false;
                Vector3D<double> fallbackFunctional = default;
                bool hasAnyFunctional = false;

                for (int i = 0; i < organEnts.Count; i++)
                {
                    var oe = organEnts[i];
                    if (!SkeletonHierarchy.IsAlive(oe) || !oe.Has<OrganComponent>()) continue;
                    var org = oe.Get<OrganComponent>();
                    if (org.Kind != OrganKind.Eye) continue;
                    string bName = string.IsNullOrEmpty(org.Bone) ? rig.HeadBone : org.Bone;
                    if (!TryBonePose(bones, bName, out var bPos, out var bRot)) continue;
                    var eyePos = bPos + Vector3.Transform(org.Offset, bRot).ToDouble();
                    if (!org.Out)
                    {
                        anyEyeSum += eyePos;
                        anyEyeCount++;
                        if (org.Function > 0f)
                        {
                            functionalSum += eyePos;
                            functionalCount++;
                            fallbackFunctional = eyePos;
                            hasAnyFunctional = true;
                            if (org.Offset.X < -SideThreshold)
                            {
                                rightEyePos = eyePos;
                                hasRightFunctional = true;
                            }
                        }
                    }
                }
                if (preferRightEye)
                {
                    if (hasRightFunctional) { worldEye = rightEyePos; return true; }
                    if (hasAnyFunctional) { worldEye = fallbackFunctional; return true; }
                }
                if (functionalCount > 0) { worldEye = functionalSum / functionalCount; return true; }
                if (anyEyeCount > 0) { worldEye = anyEyeSum / anyEyeCount; return true; }
            }

            // 2. Body plan Eye organ definitions (e.g. before BodySystem spawns organ entities, or headless server)
            if (bodyComp.Organs is { Count: > 0 } defs)
            {
                Vector3D<double> defSum = Vector3D<double>.Zero;
                int defCount = 0;
                Vector3D<double> rightDefPos = default;
                bool hasRightDef = false;
                for (int i = 0; i < defs.Count; i++)
                {
                    var def = defs[i];
                    if (def.Kind != OrganKind.Eye) continue;
                    string bName = string.IsNullOrEmpty(def.Bone) ? rig.HeadBone : def.Bone;
                    if (!TryBonePose(bones, bName, out var bPos, out var bRot)) continue;
                    var eyePos = bPos + Vector3.Transform(def.Offset, bRot).ToDouble();
                    defSum += eyePos;
                    defCount++;
                    if (def.Offset.X < -SideThreshold) { rightDefPos = eyePos; hasRightDef = true; }
                }
                if (preferRightEye && hasRightDef) { worldEye = rightDefPos; return true; }
                if (defCount > 0) { worldEye = defSum / defCount; return true; }
            }
        }

        // 3. Fallback: HeadBone world pose + CharacterRig.Eyes offset in head-bone space
        if (TryBonePose(bones, rig.HeadBone, out var headPos, out var headRot))
        {
            worldEye = headPos + Vector3.Transform(rig.Eyes, headRot).ToDouble();
            return true;
        }
        return false;
    }

    private static Quaternion RotationOf(in Matrix4X4<double> world)
    {
        var x = new Vector3((float)world.M11, (float)world.M12, (float)world.M13);
        var y = new Vector3((float)world.M21, (float)world.M22, (float)world.M23);
        var z = new Vector3((float)world.M31, (float)world.M32, (float)world.M33);
        if (x.LengthSquared() < 1e-8f || y.LengthSquared() < 1e-8f || z.LengthSquared() < 1e-8f) return Quaternion.Identity;
        x = Vector3.Normalize(x); y = Vector3.Normalize(y); z = Vector3.Normalize(z);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            x.X, x.Y, x.Z, 0f,
            y.X, y.Y, y.Z, 0f,
            z.X, z.Y, z.Z, 0f,
            0f, 0f, 0f, 1f)));
    }

    /// <summary>The eyes of a character, from its place in its own space. Without a head to go by, over the camera's pivot.</summary>
    public static Vector3 EyesOf(Entity character, in CharacterRigComponent rig)
    {
        if (TryWorldEyes(character, in rig, out var worldEye))
        {
            var body = character.Get<TransformComponent>();
            return Vector3.Transform((worldEye - body.Position).ToFloat(), Quaternion.Inverse(body.Rotation));
        }
        return Vector3.UnitY * rig.PoleHeight + rig.Eyes;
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
