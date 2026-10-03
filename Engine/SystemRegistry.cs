using System.Reflection;

namespace Asswipe.Engine;

public class SystemRegistry : EngineClass
{
    public void AutoRegisterAllSystems(EngineApp engine, Core core, World world, Assembly? targetAssembly = null)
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
                systemInstance.RegisterSystem(engine, core, world);

                LogInfo($"Successfully auto-registered system: '{type.Name}'");
            }
            catch (Exception ex)
            {
                LogError($"Failed to instantiate system '{type.Name}': {ex.InnerException?.Message ?? ex.Message}");
            }
        }
    }
}