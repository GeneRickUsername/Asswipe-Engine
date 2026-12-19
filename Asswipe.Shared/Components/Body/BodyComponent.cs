using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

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

