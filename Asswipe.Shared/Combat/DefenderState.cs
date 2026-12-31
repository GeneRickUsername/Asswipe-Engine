using Silk.NET.Maths;
using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Components.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>The defender's side of a hit.</summary>
public struct DefenderState
{
    public bool Evading;
    public bool Ducking;
    public bool Blocking;
    /// <summary>Seconds the guard has been up.</summary>
    public float BlockTime;
    /// <summary>Unit facing on the ground plane.</summary>
    public Vector3 Facing;
    /// <summary>Guard: the shield in the offhand, else the weapon in hand (fists guard too, badly).</summary>
    public CombatWeaponPrototype? Guard;

    /// <summary>Where the hit lands on the body (world), when known: block zones and rails need it.</summary>
    public bool HasHitPoint;
    public Vector3D<double> HitPoint;
    /// <summary>The defender's rig frame (block zones are authored in it).</summary>
    public Vector3D<double> RigOrigin;
    public Quaternion RigRotation;
    /// <summary>The zone the guard covers this frame (null = none, or a character without zones).</summary>
    public BlockZone? ActiveZone;
    /// <summary>Block rails of the guarding weapons, in world space this frame.</summary>
    public List<BlockRailWorld>? Rails;
}

