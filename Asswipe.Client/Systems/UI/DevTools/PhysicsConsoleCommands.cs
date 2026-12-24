using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Systems.Physics;

namespace Asswipe.Client.Systems.UI.DevTools;

/// <summary>Console commands to compare what physics costs with and without its shortcuts.</summary>
public sealed class PhysicsConsoleCommands : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private PhysicsContext _physics = default!;
    [Dependency] private RagdollSystem _ragdolls = default!;

    public override void RegisterSystem()
    {
        _console.Commands.Register("physics_threads", "physics_threads [auto|one|all]",
            "How many threads a physics step uses. Auto uses one until many bodies move.", Threads);
        _console.Commands.Register("ragdoll_sleep", "ragdoll_sleep [on|off]", "Let limp bodies that lie still fall asleep.", Sleep);
    }

    private void Threads(ConsoleContext ctx)
    {
        if (ctx.Args.Length > 0)
        {
            if (!Enum.TryParse<PhysicsThreading>(ctx.Args[0], true, out var threading) || !Enum.IsDefined(threading)) { ctx.Error("Usage: physics_threads [auto|one|all]"); return; }
            _physics.Threading = threading;
        }
        ctx.Print($"Physics threads: {_physics.Threading.ToString().ToLowerInvariant()}, now {(_physics.Threaded ? _physics.ThreadDispatcher.ThreadCount : 1)}, "
            + $"with {_physics.Simulation.Bodies.ActiveSet.Count} bodies awake (auto uses all from {_physics.ThreadsFromBodies}).");
    }

    private void Sleep(ConsoleContext ctx)
    {
        if (ctx.Args.Length > 0)
        {
            if (ctx.Args[0].ToLowerInvariant() is not ("on" or "off") ) { ctx.Error("Usage: ragdoll_sleep [on|off]"); return; }
            _ragdolls.Sleeping = ctx.Args[0].Equals("on", StringComparison.OrdinalIgnoreCase);
        }
        ctx.Print($"Limp bodies that lie still {(_ragdolls.Sleeping ? "fall asleep" : "stay awake")}; {_ragdolls.TotalDynamicBodies} ragdoll bodies awake.");
    }
}
