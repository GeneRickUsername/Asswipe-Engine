using System.Numerics;
using Asswipe.Shared.Blocks;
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

    /// <summary>Colour of the whole-cell box a solid block gets when it lists none.</summary>
    public Vector4 Color = new(0.5f, 0.52f, 0.56f, 1f);
}
