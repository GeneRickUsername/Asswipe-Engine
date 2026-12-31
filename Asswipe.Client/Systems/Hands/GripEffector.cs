using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Hands;

internal static class GripEffector
{
    internal static void SetHand(Entity e, string bone, Vector3D<double> position, Quaternion rotation, string socket = "", bool positionOnly = false, bool rigidGrip = false, bool support = false)
    {
        var contact = position;
        HandSockets.ToEffector(e, bone, socket, ref position, ref rotation);
        if (!e.Has<FabrikChainSourceComponent>()) return;
        var chains = e.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        for (int i = 0; i < chains.Count; i++)
        {
            if (!string.Equals(chains[i].EndEffectorBone, bone, StringComparison.Ordinal)) continue;
            var spec = chains[i];
            spec.TargetPosition = position; spec.Claimed = true;
            // Full transform when the rig gives the hand a grip socket (the socket's +Z/+Y line up with the gun's), so the
            // hand turns with the weapon; otherwise position only and the hand keeps its animated rotation.
            bool full = !positionOnly && spec.EffectorSocketRotation.LengthSquared() > 1e-8f;
            spec.TargetRotation = rotation;
            spec.HasTargetRotation = full;
            spec.TargetIsSocket = full;
            spec.RigidGrip = full && rigidGrip;
            spec.SupportGrip = spec.RigidGrip && support;
            spec.ContactOffset = null;
            if (full && socket.Length > 0 && e.Has<HandSocketsComponent>() &&
                e.Get<HandSocketsComponent>().Find(bone, socket) is { } palm)
            {
                spec.ContactOffset = palm.Position;
                spec.TargetPosition = contact;
            }
            chains[i] = spec;
        }
    }
}
