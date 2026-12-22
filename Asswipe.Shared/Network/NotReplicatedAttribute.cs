namespace Asswipe.Shared.Network;

/// <summary>A component each side keeps for itself: never sent with its entity.</summary>
[AttributeUsage(AttributeTargets.Struct)]
public sealed class NotReplicatedAttribute : Attribute { }
