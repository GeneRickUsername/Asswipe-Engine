using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>What an organ does for the body (BodySystem, NerveSystem and CirculationSystem read it).</summary>
public enum OrganKind : byte
{
    Other = 0,
    /// <summary>Destroyed: instant death. Damaged: concussion (consciousness drops).</summary>
    Brain,
    /// <summary>Pumps blood (CirculationSystem). Stopped: oxygen runs out, then unconsciousness and death.</summary>
    Heart,
    /// <summary>Oxygenates the blood; each lung carries half.</summary>
    Lung,
    Liver,
    Stomach
}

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
    public float MaxHealth { get; set; } = 40f;
    /// <summary>Extra pain when this organ is hurt, per point of organ damage.</summary>
    public float Pain { get; set; } = 0.5f;
    /// <summary>Bleeding (litres/s) added per point of organ damage.</summary>
    public float Bleed { get; set; } = 0.002f;
    /// <summary>How much oxygen the organ needs (0..1+; the brain is the most demanding). Negative: the default for its kind.</summary>
    public float OxygenDemand { get; set; } = -1f;
    /// <summary>How much of a pain shock (NerveComponent.Shock) cuts its efficiency. Negative: the default for its kind.</summary>
    public float ShockSensitivity { get; set; } = -1f;
    /// <summary>How much an overfilled bloodstream hurts it (1 = average). Negative: the default for its kind.</summary>
    public float PressureSensitivity { get; set; } = -1f;
}

/// <summary>Defaults of an organ's oxygen demand, shock sensitivity and pressure sensitivity, by kind.</summary>
public static class OrganDefaults
{
    public static float Demand(OrganKind kind) => kind switch
    {
        OrganKind.Brain => 1.0f, OrganKind.Heart => 0.8f, OrganKind.Lung => 0.5f, OrganKind.Liver => 0.4f, OrganKind.Stomach => 0.3f, _ => 0.2f
    };
    public static float Shock(OrganKind kind) => kind switch
    {
        OrganKind.Brain => 0.1f, OrganKind.Heart => 0.6f, OrganKind.Lung => 0.6f, OrganKind.Liver => 0.3f, OrganKind.Stomach => 0.3f, _ => 0.2f
    };
    public static float Pressure(OrganKind kind) => kind switch
    {
        OrganKind.Brain => 0.5f, OrganKind.Heart => 1.0f, OrganKind.Lung => 1.5f, OrganKind.Liver => 1.5f, OrganKind.Stomach => 1.2f, _ => 1f
    };
}

/// <summary>
/// Body plan of a character (<c>- type: Body</c>): BodySystem spawns one entity per organ, parented to its bone, with an
/// <see cref="OrganComponent"/> hitbox, and routes the character's damage into the organs the hit passes through.
/// </summary>
public struct BodyComponent : IComponent
{
    public List<OrganDefinition> Organs;

    /// <summary>Share of a penetrating hit's body damage each organ on its path takes.</summary>
    public float PenetratingShare;
    /// <summary>Share of a blunt hit's damage organs within <see cref="BluntRadius"/> of the hit point take.</summary>
    public float BluntShare;
    public float BluntRadius;

    [YamlIgnore] public List<Entity>? OrganEntities;
    [YamlIgnore] public bool Spawned;

    public BodyComponent()
    {
        Organs = new List<OrganDefinition>();
        PenetratingShare = 1.2f;
        BluntShare = 0.35f;
        BluntRadius = 0.14f;
        OrganEntities = null;
        Spawned = false;
    }
}
