using System.Numerics;
using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// A weapon or arm held against an opponent's (<c>- type: Bind</c>; BindSystem, BindContactSystem). The bind runs on the
/// attacker's numbers; each fighter rolls with its own.
/// </summary>
[NotReplicated]
public struct BindComponent : IComponent
{
    /// <summary>Contacts that would part slower than this (m/s: the parry's restitution, closing speed and quality) bind: with
    /// a weapon on either side, and arm on arm. A light sword blow met by a sharp parry parts at about 0.4.</summary>
    public float WeaponBounceSpeed = 0.3f, LimbBounceSpeed = 0.15f;
    /// <summary>What leverage is worth on the roll from the grip to the tip, and what each doubling of mass is, up to a limit.</summary>
    public float LeverageRange = 6f, MassPerDoubling = 1f, MassMost = 3f;
    /// <summary>What a whole arm is worth on the roll over a useless one.</summary>
    public float ArmConditionRange = 5f;
    /// <summary>Seconds between the rolls for control, and the control (of 1) each point of margin is worth.</summary>
    public float RollInterval = 0.5f, ControlPerMargin = 0.05f;
    /// <summary>Added to a push, and the margin a wind needs to get round the guard.</summary>
    public int PushBonus = 2, WindMargin = 4;
    /// <summary>Most control (of 1) the opponent may have for a fighter to leave the bind without a roll.</summary>
    public float FreeExitControl = 0.25f;
    /// <summary>Seconds between a fighter's actions in the bind, and the opening a won bind gives.</summary>
    public float ActionTime = 0.3f, OpeningTime = 0.7f;
    /// <summary>How fast the contact slides along the surfaces and how fast full control drives the other back (m/s).</summary>
    public float SlideSpeed = 2.5f, PushSpeed = 0.35f;
    /// <summary>How fast the hands close the gap or overlap (1/s), and how far (m) a hand is moved off where it met.</summary>
    public float Follow = 10f, MaxShift = 0.45f;
    /// <summary>The surfaces this far apart (m), or past a tip by the second, for this long (s) have slipped off each other.</summary>
    public float SlipGap = 0.2f, TipGap = 0.03f, SlipTime = 0.25f;
    /// <summary>Longest a bind lasts, the time before the next, and how long the arm takes into it and out of it (s).</summary>
    public float MaxTime = 3f, Cooldown = 0.6f, BlendTime = 0.1f;
    /// <summary>A forearm's thickness (m), and the share of the arm's length the hand may reach.</summary>
    public float ArmRadius = 0.045f, ArmReach = 0.98f;

    [YamlIgnore] public Entity Opponent = Entity.Null;
    [YamlIgnore] public bool Left, Armed;
    /// <summary>Where the contact is on this fighter's surface: 0 at the grip, 1 at the tip.</summary>
    [YamlIgnore] public float Fraction;
    /// <summary>This fighter's control of the bind (-1..1).</summary>
    [YamlIgnore] public float Control;
    /// <summary>Where the hand is held, and where it was when the two met (metres in the body's frame).</summary>
    [YamlIgnore] public Vector3 Hand, HandMet;
    /// <summary>How the hand was turned when the two met (in the body's frame): the blade keeps its line.</summary>
    [YamlIgnore] public Quaternion HandTurn = Quaternion.Identity;
    [YamlIgnore] public float Weight, ActionLeft, CooldownLeft;

    public readonly bool Bound => Opponent != Entity.Null;

    public BindComponent() { }
}
