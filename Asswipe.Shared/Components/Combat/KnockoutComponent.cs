using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>Where a knockout is (see <see cref="KnockoutComponent"/>).</summary>
public enum KnockoutState : byte
{
    None = 0,
    /// <summary>Rocked: swaying and stumbling, trying to stay on its feet.</summary>
    Woozy = 1,
    /// <summary>The legs give way: the active ragdoll's hold on the pose fades and it goes down.</summary>
    Falling = 2,
    /// <summary>Out cold on the floor; it gets up once this ends.</summary>
    Out = 3
}

/// <summary>
/// Knockouts from blows to the head (<c>- type: Knockout</c>), all procedural. Head (and, at half, neck) hits build up
/// <see cref="Daze"/> by their impulse. Past <see cref="WoozyAt"/> the character is rocked: the guard drops, the head lolls,
/// the body sways and the feet stumble after the sway to stay under it, for a while (shorter the harder it was rocked);
/// then the legs give way and it falls (the ragdoll's balance and pose matching fade out over <see cref="CollapseTime"/>)
/// and lies out cold for <see cref="OutTime"/> before getting up. Past <see cref="InstantAt"/> it goes down at once.
/// Characters that take a head hit without one get the defaults.
/// </summary>
public struct KnockoutComponent : IComponent
{
    /// <summary>Daze per N·s of impulse a head hit lands (after armor and guards). A neck hit counts half.</summary>
    public float DazePerImpulse;
    /// <summary>Daze lost per second while on the feet and not rocked.</summary>
    public float DazeDecay;
    /// <summary>Daze that rocks the character (woozy, then down).</summary>
    public float WoozyAt;
    /// <summary>Daze that drops it at once (lights out, no stumbling).</summary>
    public float InstantAt;
    /// <summary>
    /// Daze still left when the woozy stretch ends that takes the legs (it falls). Below it the body has fought its way
    /// back: it rights itself and fights on. The daze wears off (at <see cref="DazeDecay"/>) while it staggers.
    /// </summary>
    public float FallAt;
    /// <summary>Seconds of stumbling before the fall: <see cref="WoozyMaxTime"/> just past <see cref="WoozyAt"/>, down to
    /// <see cref="WoozyMinTime"/> near <see cref="InstantAt"/>.</summary>
    public float WoozyMinTime;
    public float WoozyMaxTime;
    /// <summary>Sway of the body (degrees of lean) at its widest, growing toward the fall.</summary>
    public float SwayDegrees;
    /// <summary>Speed (m/s) of the stumbling steps at full sway.</summary>
    public float StumbleSpeed;
    /// <summary>How much of the keys (or the AI's steering) a woozy character still has (0..1).</summary>
    public float Control;
    /// <summary>Knee bend (crouch spring target) when rocked, and at the fall.</summary>
    public float WoozyCrouchStart;
    public float WoozyCrouchEnd;
    /// <summary>How far the head lolls (degrees).</summary>
    public float HeadLollDegrees;
    /// <summary>Seconds the legs take to give way.</summary>
    public float CollapseTime;
    /// <summary>Seconds out cold on the floor.</summary>
    public float OutTime;
    /// <summary>Ragdoll muscle while out cold (the tissue tension still holds a relaxed pose).</summary>
    public float OutMuscle;

    [YamlIgnore] public float Daze;
    [YamlIgnore] public KnockoutState State;
    [YamlIgnore] public float Time;
    [YamlIgnore] public float Duration;
    /// <summary>Sway (unit-ish, ground plane, world) and its velocity: a wandering, slowly widening lean.</summary>
    [YamlIgnore] public Vector3 Sway;
    [YamlIgnore] public Vector3 SwayVelocity;
    [YamlIgnore] public float NoisePhase;
    [YamlIgnore] public bool SavedAutoDefend;
    [YamlIgnore] public float StartPoseMatch;
    [YamlIgnore] public float StartBalance;
    [YamlIgnore] public float StartMuscle;
    /// <summary>Rung by a knockdown-level head blow (KnockoutSystem): the daze doesn't wear off while it stumbles, and the
    /// woozy stretch always ends in the fall.</summary>
    [YamlIgnore] public bool Rung;
    /// <summary>Knockouts so far (tests).</summary>
    [YamlIgnore] public int Count;

    /// <summary>0..1 through the woozy stretch.</summary>
    public readonly float WoozyProgress => State == KnockoutState.Woozy && Duration > 0f ? Math.Clamp(Time / Duration, 0f, 1f) : State == KnockoutState.None ? 0f : 1f;

    public KnockoutComponent()
    {
        DazePerImpulse = 1f / 70f;
        DazeDecay = 0.15f;
        WoozyAt = 1f;
        InstantAt = 2.2f;
        FallAt = 1.45f;
        WoozyMinTime = 2f;
        WoozyMaxTime = 3.2f;
        SwayDegrees = 14f;
        StumbleSpeed = 1.5f;
        Control = 0.15f;
        WoozyCrouchStart = 0.15f;
        WoozyCrouchEnd = 0.6f;
        HeadLollDegrees = 22f;
        CollapseTime = 0.9f;
        OutTime = 3f;
        OutMuscle = 0.03f;
        Daze = 0f;
        State = KnockoutState.None;
        Time = 0f;
        Duration = 0f;
        Sway = Vector3.Zero;
        SwayVelocity = Vector3.Zero;
        NoisePhase = 0f;
        SavedAutoDefend = true;
        StartPoseMatch = 0.7f;
        StartBalance = 0.5f;
        StartMuscle = 0.6f;
        Count = 0;
    }
}
