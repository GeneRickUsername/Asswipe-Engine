using System.Numerics;
using Asswipe.Shared.Engine;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Craft;

/// <summary>
/// Exterior optical/camera pod mounted on the outside of an armored hull, turret, or spacecraft.
/// Streams a live exterior view (and optical zoom sight) to any linked <see cref="InteriorViewScreenComponent"/>
/// inside the hollow crew compartment.
/// </summary>
public struct ExteriorCameraPodComponent : IComponent
{
    /// <summary>Channel identifier linking exterior camera pods to interior viewscreens (e.g. "Driver", "Gunner", "Rear", "Dock").</summary>
    public string Channel;
    /// <summary>Vertical field of view in degrees at 1x magnification.</summary>
    public float FovDeg;
    /// <summary>Optical magnification factor (1x wide driver periscope, 3x–8x gunner sight).</summary>
    public float Magnification;
    /// <summary>Local-space forward look direction of the camera lens.</summary>
    public Vector3 ForwardLocal;
    /// <summary>Maximum rangefinder distance in metres.</summary>
    public float RangeMeters;
    /// <summary>Whether the camera pod is powered and intact.</summary>
    public bool Active;

    public ExteriorCameraPodComponent()
    {
        Channel = "Driver";
        FovDeg = 65f;
        Magnification = 1.0f;
        ForwardLocal = Vector3.UnitZ;
        RangeMeters = 1500f;
        Active = true;
    }
}

/// <summary>
/// Diegetic interior monitor/periscope screen mounted inside a hollow crew compartment.
/// Displays telemetry + live exterior feed from a linked <see cref="ExteriorCameraPodComponent"/>, and can be
/// Alt-clicked by crew inside the sealed hull to look directly through the live 3D exterior camera pod.
/// </summary>
public struct InteriorViewScreenComponent : IComponent
{
    /// <summary>Channel matching an <see cref="ExteriorCameraPodComponent"/> (cycles through available channels on Shift+Alt-click).</summary>
    public string Channel;
    /// <summary>Physical monitor screen dimensions (width, height) in metres.</summary>
    public Vector2 Size;
    /// <summary>Label shown on the screen bezel (e.g. "DRIVER OPTIC", "GUNNER 4X", "EXTERIOR CAM").</summary>
    public string Label;
    /// <summary>Whether to overlay a ballistic/navigation reticle when viewing through the linked camera pod.</summary>
    public bool ShowReticle;
    /// <summary>Whether the screen is powered on.</summary>
    public bool PowerOn;

    [YamlIgnore] public Entity LinkedCamera;
    [YamlIgnore] public float LastRangeMeters;

    public InteriorViewScreenComponent()
    {
        Channel = "Driver";
        Size = new Vector2(0.42f, 0.28f);
        Label = "EXTERIOR VIEW";
        ShowReticle = true;
        PowerOn = true;
        LinkedCamera = Entity.Null;
        LastRangeMeters = 0f;
    }
}

/// <summary>
/// Tracks a hollow <see cref="HullCageComponent"/>'s real enclosed interior compartment volume, airtight seal status
/// (accounting for open sectors and Alt-dragged hatches), internal cabin atmosphere, and water buoyancy displacement.
/// </summary>
public struct CompartmentVolumeComponent : IComponent
{
    /// <summary>Computed interior hollow volume in cubic metres.</summary>
    public float EnclosedVolumeM3;
    /// <summary>True when all Open/Hatch sectors are sealed (all hatches closed &lt; 8% open and no Open faces).</summary>
    public bool IsAirtight;
    /// <summary>Number of open/unsealed apertures currently venting this compartment.</summary>
    public int OpenApertureCount;
    /// <summary>Internal cabin pressure in kilopascals (101.3 kPa nominal; drops toward ambient when unsealed).</summary>
    public float PressureKpa;
    /// <summary>Oxygen fraction inside the sealed crew compartment (0..1).</summary>
    public float OxygenFraction;
    /// <summary>Effective buoyant displacement volume in cubic metres (used by boats/amphibious hulls).</summary>
    public float BuoyancyVolumeM3;

    [YamlIgnore] public int LastHullRevision;

    public CompartmentVolumeComponent()
    {
        EnclosedVolumeM3 = 0f;
        IsAirtight = false;
        OpenApertureCount = 0;
        PressureKpa = 101.3f;
        OxygenFraction = 0.21f;
        BuoyancyVolumeM3 = 0f;
        LastHullRevision = -1;
    }
}

/// <summary>Links a spawned <see cref="Asswipe.Shared.Components.Cars.HatchComponent"/> to a specific <see cref="Asswipe.Shared.Craft.HullSectorKind.Hatch"/> face on a parent hull.</summary>
public struct CraftHatchLinkComponent : IComponent
{
    public Entity HullEntity;
    public int FaceIndex;
    public float ApertureWidth;
    public float ApertureLength;
}
