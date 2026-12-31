using System.Numerics;
using Asswipe.Shared.Engine;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Craft;

/// <summary>
/// Rotating vehicle turret bearing ring &amp; gun trunnion cradle.
/// Rotates this turret entity (and its hollow <see cref="HullCageComponent"/>) in azimuth (<see cref="YawDeg"/>)
/// around its parent hull ring, while pitching a real editable weapon (<see cref="MountedWeaponProto"/>) in elevation
/// (<see cref="PitchDeg"/>) around its <see cref="Asswipe.Shared.Prototypes.Combat.WeaponSocketKind.Mount"/> socket so
/// the breech projects physically into the turret crew compartment!
/// </summary>
public struct TurretRingComponent : IComponent
{
    /// <summary>Optional parent hull entity; when valid, the turret rides on its deck at <see cref="RingLocalPosition"/>.</summary>
    [YamlIgnore] public Entity ParentHull;
    /// <summary>Local offset of the turret bearing ring relative to <see cref="ParentHull"/>.</summary>
    public Vector3 RingLocalPosition;
    /// <summary>Current turret azimuth angle in degrees.</summary>
    public float YawDeg;
    /// <summary>Target turret azimuth angle in degrees.</summary>
    public float TargetYawDeg;
    /// <summary>Hydraulic/hand traverse speed in degrees per second (e.g. 24 deg/s for M4 Sherman).</summary>
    public float YawSpeedDegPerSec;
    /// <summary>Current gun elevation/depression pitch in degrees (+ = up, - = depression).</summary>
    public float PitchDeg;
    /// <summary>Target gun elevation/depression pitch in degrees.</summary>
    public float TargetPitchDeg;
    /// <summary>Gun elevation speed in degrees per second.</summary>
    public float PitchSpeedDegPerSec;
    /// <summary>Maximum gun depression (negative degrees, e.g. -10 deg for M4 Sherman).</summary>
    public float MinPitchDeg;
    /// <summary>Maximum gun elevation (positive degrees, e.g. +25 deg for M4 Sherman).</summary>
    public float MaxPitchDeg;
    /// <summary>Local trunnion pivot point inside the turret's front mantlet opening.</summary>
    public Vector3 TrunnionLocalOffset;
    /// <summary>Entity prototype ID of the real editable weapon mounted on this trunnion (e.g. "TankGun75mmItem").</summary>
    public string? MountedWeaponProto;
    /// <summary>Live mounted weapon entity mated to this turret's trunnion.</summary>
    [YamlIgnore] public Entity MountedWeaponEntity;
    /// <summary>Current recoil kickback distance along the gun's -Z cradle axis (m).</summary>
    [YamlIgnore] public float RecoilOffsetMeters;

    public TurretRingComponent()
    {
        ParentHull = Entity.Null;
        RingLocalPosition = new Vector3(0f, 1.50f, 0.05f);
        YawDeg = 0f;
        TargetYawDeg = 0f;
        YawSpeedDegPerSec = 24f;
        PitchDeg = 0f;
        TargetPitchDeg = 0f;
        PitchSpeedDegPerSec = 10f;
        MinPitchDeg = -10f;
        MaxPitchDeg = 25f;
        TrunnionLocalOffset = new Vector3(0f, 0.42f, 0.85f);
        MountedWeaponProto = "TankGun75mmItem";
        MountedWeaponEntity = Entity.Null;
        RecoilOffsetMeters = 0f;
    }
}

/// <summary>Marks a real weapon entity as mated to a vehicle turret trunnion cradle.</summary>
public struct TurretMountedWeaponComponent : IComponent
{
    public Entity TurretEntity;
    public Vector3 MountSocketLocalPos;
    public Quaternion MountSocketLocalRot;
}
