using System.Reflection;

namespace Asswipe.Engine;

public class SystemRegistry
{
    public void AutoRegisterAllSystems(World world, Assembly? targetAssembly = null)
    {
        Assembly assembly = targetAssembly ?? Assembly.GetExecutingAssembly();

        var systemTypes = assembly.GetTypes()
            .Where(t => typeof(IEntitySystem).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract);

        foreach (Type type in systemTypes)
        {
            try
            {
                IEntitySystem? systemInstance = null;
                systemInstance = (IEntitySystem)Activator.CreateInstance(type)!;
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