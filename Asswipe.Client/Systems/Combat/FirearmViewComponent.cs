using System.Numerics;
using Silk.NET.Maths;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>Client-only presentation state of a drawn firearm (spring states, the part entities, IK bookkeeping).</summary>
public struct FirearmViewComponent : IComponent
{
    public Entity Frame;
    public Entity Slide;
    public Entity Magazine;
    public SecondOrderDynamics GripFollow;
    public bool FollowInitialized;
    /// <summary>Where the character was when the grip last followed: the spring counts from there.</summary>
    public Vector3D<double> FollowFrom;
    /// <summary>Recoil spring: positional kick (weapon space: x right, y up, z forward) and muzzle rise (radians).</summary>
    public Vector3 KickOffset;
    public Vector3 KickVelocity;
    public float Rise;
    public float RiseVelocity;
    public int SeenShots;
    public bool ShotsSeeded;
    public bool HandsOverridden;
    /// <summary>World pose of the grip this frame (tests, muzzle effects).</summary>
    public Vector3D<double> GripPosition;
    public Quaternion GripRotation;
    /// <summary>The same without the pull of a hand on one of the gun's parts.</summary>
    public Vector3D<double> StillPosition;
    public Quaternion StillRotation;
    public Vector3D<double> SupportHand;
    /// <summary>How far up to the eyes the gun is (0 to 1).</summary>
    public float Close;
    /// <summary>How far the off hand has got from the body to the gun (0 to 1), and where on the gun it was last, from the grip in the gun's frame.</summary>
    public float Reached;
    public Vector3 SupportAt;
    public Quaternion SupportTurn;
    /// <summary>The gun swings onto what is aimed at: the line of sight as it follows, and where the rear sight is and points this frame.</summary>
    public SecondOrderDynamics Swing;
    public bool SwingInitialized;
    public Vector3D<double> SightPosition;
    public Vector3 SightDirection;
    public float SlideBack;
    /// <summary>World pose of the Muzzle socket (Weapon Editor definitions), else the slide's front.</summary>
    public Vector3D<double> MuzzlePosition;
    public Quaternion MuzzleRotation;
    /// <summary>The weapon was placed from the character's <see cref="AimSocketsComponent"/> this frame.</summary>
    public bool SocketAimed;
    /// <summary>World shoulder and eye sockets and the aim point the weapon converged on (tests, debug).</summary>
    public Vector3D<double> AimShoulder, AimEye, AimPoint;
    /// <summary>Parts built from a <see cref="WeaponDefinitionPrototype"/> (replace Frame/Slide/Magazine when present).</summary>
    public List<Entity>? DefinedParts;
    public string? DefinitionId;
}

