using System.Numerics;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>A part on a creature: where it is put on, and how its skin goes over into the body's.</summary>
public sealed class CreatureJoint
{
    public ProtoId<CreaturePartPrototype> Part { get; set; }
    /// <summary>The bone it hangs from. The place and turn are in that bone's frame.</summary>
    public string Bone { get; set; } = string.Empty;
    public Vector3 Offset { get; set; }
    public Quaternion Rotation { get; set; } = Quaternion.Identity;
    public float Scale { get; set; } = 1f;
    /// <summary>How wide (m) the skins blend. The crease comes out by a quarter of it.</summary>
    public float Blend { get; set; } = 0.08f;
    /// <summary>
    /// The part was cut to go here: its model has the place, the edge and the bones that the body's model has, and the edges are
    /// sewn together as they are. Bones that both have are the body's. It can't be moved, turned or sized, and nothing is blended.
    /// </summary>
    public bool Fits { get; set; }
    /// <summary>The other side gets one too, with .L and .R swapped in the bones' names.</summary>
    public bool Mirror { get; set; }
    /// <summary>The part's clay as it was shaped here, with the same bones. Empty: as the part has it.</summary>
    public List<ClayBall> Shape { get; set; } = new();
    /// <summary>Its colors. Null: as the body.</summary>
    public CreaturePaint? Paint { get; set; }
    /// <summary>Optional fur override for this part (e.g. length: 0 for bald paws/snout, or longer for a fluffy tail/mane). Null: as the body.</summary>
    public CreatureFur? Fur { get; set; }
}
