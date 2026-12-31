using System.Numerics;

namespace Asswipe.Client.Systems.Editor;

public enum EntitySocketKind
{
    /// <summary>Where a machine's wiring panel goes (<c>PanelSockets</c>). Stands still in the entity's space.</summary>
    Panel,
    /// <summary>Where armor is worn (<c>ArmorSockets</c>). Moves with a bone.</summary>
    Armor
}

/// <summary>A socket of the entity in the Collider Editor.</summary>
public sealed class EditedSocket
{
    public EntitySocketKind Kind;
    public string Name = string.Empty;
    /// <summary>The bone it moves with; none on a panel's.</summary>
    public string Bone = string.Empty;
    /// <summary>From the bone, or from the entity's origin (m).</summary>
    public Vector3 Position;
    public Quaternion Rotation = Quaternion.Identity;
    /// <summary>Size of the body there, which worn pieces are scaled by.</summary>
    public Vector3 Scale = Vector3.One;
    /// <summary>It is an empty in the model (made in Blender), and nothing is written about it.</summary>
    public bool FromModel;

    public EditedSocket Clone() => (EditedSocket)MemberwiseClone();
}
