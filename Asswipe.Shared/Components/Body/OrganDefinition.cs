using System.Numerics;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Body;

/// <summary>One organ of a body plan: where it sits on the skeleton and how big its hitbox is.</summary>
public sealed class OrganDefinition
{
    public string Id { get; set; } = string.Empty;
    public OrganKind Kind { get; set; }
    /// <summary>Bone the organ entity is parented to.</summary>
    public string Bone { get; set; } = string.Empty;
    /// <summary>Centre in the bone's frame (metres).</summary>
    public Vector3 Offset { get; set; }
    /// <summary>Ellipsoid hitbox half sizes in the bone's frame (metres).</summary>
    public Vector3 HalfExtents { get; set; } = new(0.05f);
    /// <summary>How the ellipsoid is turned in the bone's frame.</summary>
    public Quaternion Rotation { get; set; } = Quaternion.Identity;
    /// <summary>The loose part (an entity) that is seen in its place, such as an eye. Not set: it can't be seen from outside.</summary>
    public ProtoId<EntityPrototype> Shows { get; set; }
    /// <summary>Where the middle of that part is from the organ's centre (metres), turned as the organ is.</summary>
    public Vector3 ShowsAt { get; set; }
    /// <summary>How big it is shown. 1 is as big as when it is loose.</summary>
    public float ShowsSize { get; set; } = 1f;
    public float MaxHealth { get; set; } = 40f;
    /// <summary>Extra pain when this organ is hurt, per point of organ damage.</summary>
    public float Pain { get; set; } = 0.5f;
    /// <summary>Bleeding (litres/s) added per point of organ damage.</summary>
    public float Bleed { get; set; } = 0.002f;
    /// <summary>A lung: which kind (a <c>lung</c> prototype), so what it breathes and how well.</summary>
    public string Lung { get; set; } = LungPrototype.DefaultId;
    /// <summary>How much oxygen the organ needs (0..1+; the brain is the most demanding). Negative: the default for its kind.</summary>
    public float OxygenDemand { get; set; } = -1f;
    /// <summary>How much of a pain shock (NerveComponent.Shock) cuts its efficiency. Negative: the default for its kind.</summary>
    public float ShockSensitivity { get; set; } = -1f;
    /// <summary>How much an overfilled bloodstream hurts it (1 = average). Negative: the default for its kind.</summary>
    public float PressureSensitivity { get; set; } = -1f;
}

