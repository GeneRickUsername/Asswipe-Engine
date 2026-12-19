using System.Numerics;
using Asswipe.Shared.Animation;

namespace Asswipe.Shared.Components.IK;

/// <summary>
/// Foot placement against the world (<c>surface:</c> on <c>ProceduralLocomotion</c>). Each foot target from the stride
/// cycle is probed with world ray casts:
/// <list type="bullet">
/// <item><b>Ground</b>: a ray down through the target finds the surface under the foot (steps, slopes, kerbs) within
/// <see cref="MaxStepUp"/> above and <see cref="MaxStepDown"/> below the plane the body stands on; the whole stride
/// (planted and swinging) moves up or down with it, and the foot tilts toward the surface's slope (up to <see cref="MaxTilt"/> degrees).</item>
/// <item><b>Pelvis</b>: when a foot's ground is lower than the body's, the hips drop so that leg can still reach it.</item>
/// <item><b>Walls</b>: a ray from the body's centre line out to the foot, and one along the toes, stop the foot (and
/// its toes) <see cref="WallClearance"/> short of a steep surface instead of letting it go through.</item>
/// </list>
/// Changes in height and in the wall push-back are eased (<see cref="Smoothing"/>), so a step edge does not snap.
/// </summary>
public sealed class FootSurfaceSettings
{
    public bool Enabled = true;
    /// <summary>Highest ground (m above the body's plane) a foot steps up onto; higher counts as a wall.</summary>
    public float MaxStepUp = 0.45f;
    /// <summary>Deepest ground (m below the body's plane) a foot reaches down to; deeper leaves it at the body's plane.</summary>
    public float MaxStepDown = 0.5f;
    /// <summary>Surfaces whose normal is within this many degrees of up are ground; steeper ones are walls.</summary>
    public float GroundAngle = 50f;
    /// <summary>Most the foot tilts to match a slope (degrees); 0 keeps it as posed.</summary>
    public float MaxTilt = 30f;
    /// <summary>Ankle to toe tip along the foot (m), probed for walls in front of the toes.</summary>
    public float ToeLength = 0.16f;
    /// <summary>Gap kept between the foot and a wall (m).</summary>
    public float WallClearance = 0.04f;
    /// <summary>Lower the hips so a foot can reach ground below the body's plane.</summary>
    public bool DropPelvis = true;
    /// <summary>Most the hips drop (m).</summary>
    public float MaxPelvisDrop = 0.3f;
    /// <summary>Easing rate (1/s) of height, tilt and wall changes; 0 = instant.</summary>
    public float Smoothing = 18f;
}

