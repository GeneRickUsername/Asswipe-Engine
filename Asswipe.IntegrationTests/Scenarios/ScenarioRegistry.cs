using System.Collections;
using System.Reflection;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Finds the scenarios of this assembly: every class marked with <see cref="ScenarioAttribute"/>.</summary>
public static class ScenarioRegistry
{
    public readonly record struct Entry(Type Type, string Name, bool Small, bool Renders)
    {
        public IEnumerator Run() => RunMethod(Type).CreateDelegate<Func<IEnumerator>>()();
    }

    public static IEnumerable<Entry> All() =>
        from type in typeof(ScenarioRegistry).Assembly.GetTypes()
        let scenario = type.GetCustomAttribute<ScenarioAttribute>()
        where scenario != null
        orderby scenario.Name
        select new Entry(type, scenario.Name, scenario.Small, scenario.Renders);

    /// <summary>The <c>public static IEnumerator Run()</c> of a type, or null when it has none.</summary>
    public static MethodInfo RunMethod(Type type)
    {
        var run = type.GetMethod("Run", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes);
        return run?.ReturnType == typeof(IEnumerator) ? run : null;
    }
}
