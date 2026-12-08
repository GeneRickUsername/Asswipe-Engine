using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// A wearable piece of armor that is an object of its own (<c>- type: ArmorPiece</c> on an entity prototype): a chitin
/// cuirass, a steel breastplate, a helmet, a pauldron. Unlike an <see cref="ArmorProfilePrototype"/> plate (a coverage
/// cone painted on a bone collider) a piece has real geometry: <see cref="Panels"/> are flat plates with a size, a
/// position and a facing in the piece's frame, each a stack of material layers. A hit is traced through the panels it
/// actually crosses, so every panel's own slope sets the obliquity (effective thickness, ricochet) as in a vehicle armor
/// model, and spaced panels are defeated one after another.
///
/// <para>The piece rides on its wearer's <see cref="Bone"/> at <see cref="Offset"/> / <see cref="Rotation"/> (the bone's
/// own frame, so it follows the bone), or on the body's armor socket a kit puts it in (the socket's fit and scale; pieces
/// are authored in their socket's frame at the reference size, see ArmorSocketsComponent). Equip and positioning:
/// ArmorPieceSystem; authoring: Armor Editor > Pieces.</para>
/// </summary>
public struct ArmorPieceComponent : IComponent
{
    /// <summary>Display name (defaults to the prototype id).</summary>
    public string Name;
    /// <summary>Inventory socket the piece goes in by default (e.g. "Chest", "Head", "Shoulder.L").</summary>
    public string Socket;
    /// <summary>Bone it rides on when no socket places it.</summary>
    public string Bone;
    /// <summary>Piece origin relative to <see cref="Bone"/>, in the bone's frame (m).</summary>
    public Vector3 Offset;
    /// <summary>Piece orientation relative to <see cref="Bone"/>.</summary>
    public Quaternion Rotation;
    public List<ArmorPanelDefinition> Panels;

    // --- runtime ---
    /// <summary>Character wearing it (Null when lying around or in a container).</summary>
    [YamlIgnore] public Entity Wearer;
    /// <summary>Bone and fit used while worn (from the socket, else <see cref="Bone"/>/<see cref="Offset"/>/<see cref="Rotation"/>).</summary>
    [YamlIgnore] public string WornBone;
    [YamlIgnore] public Vector3 WornOffset;
    [YamlIgnore] public Quaternion WornRotation;
    /// <summary>
    /// Scale of the socket it is worn at (1 = the reference fit the piece is authored at): applied to the piece's transform,
    /// so its model, panel positions and sizes and container slots all grow or shrink with the body.
    /// </summary>
    [YamlIgnore] public Vector3 WornScale;
    /// <summary>Per-panel integrity (1 = new, 0 = destroyed), indexed like <see cref="Panels"/>.</summary>
    [YamlIgnore] public float[]? Integrity;
    /// <summary>
    /// Don't draw the panels as solid boxes (the Armor Editor draws them as wireframes instead). A piece with its own
    /// model (LoadMesh / RenderMesh) never draws the boxes: the model is the look, the panels stay the hit geometry.
    /// </summary>
    [YamlIgnore] public bool HidePanelBoxes;

    public ArmorPieceComponent()
    {
        Name = string.Empty;
        Socket = string.Empty;
        Bone = string.Empty;
        Offset = Vector3.Zero;
        Rotation = Quaternion.Identity;
        Panels = new List<ArmorPanelDefinition>();
        Wearer = Entity.Null;
        WornBone = string.Empty;
        WornOffset = Vector3.Zero;
        WornRotation = Quaternion.Identity;
        WornScale = Vector3.One;
        Integrity = null;
        HidePanelBoxes = false;
    }
}

/// <summary>
/// One flat panel of an <see cref="ArmorPieceComponent"/>: a <see cref="Size"/> (width along its X, height along its Y)
/// plate centred on <see cref="Position"/>, its outer face along its +Z (<see cref="Rotation"/>, in the piece's frame), as
/// thick as its layers. Layers, order and the extra slope come from <see cref="ArmorPlateDefinition"/>; the coverage cone
/// and bone fields of a profile plate are not used.
/// </summary>
public sealed class ArmorPanelDefinition : ArmorPlateDefinition
{
    public Vector3 Position;
    public Quaternion Rotation = Quaternion.Identity;
    public Vector2 Size = new(0.2f, 0.2f);
    public Vector4 Color = new(0.55f, 0.56f, 0.6f, 1f);

    /// <summary>Panel thickness (m) from its layers, at least 1 mm.</summary>
    public float ThicknessM => MathF.Max(1f, TotalThicknessMm) / 1000f;

    public Quaternion SafeRotation => Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(Rotation) : Quaternion.Identity;

    /// <summary>Panel area (m^2).</summary>
    public float AreaM2 => MathF.Abs(Size.X * Size.Y);
}

/// <summary>The armor pieces a character is wearing (runtime; filled by ArmorPieceSystem.Equip and inventories).</summary>
public struct WornArmorComponent : IComponent
{
    [YamlIgnore] public List<Entity> Pieces;
    public WornArmorComponent() { Pieces = new List<Entity>(); }
}
