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
    /// <summary>The eye that looks down the sights, from the body's place (world axes), and whether a gun is held up to it.</summary>
    [YamlIgnore] public Vector3 SightEye;
    [YamlIgnore] public bool OnSights;
    /// <summary>Camera-forward direction (world).</summary>
    [YamlIgnore] public Vector3 LookDirection;
    /// <summary>Weapon shoulder (world, float): shots start here.</summary>
    [YamlIgnore] public Silk.NET.Maths.Vector3D<double> Origin;
    /// <summary>Unit direction from <see cref="Origin"/> to <see cref="Target"/>.</summary>
    [YamlIgnore] public Vector3 Direction;
    /// <summary>What the crosshair is on (world), or the end of the aim range.</summary>
    [YamlIgnore] public Silk.NET.Maths.Vector3D<double> Target;
    [YamlIgnore] public bool HasTarget;
    /// <summary>What the sights of the gun in hand point at, if one does. It follows <see cref="Target"/> as the gun swings.</summary>
    [YamlIgnore] public Silk.NET.Maths.Vector3D<double> GunTarget;
    [YamlIgnore] public bool HasGunTarget;
    [YamlIgnore] public float TargetDistance;

    public AimComponent()
    {
        Yaw = 0f; Pitch = 0f; Aiming = false; Initialized = false; Zoom = 0f;
        LookDirection = Vector3.UnitZ; Origin = default; Direction = Vector3.UnitZ; Target = default; HasTarget = false; TargetDistance = 0f;
    }
}

