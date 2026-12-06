using System.Reflection;
using Arch.Core;

namespace Asswipe.Shared.Engine;

public class SystemRegistry : EngineClass
{
    private readonly Dictionary<Type, object> _systems = new();

    // Group systems by execution phase for fast frame ticking
    private readonly Dictionary<ExecutionPhase, List<IEntitySystem>> _phaseSystems = new()
    {
        { ExecutionPhase.PrePhysics, new() },
        { ExecutionPhase.Main, new() },
        { ExecutionPhase.Physics, new() },
        { ExecutionPhase.PostPhysics, new() },
        { ExecutionPhase.Render, new() },
        { ExecutionPhase.Shadow, new() },
        { ExecutionPhase.Overlay, new() }
    };

    public void AutoRegisterAllSystems(Core core, World world)
    {
        var systemTypes = new List<Type>();

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                var types = assembly.GetTypes()
                    .Where(t => typeof(IEntitySystem).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract);

                systemTypes.AddRange(types);
            }
            catch (ReflectionTypeLoadException ex)
            {
                var types = ex.Types.Where(t => t != null && typeof(IEntitySystem).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract)!;
                systemTypes.AddRange(types!);
            }
            catch (Exception) { /* Ignore restricted assemblies */ }
        }

        // =========================================================================
        // PASS 1: Instantiate all systems
        // =========================================================================
        InjectionContext.SuppressAutoInject = true;
        try
        {
            foreach (Type type in systemTypes)
            {
                try
                {
                    object instance = Activator.CreateInstance(type)!;
                    _systems[type] = instance;

                    if (instance is EntitySystem entitySystem)
                    {
                        entitySystem.Core = core;
                    }

                    IoCManager.RegisterInstance(instance, type);
                }
                catch (Exception ex)
                {
                    LogError($"Failed to instantiate system '{type.Name}': {ex.InnerException?.Message ?? ex.Message}");
                }
            }
        }
        finally
        {
            InjectionContext.SuppressAutoInject = false;
        }

        // =========================================================================
        // PASS 2: Inject [Dependency] references
        // =========================================================================
        foreach (var instance in _systems.Values)
        {
            try
            {
                IoCManager.InjectDependencies(instance);
            }
            catch (Exception ex)
            {
                LogError($"Failed to inject dependencies for system '{instance.GetType().Name}': {ex.Message}");
            }
        }

        // =========================================================================
        // PASS 3: Call RegisterSystem and bucket into phases
        // =========================================================================
        foreach (var (type, instance) in _systems)
        {
            try
            {
                if (instance is IEntitySystem entitySystem)
                {
                    entitySystem.Register();

                    // Bucket the system into its designated execution phase
                    _phaseSystems[entitySystem.Phase].Add(entitySystem);

                    LogInfo($"Successfully auto-registered system: '{type.Name}' (Phase: {entitySystem.Phase})");
                }
            }
            catch (Exception ex)
            {
                LogError($"Failed to register system '{type.Name}': {ex.InnerException?.Message ?? ex.Message}");
            }
        }

        // Stable sort each phase by IEntitySystem.Order so dependent systems (e.g. layout -> hit-testing) run in sequence
        foreach (var phase in _phaseSystems.Keys.ToList())
        {
            _phaseSystems[phase] = _phaseSystems[phase]
                .Select((system, index) => (system, index))
                .OrderBy(x => x.system.Order)
                .ThenBy(x => x.index)
                .Select(x => x.system)
                .ToList();
        }
    }

    // --- Execution Phase Runners (Called by Core.cs) ---

    public void RunPrePhysics(float deltaTime) => TickPhase(ExecutionPhase.PrePhysics, deltaTime);
    public void RunMain(float deltaTime) => TickPhase(ExecutionPhase.Main, deltaTime);
    public void RunPhysics(float deltaTime) => TickPhase(ExecutionPhase.Physics, deltaTime);
    public void RunPostPhysics(float deltaTime) => TickPhase(ExecutionPhase.PostPhysics, deltaTime);
    public void RunRender(float deltaTime) => TickPhase(ExecutionPhase.Render, deltaTime);
    public void RunShadow(float deltaTime) => TickPhase(ExecutionPhase.Shadow, deltaTime);
    public void RunOverlay(float deltaTime) => TickPhase(ExecutionPhase.Overlay, deltaTime);

    /// <summary>Per-system tick timings (see <see cref="SystemProfiler"/>).</summary>
    public SystemProfiler Profiler { get; } = new();

    private void TickPhase(ExecutionPhase phase, float deltaTime)
    {
        var systems = _phaseSystems[phase];
        for (int i = 0; i < systems.Count; i++)
        {
            long start = SystemProfiler.Timestamp();
            systems[i].Update(deltaTime);
            Profiler.Record(systems[i], phase, start);
        }
    }

    public EntitySystem? TryGetSystem(Type t)
    {
        if (_systems.TryGetValue(t, out var system))
            return (EntitySystem)system;

        return null;
    }

    public T GetSystem<T>() where T : class
    {
        if (_systems.TryGetValue(typeof(T), out var system))
            return (T)system;

        return IoCManager.Resolve<T>();
    }

    /// <summary>
    /// Returns all registered system instances across all phases.
    /// Useful for global event bus initialization or diagnostics.
    /// </summary>
    public IEnumerable<IEntitySystem> GetAllSystems()
    {
        return _systems.Values.OfType<IEntitySystem>();
    }
}
