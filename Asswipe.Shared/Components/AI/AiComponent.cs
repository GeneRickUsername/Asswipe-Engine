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
}

/// <summary>
/// A simple fighter's brain (<c>- type: Ai</c>). AiSystem sweeps a look direction across the view (<see cref="ScanSweep"/>
/// either side of the facing); any enemy (a character of another <see cref="Team"/>; a character without a brain is team 0)
/// inside the view cone, in range and in line of sight is put in <see cref="Memory"/> with its position. The brain walks
/// (or runs) to the remembered position of the nearest one, and once in reach fights it with the move map: attacks on a
/// rhythm, and raises its guard when it sees a blow coming (after its reaction time).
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
    /// <summary>Seconds between its attacks (randomised between the two).</summary>
    public float AttackIntervalMin;
    public float AttackIntervalMax;
    /// <summary>Seconds from seeing a blow start to raising the guard, and the chance it tries to guard at all.</summary>
    public float ReactionTime;
    public float GuardChance;
    /// <summary>Turn rate (degrees per second) toward where it is going.</summary>
    public float TurnRate;

    [YamlIgnore] public AiState State;
    [YamlIgnore] public List<AiMemory>? Memory;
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
        AttackIntervalMin = 0.5f;
        AttackIntervalMax = 1.2f;
        ReactionTime = 0.12f;
        GuardChance = 0.7f;
        TurnRate = 360f;
        State = AiState.Scan;
        Memory = null;
        Target = Entity.Null;
        Look = Vector3.UnitZ;
        ScanPhase = 0f;
        AttackTimer = 0.5f;
        ReactTimer = -1f;
        GuardHold = 0f;
        SearchTime = 0f;
    }
}
