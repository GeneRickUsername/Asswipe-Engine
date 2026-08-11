using System.Reflection;

namespace Asswipe.Engine;

public class SystemRegistry
{
    public void AutoRegisterAllSystems(World world, object[]? constructorArgs = null, Assembly? targetAssembly = null)
    {
        Assembly assembly = targetAssembly ?? Assembly.GetExecutingAssembly();

        var systemTypes = assembly.GetTypes()
            .Where(t => typeof(IEntitySystem).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract);

        foreach (Type type in systemTypes)
        {
            try
            {
                IEntitySystem? systemInstance = null;

                // 1. Try matching passed constructor arguments
                if (constructorArgs != null && constructorArgs.Length > 0)
                {
                    var matchingCtor = type.GetConstructors()
                        .FirstOrDefault(c => c.GetParameters().Length == constructorArgs.Length);

                    if (matchingCtor != null)
                    {
                        systemInstance = (IEntitySystem)matchingCtor.Invoke(constructorArgs);
                    }
                }

                // 2. Fallback to parameterless constructor
                if (systemInstance == null)
                {
                    systemInstance = (IEntitySystem)Activator.CreateInstance(type)!;
                }

                systemInstance.RegisterSystem(world);
                Console.WriteLine($"[SystemRegistry] Successfully auto-registered system: '{type.Name}'");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[SystemRegistry Error] Failed to instantiate system '{type.Name}': {ex.InnerException?.Message ?? ex.Message}");
            }
        }
    }
}