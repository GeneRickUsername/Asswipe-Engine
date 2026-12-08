using Arch.Core.Extensions;
using Asswipe.Client.Systems.Movement;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.UI.DevTools;

public sealed partial class CombatConsoleCommands
{
    [Dependency] private CombatCameraSystem _combatCameraSystem = default!;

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
                if (!_combatCameraSystem.Activate(out string error)) { ctx.Error(error); return; }
                ctx.Success("Combat camera on. A/D run along the lane, W/S change lane, Q/E dodge leap, Space jump / wall run, Shift run, C crouch, F quick duck, Alt backstep (roll with C held, else back leap), Space with C held forward roll, Q/E with C held side roll. Keys are rebindable in Options > Controls.");
                break;

            case "off":
                _combatCameraSystem.Deactivate();
                ctx.Success("Back to the previous camera.");
                break;

            default:
                var movers = new QueryDescription().WithAll<CombatMovementComponent>();
                Core.World.Query(in movers, (Entity e, ref CombatMovementComponent m) =>
                    ctx.Success($"#{e.Id} {(m.PlayerControlled ? "player" : "ai")} {m.Mode} lane {m.Lane}->{m.TargetLane} speed {m.Velocity.Length():0.0} grounded {m.Grounded} evade {m.EvadeTime:0.00} crouch {m.Crouch:0.00} {m.Maneuver}"));
                break;
        }
    }
}
