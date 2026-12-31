namespace Asswipe.Shared.Components.Movement;

public enum MovementMode : byte
{
    /// <summary>On a lane of the nearest LaneTrack: along-track movement, lane hops.</summary>
    Lane = 0,
    /// <summary>Inside a FreeRoamZone (or with no track at all): tank controls.</summary>
    Free,
    /// <summary>Running along a wall (side) or up it (front).</summary>
    WallRun,
    /// <summary>Off the ground: jump, fall, wall jump.</summary>
    Airborne,
    /// <summary>Locked by a ragdoll, knockdown or scripted move; movement does nothing.</summary>
    Disabled,
    /// <summary>Hanging from a ledge by the hands (Overgrowth's ledge grab): shimmy along it, climb up, or drop.</summary>
    LedgeHang,
    /// <summary>Pulling up over a ledge onto its top (a scripted path; ends standing on top).</summary>
    LedgeClimb,
    /// <summary>Holding a wall with the grab on button: hands and feet on it, moving up, down and along it.</summary>
    Climb,
    /// <summary>Where nothing pulls: flying straight on and tumbling, or holding on to something.</summary>
    Float,
    /// <summary>In water too deep to stand in: treading water, swimming or diving.</summary>
    Swim,
    /// <summary>In a chair, which it goes along with.</summary>
    Sit,
    /// <summary>Prone low-profile crawl (0.45 m clearance): fits through ducts, under vehicles, and tight ship holes.</summary>
    Crawl,
    /// <summary>Automatic 4-point limb-hold scramble &amp; bracing across buggies, trusses, narrow opposing walls, and ladders.</summary>
    Scramble,
    /// <summary>Contextual momentum-preserving parkour vault (Safety, Speed, Kong, Lazy, Dash).</summary>
    Vault,
    /// <summary>Stage 5B horizontal bar laché swing, bar kip-up, vertical corner pole whip, or vertical pole climb/slide.</summary>
    PoleSwing
}

