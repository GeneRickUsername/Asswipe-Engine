using System.Numerics;
using Silk.NET.Maths;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.AI;

/// <summary>What the brain is doing.</summary>
public enum AiState : byte
{
    /// <summary>Sweeping its look across its view, nothing in memory.</summary>
    Scan = 0,
    /// <summary>Heading for where it last saw an enemy.</summary>
    Chase,
    /// <summary>In reach: trading blows, guarding against the enemy's.</summary>
    Fight,
    /// <summary>Got to where the enemy was and it is gone: looking around before it forgets.</summary>
    Search,
}

/// <summary>One enemy the character has seen: who, where it was last seen, and how long ago.</summary>
public struct AiMemory
{
    public Entity Entity;
    public Vector3D<double> Position;
    public float Age;
    public bool Visible;
    /// <summary>Lying on the floor (knocked down, out cold) when last seen, how long the brain has been beating it there,
    /// and whether it gave up on it (<see cref="AiComponent.BeatdownSeconds"/>) until it is back on its feet.</summary>
    public bool Down;
    public float DownFor;
    public bool Spared;
}

/// <summary>A character that struck this one (hit or blocked): fair game whatever its team, for <see cref="Left"/> seconds.</summary>
public struct AiGrudge
{
    public Entity Entity;
    public float Left;
}

/// <summary>
/// A simple fighter's brain (<c>- type: Ai</c>). AiSystem sweeps a look direction across the view (<see cref="ScanSweep"/>
/// either side of the facing); any enemy (a character of another <see cref="Team"/>; a character without a brain is team 0)
/// inside the view cone, in range and in line of sight is put in <see cref="Memory"/> with its position. The brain walks
/// (or runs) to the remembered position of the nearest one, and once in reach fights it with the move map: attacks on a
/// rhythm, and raises its guard when it sees a blow coming (after its reaction time).
/// <para>Beatdowns: a target that goes down is not let off. The brain closes in over the body and kicks it on a fast
/// rhythm (<see cref="BeatdownIntervalMin"/>..<see cref="BeatdownIntervalMax"/>) until it gets up, dies, or
/// <see cref="BeatdownSeconds"/> pass. <see cref="Aggression"/> shortens the gaps between blows and makes it rush a target
/// that is reeling (staggering, stumbling, woozy, getting up). With <see cref="Infighting"/>, its own side is fair game too:
/// any character that strikes it becomes a target for <see cref="GrudgeSeconds"/>, and anyone lying on the floor nearby,
/// ally or not, gets a beating.</para>
/// </summary>
public struct AiComponent : IComponent
{
    public int Team;
    /// <summary>How far it sees (m), and the half-angle of its view cone (degrees).</summary>
    public float ViewDistance;
    public float ViewAngle;
    /// <summary>How far either side of the facing the look sweeps while scanning (degrees), and its sweep rate (Hz).</summary>
    public float ScanSweep;
    public float ScanRate;
    /// <summary>Seconds an enemy out of sight stays in memory.</summary>
    public float MemorySeconds;
    /// <summary>Distance (m, centre to centre) it closes to before striking; it runs when further than <see cref="RunDistance"/>.</summary>
    public float AttackRange;
    public float RunDistance;
    /// <summary>Spacing from a target on its feet (m, centre to centre): it holds its weapon's range (arm length plus the
    /// weapon's length; fists and claws are the arm alone, see CombatActionSystem.WeaponRange) give or take this much.
    /// Further out it steps in, closer it steps back, in between it holds its ground, so it isn't in the target's face.
    /// Negative = off (it closes to <see cref="AttackRange"/>).</summary>
    public float SpacingTolerance;
    /// <summary>The same for a body lying on the floor (m, to its pelvis): close enough for a kick to come down on it,
    /// without standing on it (and tripping over it). 0 = off.</summary>
    public float BeatdownKeepDistance;
    /// <summary>Seconds between its attacks (randomised between the two).</summary>
    public float AttackIntervalMin;
    public float AttackIntervalMax;
    /// <summary>Seconds from seeing a blow start to raising the guard, and the chance it tries to guard at all.</summary>
    public float ReactionTime;
    public float GuardChance;
    /// <summary>Turn rate (degrees per second) toward where it is going.</summary>
    public float TurnRate;
    /// <summary>0..1: how hard it presses. Shortens the gaps between its attacks (by up to half) and makes it rush in on a
    /// target that is reeling.</summary>
    public float Aggression;
    /// <summary>Keeps fighting a target that goes down: closes to <see cref="BeatdownRange"/> (m, to the body) and kicks it
    /// every <see cref="BeatdownIntervalMin"/>..<see cref="BeatdownIntervalMax"/> s, for at most <see cref="BeatdownSeconds"/>
    /// (then it leaves it be until it is up again). Off: a downed target is ignored.</summary>
    public bool Beatdown;
    public float BeatdownRange;
    public float BeatdownIntervalMin;
    public float BeatdownIntervalMax;
    public float BeatdownSeconds;
    /// <summary>Turns on its own side: anyone who strikes it is a target for <see cref="GrudgeSeconds"/>, and anyone down
    /// within sight gets a beatdown, team or not.</summary>
    public bool Infighting;
    public float GrudgeSeconds;
    /// <summary>Draws a weapon it carries (a belted sword, the best melee weapon of its loadout) when it goes for a target
    /// with its hands empty, instead of fighting bare-handed. Off: it fights with whatever it holds.</summary>
    public bool DrawWeapons;
    /// <summary>A dummy brain: draws its weapon and does nothing else (no looking, moving, targeting or attacking). It still
    /// defends on its own through the auto parry.</summary>
    public bool DrawOnly;

    [YamlIgnore] public AiState State;
    [YamlIgnore] public List<AiMemory>? Memory;
    [YamlIgnore] public List<AiGrudge>? Grudges;
    [YamlIgnore] public Entity Target;
    /// <summary>Current look direction (world, horizontal) and the scan phase.</summary>
    [YamlIgnore] public Vector3 Look;
    [YamlIgnore] public float ScanPhase;
    /// <summary>Body turn still to make (radians): after each full sweep of the look with nothing found, the body turns
    /// to face a new way (a deliberate turn, not a constant spin).</summary>
    [YamlIgnore] public float ScanTurn;
    [YamlIgnore] public float AttackTimer;
    [YamlIgnore] public float ReactTimer;
    [YamlIgnore] public float GuardHold;
    [YamlIgnore] public float SearchTime;

    public AiComponent()
    {
        Team = 1;
        ViewDistance = 14f;
        ViewAngle = 55f;
        ScanSweep = 70f;
        ScanRate = 0.25f;
        MemorySeconds = 12f;
        AttackRange = 1.05f;
        RunDistance = 4f;
        SpacingTolerance = 0.1f;
        BeatdownKeepDistance = 0.6f;
        AttackIntervalMin = 0.5f;
        AttackIntervalMax = 1.2f;
        ReactionTime = 0.12f;
        GuardChance = 0.7f;
        TurnRate = 360f;
        Aggression = 0.5f;
        Beatdown = true;
        BeatdownRange = 0.95f;
        BeatdownIntervalMin = 0.35f;
        BeatdownIntervalMax = 0.8f;
        BeatdownSeconds = 8f;
        Infighting = false;
        GrudgeSeconds = 20f;
        DrawWeapons = true;
        State = AiState.Scan;
        Memory = null;
        Grudges = null;
        Target = Entity.Null;
        Look = Vector3.UnitZ;
        ScanPhase = 0f;
        AttackTimer = 0.5f;
        ReactTimer = -1f;
        GuardHold = 0f;
        SearchTime = 0f;
    }
}
