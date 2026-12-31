using System.Numerics;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Per-character generic weapon handling, carry posture, aiming biomechanics, and 2-point sling state.
/// Works identically for live gameplay firearms/long weapons and Procedural Motion Editor previews.
/// </summary>
public struct WeaponHandlingComponent : IComponent
{
    /// <summary>Current carry/aiming posture (RelaxedCarry, PatrolSlingHang, BackSlingCarry, LowReady, HighReady, Hipfire, Ads).</summary>
    public WeaponCarryPosture CarryPosture;

    /// <summary>Active multi-phase handling transition (e.g. DonSlingLoopThrow, SwimToBackSling, PresentFromSling).</summary>
    public WeaponHandlingAction ActiveAction;

    /// <summary>Normalized 0..1 progress through <see cref="ActiveAction"/>.</summary>
    public float ActionPhase;

    /// <summary>Whether the active weapon currently has a live 2-point sling attached between its front and rear swivels.</summary>
    public bool HasSling;

    /// <summary>Current sling routing topology solved by <see cref="Asswipe.Shared.Animation.ParametricWeaponHandlingModel"/>.</summary>
    public WeaponSlingTopology SlingTopology;

    /// <summary>0..1 sling loop opening / overhead clearance drive (used during DonSlingLoopThrow / DoffSlingOverhead).</summary>
    public float SlingLoopOpen;

    /// <summary>Extra sling webbing slack (m) beyond tight patrol cinch (0 = cinched tight to torso, 0.28 = wide swim-through loop).</summary>
    public float SlingSlack;

    /// <summary>When true, overrides live posture/action cleanly for Procedural Motion Editor previews and reference captures.</summary>
    public bool PreviewOverride;

    /// <summary>Optional weapon definition ID override for previews (e.g. "M16").</summary>
    public string? PreviewWeaponId;

    /// <summary>Last solved weapon transform in character space (published so WeaponPlacementSystem &amp; WeaponSlingSystem stay 100% locked).</summary>
    public bool HasSolvedWeaponPose;
    public Vector3 SolvedWeaponPosChar;
    public Quaternion SolvedWeaponRotChar;

    /// <summary>When true, hands are locked to Grip/SupportHand; when false (PatrolSlingHang / BackSlingCarry), weapon hangs on sling!</summary>
    public bool WeaponInHands;

    public static WeaponHandlingComponent Default => new()
    {
        CarryPosture = WeaponCarryPosture.LowReady,
        ActiveAction = WeaponHandlingAction.None,
        ActionPhase = 0f,
        HasSling = true,
        SlingTopology = WeaponSlingTopology.CrossBodyFront,
        SlingLoopOpen = 0f,
        SlingSlack = 0.08f,
        SolvedWeaponRotChar = Quaternion.Identity,
        WeaponInHands = true,
    };
}
