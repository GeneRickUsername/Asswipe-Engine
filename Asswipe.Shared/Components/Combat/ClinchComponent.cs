using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Grappling (<c>- type: Clinch</c>; ClinchSystem). A free hand takes hold of a socket on the opponent's body, and only the
/// limbs that socket names are held; everything else can still fight.
/// </summary>
public struct ClinchComponent : IComponent
{
    /// <summary>Sideways offset (m) each fighter in a clinch takes to its own side, the bladed turn (degrees), and the bumper scale.</summary>
    public float LateralOffset = 0.11f;
    public float BladeDegrees = 6f;
    public float BumperScale = 0.75f;
    /// <summary>Seconds a hand takes to a socket, and how long it keeps trying before the grab has missed.</summary>
    public float GrabTime = 0.25f, GrabTimeout = 0.6f;
    /// <summary>How much further (m) than another socket the opponent's weapon wrist may be and still be the one grabbed.</summary>
    public float WeaponWristBias = 0.3f;
    /// <summary>How close (m) a reaching hand must come to a socket for the grip to take.</summary>
    public float GripReach = 0.3f;
    /// <summary>Most a grip pulls with (N, at strength 1001 and a whole arm), and its stiffness (Hz).</summary>
    public float GripForce = 450f;
    public float GripFrequency = 5f;
    /// <summary>How far (m) past the arm's reach a grip stretches before it tears loose.</summary>
    public float BreakStretch = 0.22f;
    /// <summary>Seconds after a shove, and between tries to break free.</summary>
    public float ShoveCooldown = 1.2f, StruggleTime = 0.4f;

    public List<ClinchSocket> Sockets = DefaultSockets();

    public ClinchComponent() { }

    public static List<ClinchSocket> DefaultSockets() => new()
    {
        new ClinchSocket { Name = "Collar", Bone = "neck", Offset = new Vector3(0f, 0.02f, 0.04f) },
        new ClinchSocket { Name = "ShoulderL", Bone = "upper_arm.L", Offset = new Vector3(0f, 0.02f, 0f), Holds = { AttackLimb.HandL, AttackLimb.ElbowL } },
        new ClinchSocket { Name = "ShoulderR", Bone = "upper_arm.R", Offset = new Vector3(0f, 0.02f, 0f), Holds = { AttackLimb.HandR, AttackLimb.ElbowR } },
        new ClinchSocket { Name = "UnderarmL", Bone = "upper_arm.L", Offset = new Vector3(-0.04f, -0.13f, -0.02f), Holds = { AttackLimb.HandL, AttackLimb.ElbowL } },
        new ClinchSocket { Name = "UnderarmR", Bone = "upper_arm.R", Offset = new Vector3(0.04f, -0.13f, -0.02f), Holds = { AttackLimb.HandR, AttackLimb.ElbowR } },
        new ClinchSocket { Name = "WristL", Bone = "hand.L", Offset = Vector3.Zero, Holds = { AttackLimb.HandL, AttackLimb.ElbowL } },
        new ClinchSocket { Name = "WristR", Bone = "hand.R", Offset = Vector3.Zero, Holds = { AttackLimb.HandR, AttackLimb.ElbowR } },
        new ClinchSocket { Name = "HipL", Bone = "thigh.L", Offset = new Vector3(0.03f, 0.02f, 0f), Holds = { AttackLimb.KneeL, AttackLimb.FootL } },
        new ClinchSocket { Name = "HipR", Bone = "thigh.R", Offset = new Vector3(-0.03f, 0.02f, 0f), Holds = { AttackLimb.KneeR, AttackLimb.FootR } },
    };

    public readonly ClinchSocket? Socket(string name)
    {
        foreach (var s in Sockets) if (s.Name == name) return s;
        return null;
    }
}
