using System;
using System.Numerics;
using Arch.Core;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.Weapons;

public enum WeaponActionKind : byte
{
    ClosedBoltSemi,
    OpenBoltAuto,
    ManualBolt,
    Bow,
    Crossbow
}

public enum FireSelectorMode : byte
{
    Safe = 0,
    Semi = 1,
    Burst = 2,
    Auto = 3
}

[Flags]
public enum AllowedFireModes : byte
{
    None = 0,
    Safe = 1 << 0,
    Semi = 1 << 1,
    Burst = 1 << 2,
    Auto = 1 << 3
}

/// <summary>
/// Live per-entity weapon state stored as an Arch IComponent.
/// ActionProgress: 0.0 = closed / un-drawn (at rest), 1.0 = fully open / fully drawn.
/// Magazine and chambered round live on child entities via hierarchy/ChildComponent.
/// </summary>
public struct RangedWeaponComponent : IComponent
{
    public WeaponActionKind ActionKind;
    public AllowedFireModes AvailableModes;
    public FireSelectorMode FireMode;

    public int BurstSize;             // e.g., 3 for M16A2/A4 burst
    public int BurstShotsRemaining;   // Tracks remaining shots in active burst

    public bool ClosedBolt;
    public float ActionProgress;      // 0.0 (closed/loose) to 1.0 (open/drawn)
    public float ActionTarget;        // Optional spring/input target (0.0 or 1.0)

    public bool HammerCocked;
    public bool SlideLockedOpen;
    public bool Latched;              // Crossbow string held by latch at full draw

    // Copied from prototype for quick access by IK/aim/rig/mechanism systems
    public Vector3D<double> PrimaryGripLocalOffset;
    public Vector3D<double> ForegripOrBowHandLocalOffset;
    public Vector3D<double> AimSightLocalOffset;

    public readonly bool IsSafetyOn => FireMode == FireSelectorMode.Safe;
    public readonly bool IsFullyOpen => ActionProgress >= 0.999f;
    public readonly bool IsClosed => ActionProgress <= 0.001f;
}