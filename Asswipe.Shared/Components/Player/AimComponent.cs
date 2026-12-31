using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Player;

/// <summary>
/// Where a character looks and aims (<c>- type: Aim</c>), independent of where its body faces. <see cref="Yaw"/>/<see cref="Pitch"/>
/// come from the owner's mouse (sent to the server in PlayerInputMessage) or from AI; CharacterRigSystem traces the aim
/// each tick and fills the world-space results that weapons use.
/// </summary>
public struct AimComponent : IComponent
{
    /// <summary>World yaw about up (radians; 0 = +Z, + turns toward +X).</summary>
    public float Yaw;
    /// <summary>Pitch (radians, + = up).</summary>
    public float Pitch;
    /// <summary>Aiming down sights (tighter camera, slower look, steadier weapon).</summary>
    public bool Aiming;

    [YamlIgnore] public bool Initialized;
    /// <summary>0..1 hip-to-ADS blend.</summary>
    [YamlIgnore] public float Zoom;
    /// <summary>Whether the weapon has reached its sighted pose.</summary>
    [YamlIgnore] public bool OnSights;
    /// <summary>Camera-forward direction (world).</summary>
    [YamlIgnore] public Vector3 LookDirection;
    /// <summary>Shoulder fallback for actors without a posed firearm.</summary>
    [YamlIgnore] public Silk.NET.Maths.Vector3D<double> Origin;
    /// <summary>Unit direction from <see cref="Origin"/> to <see cref="Target"/>.</summary>
    [YamlIgnore] public Vector3 Direction;
    /// <summary>What the crosshair is on (world), or the end of the aim range.</summary>
    [YamlIgnore] public Silk.NET.Maths.Vector3D<double> Target;
    [YamlIgnore] public bool HasTarget;
    /// <summary>Last presented barrel ray, valid only for this held item.</summary>
    [YamlIgnore] public Entity GunItem;
    [YamlIgnore] public Silk.NET.Maths.Vector3D<double> GunOrigin;
    [YamlIgnore] public Vector3 GunDirection;
    /// <summary>First intersection of the barrel ray, for the reticle.</summary>
    [YamlIgnore] public Silk.NET.Maths.Vector3D<double> GunTarget;
    [YamlIgnore] public bool HasGunTarget;
    [YamlIgnore] public float TargetDistance;

    public AimComponent()
    {
        Yaw = 0f; Pitch = 0f; Aiming = false; Initialized = false; Zoom = 0f;
        LookDirection = Vector3.UnitZ; Origin = default; Direction = Vector3.UnitZ; Target = default; HasTarget = false; TargetDistance = 0f;
    }
}

