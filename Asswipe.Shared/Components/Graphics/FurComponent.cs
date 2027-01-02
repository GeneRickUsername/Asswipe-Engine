using System.Numerics;
using Asswipe.Shared.Prototypes.Body;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Graphics;

/// <summary>
/// Enables procedural Vulkan shell-textured fur rendering on any static or skinned entity (<c>- type: Fur</c>).
/// Automatically attached to creatures whose <see cref="CreaturePrototype"/> defines fur or fur brush strokes.
/// </summary>
public struct FurComponent : IComponent
{
    public float Length;
    public float Density;
    public float Clumpiness;
    public float Droop;
    public float Thickness;
    public int MaxShells;
    public Vector3 TipColor;
    public float TipMix;

    /// <summary>Optional masked fur sub-mesh ID (only furry triangles, with per-vertex length scale in Color.A). 0 = use entity's main RenderMesh.</summary>
    [YamlIgnore] public uint FurMeshId;

    public FurComponent()
    {
        Length = 0.028f;
        Density = 125f;
        Clumpiness = 0.68f;
        Droop = 0.48f;
        Thickness = 0.82f;
        MaxShells = 14;
        TipColor = new Vector3(0.88f, 0.82f, 0.72f);
        TipMix = 0.35f;
        FurMeshId = 0;
    }

    public static FurComponent From(CreatureFur fur, uint furMeshId = 0) => new()
    {
        Length = Math.Clamp(fur.Length, 0f, 0.075f),
        Density = Math.Clamp(fur.Density, 30f, 320f),
        Clumpiness = Math.Clamp(fur.Clumpiness, 0f, 1f),
        Droop = Math.Clamp(fur.Droop, 0f, 1.2f),
        Thickness = Math.Clamp(fur.Thickness, 0.25f, 1.0f),
        MaxShells = Math.Clamp(fur.Shells, 4, 24),
        TipColor = fur.TipColor,
        TipMix = Math.Clamp(fur.TipMix, 0f, 1f),
        FurMeshId = furMeshId
    };
}
