using System.Numerics;
using Silk.NET.Maths;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Maps;

/// <summary>
/// Interactive hinged wooden door mounted inside a settlement building's cutout doorway.
/// Swings open smoothly when pressed (<c>E</c>) or physically pushed through by a moving character/ragdoll.
/// </summary>
public struct SettlementDoorComponent : IComponent
{
    public Vector3D<double> HingePosition;
    public Quaternion BaseRotation;
    public float Width;
    public float Height;
    public float Thickness;
    public float OpenAngle;
    public float TargetAngle;
    public float AngularVelocity;
    public bool IsOpen;
    /// <summary>Bepu static collider handle value while closed/blocking (-1 when open/unregistered).</summary>
    [YamlIgnore] public int StaticHandleValue;

    public SettlementDoorComponent()
    {
        BaseRotation = Quaternion.Identity;
        Width = 1.25f;
        Height = 2.30f;
        Thickness = 0.09f;
        StaticHandleValue = -1;
    }
}

/// <summary>
/// Real refractive glass pane (<see cref="Asswipe.Shared.Components.Graphics.SurfaceMaterial.Glass"/>) mounted in a
/// settlement window cutout. Shatters into tumbling glass shards when a body, ragdoll, weapon, or projectile slams into it.
/// </summary>
public struct BreakableWindowComponent : IComponent
{
    public Vector3D<double> Center;
    public Quaternion Rotation;
    public float Width;
    public float Height;
    public float Thickness;
    public float Health;
    public bool Broken;
    /// <summary>Bepu static collider handle value while intact (-1 after shattering).</summary>
    [YamlIgnore] public int StaticHandleValue;

    public BreakableWindowComponent()
    {
        Rotation = Quaternion.Identity;
        Width = 1.20f;
        Height = 1.50f;
        Thickness = 0.05f;
        Health = 16f;
        StaticHandleValue = -1;
    }
}

/// <summary>Lightweight ballistic refractive glass shard spawned when a <see cref="BreakableWindowComponent"/> shatters.</summary>
public struct GlassShardComponent : IComponent
{
    public Vector3 Velocity;
    public Vector3 SpinAxis;
    public float SpinSpeed;
    public Vector3 GravityUp;
    public float Age;
    public float Lifetime;

    public GlassShardComponent()
    {
        SpinAxis = Vector3.UnitY;
        GravityUp = Vector3.UnitY;
        Lifetime = 4.5f;
    }
}
