using System.Reflection;
using Arch.Core;

namespace Asswipe.Shared.Engine;

public static class FlecsEntityInspector
{
    public static void InspectEntity(this Entity entity, string label, IComponentRegistry registry)
    {
        Console.WriteLine($"\n================ INSPECTING: {label} (ID: {entity}) ================");

        foreach (var pair in registry.ComponentTypes)
        {
            string compName = pair.Key;
            Type compType = pair.Value;

            // Resolve Has<T>()
            MethodInfo? hasMethod = typeof(Entity).GetMethods()
                .FirstOrDefault(m => m.Name == "Has" && m.IsGenericMethod && m.GetParameters().Length == 0)
                ?.MakeGenericMethod(compType);

            // Resolve Get<T>()
            MethodInfo? getMethod = typeof(Entity).GetMethods()
                .FirstOrDefault(m => m.Name == "Get" && m.IsGenericMethod && m.GetParameters().Length == 0)
                ?.MakeGenericMethod(compType);

            if (hasMethod == null || getMethod == null) continue;

            bool hasComp = (bool)hasMethod.Invoke(entity, null)!;
            if (!hasComp) continue;

            object? compObj = getMethod.Invoke(entity, null);
            Console.WriteLine($" -> Component [{compName}] ({compType.Name}):");

            if (compObj == null)
            {
                Console.WriteLine("    (Null or empty instance)");
                continue;
            }

            foreach (var field in compType.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                object? val = field.GetValue(compObj);
                Console.WriteLine($"       - {field.Name}: {val}");
            }
        }
        Console.WriteLine("=====================================================================\n");
    }
}
