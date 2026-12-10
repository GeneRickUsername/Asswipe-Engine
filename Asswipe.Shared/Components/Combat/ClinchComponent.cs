using System.Numerics;

namespace Asswipe.Shared.Components.Combat;

/// <summary>A place on a body another fighter can take hold of: a bone, and an offset in the character's frame
/// (X left, Y up, Z forward) from the bone's head.</summary>
public sealed class ClinchSocket
{
    public string Name = string.Empty;
    public string Bone = string.Empty;
    public Vector3 Offset;
}

/// <summary>
/// Close quarters (<c>- type: Clinch</c>; ClinchSystem). Two fighters that close inside striking range lock up instead of
/// stalling chest to chest: each steps a little to its own side and turns bladed, their bumpers tighten so the arms have room,
/// and the move map offers the clinch's own moves (knees, elbows, the shoulder, grips, shoves and trips). The sockets are
/// where the other fighter's hands can take hold.
/// </summary>
public struct ClinchComponent : IComponent
{
    /// <summary>Centre-to-centre distance (m) inside which two squared-up fighters lock up, and how long they must stay
    /// inside it; the distance at which the clinch lets go.</summary>
    public float EngageDistance = 0.78f;
    public float EngageTime = 0.3f;
    public float ReleaseDistance = 1.1f;
    /// <summary>Sideways offset (m) each fighter takes to its own side, the bladed turn (degrees), and the bumper scale.</summary>
    public float LateralOffset = 0.11f;
    public float BladeDegrees = 6f;
    public float BumperScale = 0.75f;
    /// <summary>How close (m) a reaching hand must come to a socket for the grip to take.</summary>
    public float GripReach = 0.3f;
    /// <summary>Most a grip pulls with (N, at strength 1001 and a whole arm), and its stiffness (Hz).</summary>
    public float GripForce = 450f;
    public float GripFrequency = 5f;
    /// <summary>How far (m) past the arm's reach a grip stretches before it tears loose.</summary>
    public float BreakStretch = 0.22f;
    /// <summary>Seconds after a shove before the two can lock up again.</summary>
    public float ShoveCooldown = 1.2f;

    public List<ClinchSocket> Sockets = DefaultSockets();

    public ClinchComponent() { }

    public static List<ClinchSocket> DefaultSockets() => new()
    {
        new ClinchSocket { Name = "Collar", Bone = "neck", Offset = new Vector3(0f, 0.02f, 0.04f) },
        new ClinchSocket { Name = "ShoulderL", Bone = "upper_arm.L", Offset = new Vector3(0f, 0.02f, 0f) },
        new ClinchSocket { Name = "ShoulderR", Bone = "upper_arm.R", Offset = new Vector3(0f, 0.02f, 0f) },
        new ClinchSocket { Name = "UnderarmL", Bone = "upper_arm.L", Offset = new Vector3(-0.04f, -0.13f, -0.02f) },
        new ClinchSocket { Name = "UnderarmR", Bone = "upper_arm.R", Offset = new Vector3(0.04f, -0.13f, -0.02f) },
        new ClinchSocket { Name = "WristL", Bone = "hand.L", Offset = Vector3.Zero },
        new ClinchSocket { Name = "WristR", Bone = "hand.R", Offset = Vector3.Zero },
        new ClinchSocket { Name = "HipL", Bone = "thigh.L", Offset = new Vector3(0.03f, 0.02f, 0f) },
        new ClinchSocket { Name = "HipR", Bone = "thigh.R", Offset = new Vector3(-0.03f, 0.02f, 0f) },
    };

    public readonly ClinchSocket? Socket(string name)
    {
        foreach (var s in Sockets) if (s.Name == name) return s;
        return null;
    }
}
