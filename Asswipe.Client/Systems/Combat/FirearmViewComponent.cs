using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Maps;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Extensions;
using Silk.NET.Maths;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;

namespace Asswipe.Client.Systems.Combat;

/// <summary>Client-only presentation state of a drawn firearm (spring states, the part entities, IK bookkeeping).</summary>
public struct FirearmViewComponent : IComponent
{
    public Entity Frame;
    public Entity Slide;
    public Entity Magazine;
    public SecondOrderDynamics GripFollow;
    public bool FollowInitialized;
    /// <summary>Recoil spring: positional kick (weapon space: x right, y up, z forward) and muzzle rise (radians).</summary>
    public Vector3 KickOffset;
    public Vector3 KickVelocity;
    public float Rise;
    public float RiseVelocity;
    public int SeenShots;
    public bool ShotsSeeded;
    public bool HandsOverridden;
    /// <summary>World pose of the grip this frame (tests, muzzle effects).</summary>
    public Vector3 GripPosition;
    public Quaternion GripRotation;
    public Vector3 SupportHand;
    public float SlideBack;
    /// <summary>World pose of the Muzzle socket (Weapon Editor definitions), else the slide's front.</summary>
    public Vector3 MuzzlePosition;
    public Quaternion MuzzleRotation;
    /// <summary>The weapon was placed from the character's <see cref="AimSocketsComponent"/> this frame.</summary>
    public bool SocketAimed;
    /// <summary>World shoulder and eye sockets and the aim point the weapon converged on (tests, debug).</summary>
    public Vector3 AimShoulder, AimEye, AimPoint;
    /// <summary>Parts built from a <see cref="WeaponDefinitionPrototype"/> (replace Frame/Slide/Magazine when present).</summary>
    public List<Entity>? DefinedParts;
    public string? DefinitionId;
}

