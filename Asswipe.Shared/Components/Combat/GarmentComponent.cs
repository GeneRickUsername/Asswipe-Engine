using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>One anchor point along a wearer's skeleton for a procedurally generated garment strap (e.g. bandolier or harness).</summary>
public sealed class GarmentStrapAnchor
{
    public string Bone = "chest";
    public Vector3 Offset;
}

/// <summary>A procedurally generated cloth/fabric shell draped and skinned over a list of wearer bones (e.g. shirt, tunic, pants).</summary>
public sealed class GarmentShellSpec
{
    public string Name = "Shell";
    public List<string> Bones = new();
    /// <summary>Radial clearance above the body surface (m): ~0.012 shirt, ~0.024 jacket/coat.</summary>
    public float ThicknessM = 0.014f;
    public int MaterialSlot = 0;
    public Vector4 Color = new(0.32f, 0.36f, 0.28f, 1f);
}

/// <summary>Hard pieces (cartridge shells, pouches, buckles) arrayed rigidly along a procedural strap.</summary>
public sealed class GarmentStrapHardArray
{
    public int Count = 8;
    public float StartT = 0.12f;
    public float EndT = 0.48f;
    /// <summary>Optional AmmoPrototype ID to generate parametric revolved cartridges via CartridgeMeshGenerator.</summary>
    public string AmmoId = string.Empty;
    /// <summary>Fallback hard-piece box size (m) when AmmoId is empty.</summary>
    public Vector3 Size = new(0.022f, 0.022f, 0.068f);
    public Vector4 Color = new(0.76f, 0.18f, 0.14f, 1f);
    public float OutwardOffset = 0.014f;
}

/// <summary>A procedurally generated strap/band wrapping around wearer bones (e.g. bandolier strap, harness, sash).</summary>
public sealed class GarmentStrapSpec
{
    public string Name = "Strap";
    public List<GarmentStrapAnchor> Anchors = new();
    public bool ClosedLoop = true;
    public float WidthM = 0.055f;
    public float ThicknessM = 0.008f;
    public int MaterialSlot = 0;
    public Vector4 Color = new(0.24f, 0.15f, 0.09f, 1f);
    /// <summary>Optional array of rigid hard items (shells, loops, pouches) mounted along this strap.</summary>
    public GarmentStrapHardArray? MountedHard;
}

/// <summary>A standalone rigid hard piece (buckle, plate, badge, pouch) mounted on a specific bone.</summary>
public sealed class GarmentHardPieceSpec
{
    public string Name = "Plate";
    public string Bone = "chest";
    /// <summary>Optional Blender-sculpted .glb mesh path; falls back to a unit cube scaled by Size if empty.</summary>
    public string MeshPath = string.Empty;
    public Vector3 Offset;
    public Quaternion Rotation = Quaternion.Identity;
    public Vector3 Size = new(0.06f, 0.05f, 0.015f);
    public Vector4 Color = new(0.62f, 0.52f, 0.24f, 1f);
}

/// <summary>
/// Hybrid clothing &amp; armor visual/structural specification: combines procedurally generated skinned cloth
/// (<see cref="Shells"/>), tensioned body-conforming straps (<see cref="Straps"/>), and rigid hard-surface mounts
/// (<see cref="HardPieces"/> and strap-mounted arrays like bandolier shells).
/// </summary>
public struct GarmentComponent : IComponent
{
    /// <summary>Layering order (0 = undershirt/base cloth, 1 = shirt/pants, 2 = armor/vest, 3 = bandolier/harness/cloak).</summary>
    public int LayerOrder;
    public List<GarmentShellSpec> Shells;
    public List<GarmentStrapSpec> Straps;
    public List<GarmentHardPieceSpec> HardPieces;

    [YamlIgnore] public bool Built;

    public GarmentComponent()
    {
        LayerOrder = 1;
        Shells = new List<GarmentShellSpec>();
        Straps = new List<GarmentStrapSpec>();
        HardPieces = new List<GarmentHardPieceSpec>();
        Built = false;
    }
}
