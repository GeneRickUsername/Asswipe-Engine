using System.Numerics;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;

namespace Asswipe.Client.Systems.Combat;

/// <summary>Builds what <see cref="FingerFit"/> needs from a body's bones and a weapon's model.</summary>
public static class HandSkeleton
{
    /// <summary>Gives a bone's matrix in the hand bone's axes, in metres and without the hand's own scale.</summary>
    public delegate bool BoneInHand(string bone, out Matrix4x4 matrix);
    public delegate bool TurnOf(string bone, out Quaternion local);
    public delegate bool LimitOf(string bone, out IKJointConstraintComponent limit);

    /// <summary>A finger in the hand's axes. <paramref name="at"/> may give the bones in any pose; only where the knuckle is and how long the bones are is taken from it.</summary>
    public static Finger? Read(FingerChain chain, BoneInHand at, TurnOf current, TurnOf rest, TurnOf open, TurnOf shut, LimitOf limits)
    {
        int n = chain.Bones.Count;
        var finger = new Finger
        {
            Bones = new Vector3[n], Rest = new Quaternion[n], Open = new Quaternion[n], Shut = new Quaternion[n],
            Limits = new IKJointConstraintComponent[n], Radius = chain.Radius
        };
        Matrix4x4 joint = default;
        for (int i = 0; i < n; i++)
        {
            string bone = chain.Bones[i];
            if (i == 0 && !at(bone, out joint) || !rest(bone, out finger.Rest[i])) return null;
            if (!open(bone, out finger.Open[i])) finger.Open[i] = finger.Rest[i];
            if (!shut(bone, out finger.Shut[i])) finger.Shut[i] = finger.Rest[i];
            limits(bone, out finger.Limits[i]);
            if (i == 0)
            {
                if (!Matrix4x4.Decompose(joint, out _, out var turn, out finger.Knuckle) || !current(bone, out var own)) return null;
                finger.Above = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(own), turn));
            }
            float length = chain.Tip;
            if (i + 1 < n)
            {
                if (!at(chain.Bones[i + 1], out var next)) return null;
                length = Vector3.Distance(joint.Translation, next.Translation);
                joint = next;
            }
            finger.Bones[i] = Vector3.UnitY * length; // the rig's bones run along their own +Y
        }
        return finger;
    }

    /// <summary>The weapon's triangles in the axes of the hand that holds it at <paramref name="socket"/>, near enough to be touched; and the trigger, for the hand on the grip.</summary>
    public static Vector3[] Around(WeaponDefinitionPrototype def, WeaponRigSystem.Model model, WeaponSocketDefinition socket, HandSocket hand, float reach, out Vector3? trigger)
    {
        Quaternion turn = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(Quaternion.Normalize(hand.Rotation)), Quaternion.Normalize(socket.Rotation)));
        Vector3 at = socket.Position - Vector3.Transform(hand.Position, turn);
        Quaternion back = Quaternion.Inverse(turn);
        Vector3 ToHand(Vector3 p) => Vector3.Transform(p - at, back);

        trigger = socket.Kind == WeaponSocketKind.Grip && def.FindSocket(WeaponSocketKind.Trigger) is { } t
            ? ToHand(t.Position - Vector3.Transform(Vector3.UnitZ, Quaternion.Normalize(t.Rotation)) * 0.008f) : null;

        // The arrow is no part of what a hand closes on.
        uint arrow = def.Bow is { } bow && model.Bones.TryGetValue(bow.Arrow, out uint slot) ? slot : uint.MaxValue;
        var near = new List<Vector3>();
        for (int i = 0; i + 2 < model.Indices.Length; i += 3)
        {
            var first = model.Vertices[model.Indices[i]];
            if (first.BoneWeights.X > 0.5f && first.BoneIndices.X == arrow) continue;
            Vector3 a = ToHand(first.Position), b = ToHand(model.Vertices[model.Indices[i + 1]].Position), c = ToHand(model.Vertices[model.Indices[i + 2]].Position);
            if (FingerFit.ClosestPoint(hand.Position, a, b, c) is var p && Vector3.Distance(p, hand.Position) < reach) near.AddRange([a, b, c]);
        }
        return near.ToArray();
    }
}
