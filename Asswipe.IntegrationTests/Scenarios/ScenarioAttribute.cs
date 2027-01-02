namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Makes a class a scenario that <c>-scenario name</c> plays through its <c>public static IEnumerator Run()</c>.
/// There is no list to add it to: <see cref="ScenarioRegistry"/> finds it.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ScenarioAttribute(string name) : Attribute
{
    public string Name { get; } = name;

    /// <summary>Plays in a tiny window, for a scenario that looks at no pixel (see <see cref="ScenarioApp"/>).</summary>
    public bool Small { get; init; }

    /// <summary>When true, renders every frame through Vulkan (for scenarios that inspect pixels, GPU passes, or Render-phase systems). Otherwise skips rendering after initial warmup.</summary>
    public bool Renders { get; init; }
}
