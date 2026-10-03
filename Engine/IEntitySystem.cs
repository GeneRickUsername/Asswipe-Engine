namespace Asswipe.Engine;

/// <summary>
/// Contract for systems that automatically register themselves to the Flecs world.
/// </summary>
public interface IEntitySystem
{
    void RegisterSystem(EngineApp engine, Core core, World world);
}
