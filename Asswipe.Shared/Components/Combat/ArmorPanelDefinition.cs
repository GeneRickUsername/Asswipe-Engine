using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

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

