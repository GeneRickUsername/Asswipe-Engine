using System.Numerics;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Blocks;

/// <summary>
/// One kind of block (<c>- type: block</c>). Everything about its shape is written as if it sat on the floor of its cell,
/// so <c>Down</c> is the side it sits against; placing it against another side turns all of it.
/// </summary>
public sealed class BlockPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    public string Name = string.Empty;

    /// <summary>Fills its cell: all six sides are sealed and there is no room for air.</summary>
    public bool Solid;

    /// <summary>The sides air can't pass.</summary>
    public List<BlockSide> Sealed = new();

    /// <summary>Opens and shuts. While open its sealed sides let air through, and its door boxes are gone.</summary>
    public bool Door;

    /// <summary>What it looks like and what stops you. Empty on a solid block: the whole cell.</summary>
    public List<BlockBox> Boxes = new();

    /// <summary>
    /// A cage that fills its cell and is covered with sheets side by side (<see cref="BlockSkin"/>). Each is this thick (m)
    /// and has this color, before and after it is welded.
    /// </summary>
    public bool Covers;
    public float CoverThickness = 0.03f;
    public Vector4 CoverColor = new(0.42f, 0.44f, 0.48f, 1f), WeldedColor = new(0.6f, 0.62f, 0.66f, 1f);

    /// <summary>
    /// m^2 that air leaks through for each edge that isn't welded (<see cref="BlockSeams"/>), or for a sheet of
    /// <see cref="Covers"/> by its four edges. Its sealed sides then shut in a room, but not tightly.
    /// </summary>
    public float Seams;

    /// <summary>What it becomes, with one edge open, once it is only this whole (0..1). Empty: it doesn't crack.</summary>
    public string CracksTo = string.Empty;
    public float CracksAt = 0.5f;
    /// <summary>What stays when it breaks, and the build materials that fly off. Empty: nothing.</summary>
    public string BreaksTo = string.Empty;
    public Dictionary<string, int> Sheds = new();

    /// <summary>Other blocks can be fixed to any side of it, as to a solid one, though it doesn't fill its cell.</summary>
    public bool Mounts;

    /// <summary>What it weighs (kg) on something that drives, and what it does there.</summary>
    public float Mass = 50f;
    public CarPart Part;

    /// <summary>kJ that warm one block by 1 degree. A wall is thin steel on a frame, not a slab.</summary>
    public float HeatCapacity = 15f;

    /// <summary>W that pass for each degree to a block of the same kind that touches it.</summary>
    public float Conducts = 0.2f;

    /// <summary>Share (0..1) of a bare block's heat that gets through its surface. Insulation is a small one.</summary>
    public float HeatShare = 1f;

    /// <summary>Difference in pressure (kPa) between its sides it holds. 0: pressure never hurts it.</summary>
    public float MostPressure;

    /// <summary>Degrees Celsius at which it holds half as much.</summary>
    public float HalfAsStrongAt = 600f;

    /// <summary>Colour of the whole-cell box a solid block gets when it lists none.</summary>
    public Vector4 Color = new(0.5f, 0.52f, 0.56f, 1f);
}
