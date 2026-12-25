using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Systems.IK;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The named places on a hand (<see cref="HandSocketsComponent"/>) and the arm's own effector socket, turned into each other. The arm's
/// solver only knows the effector, so a target for the palm is moved over to it.
/// </summary>
public static class HandSockets
{
    /// <summary>Where the hand's effector socket has to be for its socket <paramref name="name"/> to be at the given place. Unchanged without such a socket.</summary>
    public static void ToEffector(Entity rig, string hand, string name, ref Vector3D<double> position, ref Quaternion rotation)
    {
        if (name.Length == 0 || !rig.Has<HandSocketsComponent>() || rig.Get<HandSocketsComponent>().Find(hand, name) is not { } socket) return;
        if (!TryEffector(rig, hand, out var at, out var turn)) return;
        Quaternion bone = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(Quaternion.Normalize(socket.Rotation)), rotation));
        position += Vector3.Transform(at - socket.Position, bone).ToDouble();
        rotation = Quaternion.Normalize(Quaternion.Concatenate(turn, bone));
    }

    /// <summary>The other way round: where the hand's socket <paramref name="name"/> is when its effector socket is at the given place.</summary>
    public static Vector3D<double> FromEffector(Entity rig, string hand, string name, in Vector3D<double> position, Quaternion rotation)
    {
        if (name.Length == 0 || !rig.Has<HandSocketsComponent>() || rig.Get<HandSocketsComponent>().Find(hand, name) is not { } socket ||
            !TryEffector(rig, hand, out var at, out var turn)) return position;
        Quaternion bone = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(turn), rotation));
        return position + Vector3.Transform(socket.Position - at, bone).ToDouble();
    }

    /// <summary>Where a named socket of the hand is now; the effector socket when it has none by that name.</summary>
    public static bool TryWorld(Entity rig, string hand, string name, out Vector3D<double> position, out Quaternion rotation)
    {
        if (name.Length == 0 || !rig.Has<HandSocketsComponent>() || rig.Get<HandSocketsComponent>().Find(hand, name) is not { } socket ||
            !HolsterSystem.TryBone(rig, hand, out var bone))
            return HolsterSystem.TryHandSocket(rig, hand, out position, out rotation);
        Quaternion turn = FABRIKSolverSystem.ComputeWorldRotation(bone);
        position = SkeletonHierarchy.ComputeWorldMatrix(bone).GetTranslation() + Vector3.Transform(socket.Position, turn).ToDouble();
        rotation = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Normalize(socket.Rotation), turn));
        return double.IsFinite(position.X + position.Y + position.Z);
    }

    /// <summary>
    /// The frame of a weapon's grip while the weapon is stowed: a grip that names a hand socket has its own turn, so the holster gives the
    /// weapon's frame; an old one is laid on the holster as it is.
    /// </summary>
    public static Quaternion Stowed(WeaponDefinitionPrototype def, Quaternion holster) =>
        def.FindSocket(WeaponSocketKind.Grip) is { Hand.Length: > 0 } grip
            ? Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Normalize(grip.Rotation), holster)) : holster;

    private static bool TryEffector(Entity rig, string hand, out Vector3 position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.Identity;
        if (rig.Has<FabrikChainSourceComponent>() && rig.Get<FabrikChainSourceComponent>().Chains is { } chains)
            foreach (var chain in chains)
                if (chain.EndEffectorBone == hand && chain.HasEffectorSocket) return Take(chain, out position, out rotation);
        return HolsterSystem.EditorSockets.TryGetValue((rig, hand), out var staged) && staged.HasEffectorSocket && Take(staged, out position, out rotation);
    }

    private static bool Take(in FabrikChainSpec chain, out Vector3 position, out Quaternion rotation)
    {
        position = chain.EffectorSocketPosition;
        rotation = Quaternion.Normalize(chain.EffectorSocketRotation);
        return true;
    }
}
