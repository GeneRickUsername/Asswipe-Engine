using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>On a body with one leg to stand on, or none. LostLegsSystem adds it and takes it away.</summary>
[NotReplicated]
public struct LostLegsComponent : IComponent
{
    /// <summary>How far (0..1) the body has gone over to hopping on its last leg, or to crawling without any.</summary>
    [YamlIgnore] public float Hop, Crawl;
    /// <summary>Its last leg's foot bone. Empty when it has none.</summary>
    [YamlIgnore] public string Foot = string.Empty;

    public LostLegsComponent() { }

    /// <summary>How far either has gone.</summary>
    public readonly float Any => MathF.Max(Hop, Crawl);
}
