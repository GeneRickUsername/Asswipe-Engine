using System.Numerics;
using Asswipe.Shared.Components.Graphics;

namespace Asswipe.Shared.Clothing;

/// <summary>A model that keeps its shape, on a bone of the wearer: a helmet, a plate, a buckle. It comes from an entity or straight from a model file.</summary>
public sealed class HardPart
{
    /// <summary>Takes away a part that the parent has.</summary>
    public bool Off;
    /// <summary>The entity that it is: its model, its materials, and its armor panels if it has any.</summary>
    public string Entity = string.Empty;
    /// <summary>A model file, for one that has no entity.</summary>
    public string Mesh = string.Empty;

    public string Bone = "chest";
    /// <summary>From the bone, in the bone's directions (m).</summary>
    public Vector3 Offset;
    public Quaternion Rotation = Quaternion.Identity;
    public Vector3 Scale = Vector3.One;
    /// <summary>There is another one on the other side of the body.</summary>
    public bool Mirror;

    /// <summary>Paints over the materials of the entity. A model file always looks like this.</summary>
    public bool Painted;
    public SurfaceMaterial Surface = SurfaceMaterial.Metal;
    public Vector3 Color = new(0.55f, 0.56f, 0.58f);
    public Vector3 Accent = new(0.42f, 0.43f, 0.45f);

    /// <summary>The layer material that a hit has to go through where it crosses the model. Empty: it protects from nothing.</summary>
    public string Material = "MildSteel";
    [Dial("Protection (mm)", 0f, 40f, Plain = true)] public float ThicknessMm = 1.5f;
}
