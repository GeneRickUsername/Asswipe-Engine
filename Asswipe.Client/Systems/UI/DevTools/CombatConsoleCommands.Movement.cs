using Arch.Core.Extensions;
using Asswipe.Client.Systems.Movement;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.UI.DevTools;

public sealed partial class CombatConsoleCommands
{
    private readonly List<Entity> _suspendedCameras = new();
    private Entity _combatCamera = Entity.Null;

    partial void RegisterMovementCommands()
    {
        _console.Commands.Register("combat", "combat <on|off|status>",
            "Switch to the combat camera (side view on lanes, chase view in free-roam zones) and drive the player-controlled character with the keyboard; off returns to the fly camera.", Combat);
    }

    private void Combat(ConsoleContext ctx)
    {
        string mode = ctx.Args.Length > 0 ? ctx.Args[0].ToLowerInvariant() : "status";
        switch (mode)
        {
            case "on":
                if (!SkeletonHierarchy.IsAlive(_combatCamera))
                {
                    _combatCamera = Proto.SpawnFromPrototype("CombatCamera");
                    if (_combatCamera == Entity.Null) { ctx.Error("No 'CombatCamera' prototype."); return; }
                }
                _suspendedCameras.Clear();
                var query = new QueryDescription().WithAll<CameraComponent>();
                Core.World.Query(in query, (Entity e, ref CameraComponent c) =>
                {
                    if (e == _combatCamera || !c.IsActive) return;
                    c.IsActive = false;
                    _suspendedCameras.Add(e);
                });
                _combatCamera.Get<CameraComponent>().IsActive = true;
                ctx.Success("Combat camera on. A/D run along the lane, W/S change lane, Q/E sidestep, Space jump / wall run, Shift run, F dash, Alt backdash.");
                break;

            case "off":
                if (SkeletonHierarchy.IsAlive(_combatCamera)) _combatCamera.Get<CameraComponent>().IsActive = false;
                foreach (var e in _suspendedCameras)
                    if (SkeletonHierarchy.IsAlive(e) && e.Has<CameraComponent>()) e.Get<CameraComponent>().IsActive = true;
                _suspendedCameras.Clear();
                ctx.Success("Back to the previous camera.");
                break;

            default:
                var movers = new QueryDescription().WithAll<CombatMovementComponent>();
                Core.World.Query(in movers, (Entity e, ref CombatMovementComponent m) =>
                    ctx.Success($"#{e.Id} {(m.PlayerControlled ? "player" : "ai")} {m.Mode} lane {m.Lane}->{m.TargetLane} speed {m.Velocity.Length():0.0} grounded {m.Grounded} evade {m.EvadeTime:0.00}"));
                break;
        }
    }
}
