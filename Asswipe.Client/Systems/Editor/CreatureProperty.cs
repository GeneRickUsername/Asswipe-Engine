namespace Asswipe.Client.Systems.Editor;

/// <summary>A number that a creature editor's panel shows and changes.</summary>
public sealed record CreatureProperty(string Name, float Step, Func<float> Get, Action<float> Set);
