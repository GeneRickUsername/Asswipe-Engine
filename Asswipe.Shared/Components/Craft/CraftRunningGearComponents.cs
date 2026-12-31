using Asswipe.Shared.Craft;
using Asswipe.Shared.Engine;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Craft;

/// <summary>Attaches a Sprocket-style adjustable procedural tank track assembly to an entity.</summary>
public struct TrackAssemblyComponent : IComponent
{
    public float Length;
    public float TrackWidth;
    public int RoadWheelCount;
    public float RoadWheelRadius;
    public int ReturnRollerCount;
    public TrackSuspensionKind SuspensionKind;
    public bool Collide;

    [YamlIgnore] public ProceduralTrackAssembly? Track;

    public TrackAssemblyComponent()
    {
        Length = 3.8f;
        TrackWidth = 0.46f;
        RoadWheelCount = 6;
        RoadWheelRadius = 0.28f;
        ReturnRollerCount = 3;
        SuspensionKind = TrackSuspensionKind.VVSSBogie;
        Collide = true;
        Track = null;
    }

    public ProceduralTrackAssembly Resolve()
    {
        Track ??= new ProceduralTrackAssembly
        {
            Length = Length,
            TrackWidth = TrackWidth,
            RoadWheelCount = RoadWheelCount,
            RoadWheelRadius = RoadWheelRadius,
            ReturnRollerCount = ReturnRollerCount,
            SuspensionKind = SuspensionKind
        };
        return Track;
    }
}

/// <summary>Attaches an adjustable continuous procedural wheel/suspension unit to an entity.</summary>
public struct WheelAssemblyComponent : IComponent
{
    public float Radius;
    public float Width;
    public float SuspensionTravel;
    public bool Steerable;
    public bool Driven;
    public bool Collide;

    [YamlIgnore] public ProceduralWheelAssembly? Wheel;

    public WheelAssemblyComponent()
    {
        Radius = 0.42f;
        Width = 0.28f;
        SuspensionTravel = 0.28f;
        Steerable = true;
        Driven = true;
        Collide = true;
        Wheel = null;
    }

    public ProceduralWheelAssembly Resolve()
    {
        Wheel ??= new ProceduralWheelAssembly
        {
            Radius = Radius,
            Width = Width,
            SuspensionTravel = SuspensionTravel,
            Steerable = Steerable,
            Driven = Driven
        };
        return Wheel;
    }
}

/// <summary>Attaches an adjustable procedural airfoil wing / control surface to an aircraft or spacecraft.</summary>
public struct WingAssemblyComponent : IComponent
{
    public float Span;
    public float RootChord;
    public float TipChord;
    public float ThicknessRatio;
    public float SweepDeg;
    public float DihedralDeg;
    public bool Collide;

    [YamlIgnore] public ProceduralWingAssembly? Wing;

    public WingAssemblyComponent()
    {
        Span = 3.2f;
        RootChord = 1.65f;
        TipChord = 0.85f;
        ThicknessRatio = 0.12f;
        SweepDeg = 16f;
        DihedralDeg = 3f;
        Collide = true;
        Wing = null;
    }

    public ProceduralWingAssembly Resolve()
    {
        Wing ??= new ProceduralWingAssembly
        {
            Span = Span,
            RootChord = RootChord,
            TipChord = TipChord,
            ThicknessRatio = ThicknessRatio,
            SweepDeg = SweepDeg,
            DihedralDeg = DihedralDeg
        };
        return Wing;
    }
}

/// <summary>Attaches a continuous 3D point-to-point fluid/gas/powder pipe graph to a craft or station.</summary>
public struct ContinuousPipeGraphComponent : IComponent
{
    public bool Collide;
    [YamlIgnore] public ContinuousPipeGraph? Graph;

    public ContinuousPipeGraphComponent()
    {
        Collide = false;
        Graph = null;
    }
}
