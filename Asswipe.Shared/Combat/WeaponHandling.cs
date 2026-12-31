using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>Generic weapon carry &amp; aiming posture applicable to rifles, carbines, shotguns, pistols, and slung gear.</summary>
public enum WeaponCarryPosture : byte
{
    None = 0,
    /// <summary>Relaxed port / balance-point administrative carry with low muzzle and minimal arm tension.</summary>
    RelaxedCarry,
    /// <summary>Hands-free 2-point diagonal front patrol hang across the chest (buttstock high-right, muzzle down-left).</summary>
    PatrolSlingHang,
    /// <summary>Hands-free 2-point diagonal back carry (buttstock high-right behind shoulder, muzzle down-left, strap across chest).</summary>
    BackSlingCarry,
    /// <summary>Traditional American over-the-right-shoulder muzzle-up carry with right hand steadying the strap.</summary>
    ShoulderSlingCarry,
    /// <summary>FM 3-22.9 Low Ready: stock anchored in shoulder pocket, muzzle depressed ~34 deg, clear field of view over sights.</summary>
    LowReady,
    /// <summary>Compressed CQB High Ready: stock tucked tightly at chest/pectoral, muzzle angled up ~38 deg, elbows tight to ribs.</summary>
    HighReady,
    /// <summary>Point-shoot / hipfire index: weapon indexed tightly to chest/ribs, barrel level on target line.</summary>
    Hipfire,
    /// <summary>Full Aim Down Sights: squared athletic stance, stock seated in pectoral-deltoid shoulder pocket, crisp cheek weld.</summary>
    Ads,
}

/// <summary>Generic multi-phase weapon handling &amp; slinging transition animations.</summary>
public enum WeaponHandlingAction : byte
{
    None = 0,
    /// <summary>2-point sling "loop-throw / swim-through": opens sling window between weapon and strap, lifts over head/shoulder, swims arm &amp; head through around torso.</summary>
    DonSlingLoopThrow,
    /// <summary>Front-to-back sling stow: swims support arm out of loop and sweeps rifle cleanly over shoulder onto diagonal back carry.</summary>
    SwimToBackSling,
    /// <summary>Quick presentation from front patrol sling hang directly into Low Ready and ADS cheek weld.</summary>
    PresentFromSling,
    /// <summary>Reverse overhead doffing / un-slinging from torso carry back into free two-hand carry.</summary>
    DoffSlingOverhead,
}

/// <summary>Topological routing state of a 2-point weapon sling relative to the wearer's torso and head.</summary>
public enum WeaponSlingTopology : byte
{
    /// <summary>Strap hangs freely in a gravity catenary beneath the weapon (unslung / administrative carry).</summary>
    FreeHanging = 0,
    /// <summary>Strap is actively held/spread wide open below/beside the weapon to form a swim-through loop window.</summary>
    OpenLoopFront,
    /// <summary>Loop is being thrown/swept overhead around the skull &amp; shoulders during donning or doffing.</summary>
    PassingOverHead,
    /// <summary>Worn diagonally across torso (front rifle hang, ADS, Low/High Ready): over firing shoulder, across upper back, under support armpit.</summary>
    CrossBodyFront,
    /// <summary>Worn diagonally for back carry: over firing shoulder, diagonally across chest, under support armpit to rear muzzle swivel.</summary>
    CrossBodyBack,
    /// <summary>Traditional American over-right-shoulder loop: strap drapes directly over front of right shoulder/deltoid.</summary>
    OverRightShoulder,
}

/// <summary>Resolved weapon-local attachment anchors for generic carrying, aiming, and 2-point sling physics.</summary>
public readonly record struct WeaponHandlingGeometry(
    Vector3 GripLocal,
    Vector3 SupportHandLocal,
    Vector3 SightLocal,
    Vector3 FrontSightLocal,
    Vector3 MuzzleLocal,
    Vector3 ButtstockLocal,
    Vector3 SlingFrontLocal,
    Vector3 SlingRearLocal,
    bool HasTwoPointSling,
    bool IsTwoHanded)
{
    /// <summary>Canonical M16A2/A4 geometry fallback (matches <c>Assets/Prototypes/Weapons/M16.yml</c> &amp; <c>m16.glb</c>).</summary>
    public static WeaponHandlingGeometry M16Default => new(
        GripLocal: new Vector3(-0.012f, -0.022f, -0.056f),
        SupportHandLocal: new Vector3(0.011f, 0.0525f, 0.225f),
        SightLocal: new Vector3(0f, 0.1275f, -0.03f),
        FrontSightLocal: new Vector3(0f, 0.13f, 0.452f),
        MuzzleLocal: new Vector3(0f, 0.072f, 0.546f),
        ButtstockLocal: new Vector3(0f, 0.040f, -0.275f),
        SlingFrontLocal: new Vector3(0f, 0.037f, 0.437f),
        SlingRearLocal: new Vector3(0f, -0.034f, -0.245f),
        HasTwoPointSling: true,
        IsTwoHanded: true);

    /// <summary>
    /// Resolves generic handling &amp; sling swivel anchors from any <see cref="WeaponDefinitionPrototype"/>:
    /// uses authored <c>SlingFront</c>/<c>SlingRear</c> sockets when present and falls back cleanly to geometric
    /// muzzle/stock derivation so ANY long gun, shotgun, carbine, or slung weapon works generically!
    /// </summary>
    public static WeaponHandlingGeometry Resolve(WeaponDefinitionPrototype? def)
    {
        if (def == null) return M16Default;

        Vector3 grip = def.FindSocket(WeaponSocketKind.Grip)?.Position ?? new Vector3(0f, -0.02f, -0.05f);
        var suppSock = def.FindSocket(WeaponSocketKind.SupportHand);
        var muzzleSock = def.FindSocket(WeaponSocketKind.Muzzle);
        Vector3 muzzle = muzzleSock?.Position ?? (def.MeleeTip() ?? new Vector3(0f, 0.06f, 0.50f));
        Vector3 sight = def.FindSocket(WeaponSocketKind.Sight)?.Position ?? new Vector3(0f, muzzle.Y + 0.045f, grip.Z + 0.02f);
        Vector3 frontSight = def.FindSocket(WeaponSocketKind.FrontSight)?.Position ?? new Vector3(0f, sight.Y, muzzle.Z - 0.08f);

        float lengthAhead = muzzle.Z - grip.Z;
        bool isLongWeapon = suppSock != null || lengthAhead > 0.34f;
        Vector3 support = suppSock?.Position ?? (isLongWeapon
            ? new Vector3(0.01f, muzzle.Y - 0.015f, grip.Z + lengthAhead * 0.48f)
            : grip + new Vector3(0.02f, -0.01f, 0.02f));

        Vector3 buttstock = isLongWeapon
            ? new Vector3(0f, muzzle.Y - 0.03f, grip.Z - 0.22f)
            : grip + new Vector3(0f, 0.02f, -0.05f);

        var frontSwivelSock = def.FindSocket(WeaponSocketKind.SlingFront);
        var rearSwivelSock = def.FindSocket(WeaponSocketKind.SlingRear);
        bool hasExplicitSwivels = frontSwivelSock != null && rearSwivelSock != null;

        Vector3 slingFront = frontSwivelSock?.Position ?? new Vector3(0f, muzzle.Y - 0.035f, grip.Z + lengthAhead * 0.82f);
        Vector3 slingRear = rearSwivelSock?.Position ?? new Vector3(0f, buttstock.Y - 0.07f, buttstock.Z + 0.03f);

        bool hasSling = hasExplicitSwivels || isLongWeapon || def.FindSocket("Sling") != null;
        return new WeaponHandlingGeometry(grip, support, sight, frontSight, muzzle, buttstock, slingFront, slingRear, hasSling, isLongWeapon);
    }
}
