using Silk.NET.Maths;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.AI;

public enum SquadRole : byte
{
    Rifleman = 0,
    Leader = 1,
    Gunner = 2,
    Flanker = 3
}

public enum SquadOrder : byte
{
    None = 0,
    Hold = 1,
    Patrol = 2,
    Advance = 3,
    Suppress = 4,
    FlankLeft = 5,
    FlankRight = 6,
    TakeCover = 7,
    Regroup = 8
}

/// <summary>
/// S.T.A.L.K.E.R.-style autonomous squad membership: nearby same-faction AI auto-group into squads, elect a leader,
/// share spotted enemy intel across the squad, and execute tactical directives (<see cref="Order"/>) issued by the leader.
/// </summary>
public struct SquadMemberComponent : IComponent
{
    /// <summary>0 = ungrouped (SquadAiSystem auto-assigns into a nearby same-faction squad).</summary>
    public int SquadId;
    public SquadRole Role;
    [YamlIgnore] public SquadOrder Order;
    [YamlIgnore] public Vector3D<double> OrderPoint;
    [YamlIgnore] public Entity OrderTarget;
    [YamlIgnore] public float OrderTimer;
}
