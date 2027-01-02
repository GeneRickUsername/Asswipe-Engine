namespace Asswipe.Shared.YAML;

/// <summary>
/// On a component: an entity prototype that has a parent needs to say only what differs from the parent's component. Mappings are laid over each
/// other key by key at every depth, and lists and plain values take the place of the parent's. Without this a child's component replaces the whole one.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class)]
public sealed class MergesWithParentAttribute : Attribute;
