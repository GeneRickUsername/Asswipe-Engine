using System.Numerics;
using Asswipe.Shared.Combat;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>
/// One wound bleeding out of the body (<see cref="CirculationComponent.Bleeds"/>). Where it is lives with WoundBleedSystem,
/// which drips <see cref="LostLastStep"/> from it.
/// </summary>
public sealed class Bleed
{
    public int Id;
    public WoundKind Kind;
    /// <summary>Litres/s now.</summary>
    public float Rate;
    /// <summary>Litres it lost in the last circulation step.</summary>
    public float LostLastStep;
    /// <summary>Hit details for whoever shows the wound: the bone, the point (world) and the blow's direction.</summary>
    public string Bone = string.Empty;
    public Silk.NET.Maths.Vector3D<double> Point;
    public Vector3 Direction;
    /// <summary>Which way the cut runs along the skin (slashing; world, unit), zero when unknown.</summary>
    public Vector3 CutAxis;
    public float CutLength;
    /// <summary>An artery is open: it spurts with the heartbeat (WoundBleedSystem shows it as a jet).</summary>
    public bool Arterial;
    /// <summary>How hard a hand presses on it now (0..1): less flow, faster clotting, a weaker jet.</summary>
    public float Press;
    /// <summary>Where it is in its bone's frame, and which way it faces out (set by WoundBleedSystem once it has opened it).</summary>
    public Vector3 Local;
    public Vector3 LocalOut;
    public bool HasLocal;
}

