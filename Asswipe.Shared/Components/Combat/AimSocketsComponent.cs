using System.Numerics;

namespace Asswipe.Shared.Components.Combat;

/// <summary>Character sight distance and fallback aim sockets. The bow uses the shoulder for arm reach.</summary>
public struct AimSocketsComponent : IComponent
{
    public CharacterSocket Shoulder;
    public CharacterSocket Eye;
    /// <summary>How far in front of the eye the sight sits when aiming down sights (m).</summary>
    public float SightDistance;
    /// <summary>Fraction of arm reach used when drawing a bow.</summary>
    public float ReachUse;
    /// <summary>The weapon converges on the aim point, but never on one nearer than this (m), so close targets don't twist it sideways.</summary>
    public float MinConvergence;
    /// <summary>Drawing a bow: where the string's hand comes to, from the eye socket in the aim frame (+X right, +Y up, +Z along the aim).</summary>
    public Vector3 Anchor;
    /// <summary>Seconds a bow takes to come up when it is aimed, and to go down again.</summary>
    public float BowRaise;

    public AimSocketsComponent()
    {
        Shoulder = new CharacterSocket { Bone = "upper_arm.R" };
        Eye = new CharacterSocket { Bone = "head", Offset = new Vector3(0f, 0.07f, 0.09f) };
        SightDistance = 0.30f;
        ReachUse = 0.94f;
        MinConvergence = 2.5f;
        Anchor = new Vector3(0.03f, -0.09f, -0.04f);
        BowRaise = 0.2f;
    }
}


