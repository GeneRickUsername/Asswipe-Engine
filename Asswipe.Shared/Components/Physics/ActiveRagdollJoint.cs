using System.Numerics;
using BepuPhysics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Physics;

/// <summary>The joints the active-ragdoll balance drives, by the child bone of each (the pelvis is the root body).</summary>
public enum ActiveRagdollJoint : byte
{
    Pelvis,
    Spine,
    Chest,
    Neck,
    Head,
    ShoulderL,
    ElbowL,
    WristL,
    ShoulderR,
    ElbowR,
    WristR,
    HipL,
    KneeL,
    AnkleL,
    HipR,
    KneeR,
    AnkleR,
    Count
}

