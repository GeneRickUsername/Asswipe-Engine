using Asswipe.Shared.YAML;
using Silk.NET.Maths;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.AI;

public enum NpcRoutineMode : byte
{
    Scheduled = 0,
    Talking = 1,
    Grabbing = 2,
    EventOverride = 3,
    Combat = 4,
    DownedEssential = 5
}

public enum NpcActivity : byte
{
    Idle = 0,
    Work = 1,
    Guard = 2,
    Queue = 3,
    Drink = 4,
    Patrol = 5,
    Sleep = 6,
    Flee = 7
}

/// <summary>One time window in a reusable daily NPC schedule (supports wrapping past midnight).</summary>
public sealed class NpcScheduleBlock
{
    /// <summary>Start hour in [0, 24) (e.g. 18.0 = 6:00 PM).</summary>
    public float StartHour { get; set; }
    /// <summary>End hour in (0, 24] (e.g. 22.5 = 10:30 PM). If EndHour &lt; StartHour, wraps across midnight.</summary>
    public float EndHour { get; set; } = 24f;
    public NpcActivity Activity { get; set; } = NpcActivity.Idle;
    /// <summary>SmartObject tag to lease (e.g. "PawnCounter", "GatePost", "DiveBar", "AirstripPad").</summary>
    public string SmartObjectTag { get; set; } = string.Empty;
    /// <summary>Optional district/zone filter (e.g. "LowerDistrict", "InnerCity").</summary>
    public string Zone { get; set; } = string.Empty;
    /// <summary>Movement speed scale (0..1 walk, &gt; 1 triggers run).</summary>
    public float MoveSpeed { get; set; } = 0.75f;
    public bool LookAround { get; set; } = true;

    public bool ContainsHour(float hour)
    {
        float h = ((hour % 24f) + 24f) % 24f;
        if (StartHour <= EndHour) return h >= StartHour && h < EndHour;
        return h >= StartHour || h < EndHour;
    }
}

/// <summary>YAML-authored daily schedule assigned to one or more scheduled NPCs.</summary>
public sealed class NpcSchedulePrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    public List<NpcScheduleBlock> Blocks { get; set; } = new();

    public NpcScheduleBlock? BlockAt(float hour)
    {
        foreach (var b in Blocks)
            if (b.ContainsHour(hour)) return b;
        return Blocks.Count > 0 ? Blocks[0] : null;
    }
}

/// <summary>
/// A world interaction anchor (shop counter, guard post, bar stool, queue slot, patrol point) with an exclusive
/// reservation lease so multiple NPCs never collide or jitter-fight over the same spot.
/// </summary>
public struct SmartObjectComponent
{
    public string Tag;
    public string Zone;
    public NpcActivity Activity;
    public float InteractionRadius;
    public bool UseFacing;
    public float FacingYaw;
    /// <summary>Current leasing NPC entity, or <see cref="Entity.Null"/> when free.</summary>
    public Entity OccupiedBy;
    /// <summary>Remaining lease duration (auto-expires if the holder dies or is despawned).</summary>
    public float LeaseSecondsLeft;
}

/// <summary>
/// Drives a reliable, quest-safe scheduled NPC: daily routines + exclusive smart objects + bounded zone tether +
/// physical grab chases + essential NPC off-screen anti-softlock recovery.
/// </summary>
public struct NpcRoutineComponent
{
    public string ScheduleId;
    public string HomeZone;
    /// <summary>Soft tether radius around <see cref="HomePosition"/> so sandboxing never wanders off the map.</summary>
    public float TetherRadius;
    public Vector3D<double> HomePosition;
    public bool HomeInitialized;

    public NpcRoutineMode Mode;
    public Entity ActiveSmartObject;

    /// <summary>Non-empty overrides the schedule (e.g. "AirstripPad" during an evacuation or riot mobilization).</summary>
    public string EventOverrideTag;
    public float EventOverrideTimer;

    // --- Physical Grab Pursuit ---
    public Entity GrabTarget;
    public float GrabReachMeters;
    public float GrabLeashRadius;
    public float GrabTimeoutSeconds;
    public float GrabElapsed;

    // --- Essential Anti-Softlock Recovery ---
    public bool Essential;
    public float RecoveryDelaySeconds;
    public float MinRecoveryPlayerDistance;
    public float DownedElapsed;
    public int TimesShot;

    public static NpcRoutineComponent Default => new()
    {
        ScheduleId = string.Empty,
        HomeZone = string.Empty,
        TetherRadius = 28f,
        GrabReachMeters = 1.45f,
        GrabLeashRadius = 14f,
        GrabTimeoutSeconds = 12f,
        Essential = false,
        RecoveryDelaySeconds = 20f,
        MinRecoveryPlayerDistance = 14f
    };
}

// --- Events for third-party games & mods to hook via [Event] without modifying engine code ---

/// <summary>Published when the in-game world clock crosses a new whole hour.</summary>
public struct WorldClockHourChangedEvent
{
    public int PreviousHour;
    public int CurrentHour;
    public int Day;
}

/// <summary>Published when a scheduled NPC physically reaches and grabs the player.</summary>
public struct NpcGrabbedPlayerEvent
{
    public Entity Npc;
    public Entity Player;
    public string NpcId;
    /// <summary>Third-party handlers can set Handled = true to override default knockback/detain behavior.</summary>
    public bool Handled;
}

/// <summary>Published when the player dodges out of an NPC's grab lunge / leash (sets DODGED_GRAB_PISSED).</summary>
public struct NpcGrabDodgedEvent
{
    public Entity Npc;
    public Entity Player;
    public string NpcId;
}

/// <summary>Published when an essential NPC recovers off-screen back at their post.</summary>
public struct EssentialNpcRecoveredEvent
{
    public Entity Npc;
    public string NpcId;
    public int TimesShot;
}

/// <summary>Shared simulation clock driving NPC schedules and timed deadlines.</summary>
public sealed class WorldClockState
{
    /// <summary>Current hour of day in [0, 24). Defaults to 18.0 (6:00 PM Evening).</summary>
    public float HourOfDay { get; set; } = 18.0f;
    public int Day { get; set; } = 1;
    /// <summary>In-game minutes elapsed per real second (e.g. 0.25 = 6 hours in 24 real minutes).</summary>
    public float GameMinutesPerRealSecond { get; set; } = 0.25f;
    public bool Paused { get; set; }

    public int WholeHour => (int)MathF.Floor(((HourOfDay % 24f) + 24f) % 24f);

    public bool Advance(float deltaSeconds, out int prevHour, out int curHour)
    {
        prevHour = WholeHour;
        curHour = prevHour;
        if (Paused || deltaSeconds <= 0f) return false;

        HourOfDay += (deltaSeconds * GameMinutesPerRealSecond) / 60f;
        while (HourOfDay >= 24f)
        {
            HourOfDay -= 24f;
            Day++;
        }
        curHour = WholeHour;
        return curHour != prevHour;
    }
}
