using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Editor;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Inventory;

/// <summary>
/// Alt takes the mouse: while it is held a click is an interaction, not an attack. Clicking a thing on the floor within
/// arm's reach takes it in the active hand (a free hand is needed); clicking nothing puts away what is in hand, or draws
/// the first weapon carried when the hands are empty. X switches the active hand. The same operations the AI uses
/// (<see cref="Asswipe.Client.Systems.Combat.CombatActionSystem.TryPickUp"/>, draw and stow), with no menu.
/// </summary>
public sealed class AltClickSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -59;

    /// <summary>How near (m) the cursor's line must pass to an item to pick it.</summary>
    public const float ClickRadius = 0.6f;

    private static readonly QueryDescription Players = new QueryDescription().WithAll<LoadoutComponent, CombatActionComponent, CombatMovementComponent>();
    private static readonly QueryDescription FloorItems = new QueryDescription().WithAll<FloorItemComponent, TransformComponent>();

    [Dependency] private Asswipe.Client.Systems.Combat.CombatActionSystem _combat = default!;

    private Entity LocalPlayer()
    {
        Entity found = Entity.Null;
        Core.World.Query(in Players, (Entity e, ref CombatMovementComponent m) =>
        {
            if (found == Entity.Null && m.PlayerControlled) found = e;
        });
        return found;
    }

    public override void Update(float deltaTime)
    {
        bool switchHand = InputActions.IsPressed(GameAction.SwitchHand);
        bool click = InputActions.IsDown(GameAction.Interact) && InputActions.IsPressed(GameAction.Attack);
        if (!switchHand && !click) return;
        var player = LocalPlayer();
        if (player == Entity.Null) return;
        if (switchHand) _combat.SwitchHand(player);
        if (!click) return;

        Entity target = Entity.Null;
        if (EditorViewport.TryMouseRay(out var origin, out var dir))
        {
            float best = ClickRadius;
            Core.World.Query(in FloorItems, (Entity it, ref TransformComponent t) =>
            {
                Vector3 rel = (t.Position - origin).ToFloat();
                float along = Vector3.Dot(rel, dir);
                if (along < 0f) return;
                float miss = Vector3.Cross(dir, rel).Length();
                if (miss < best) { best = miss; target = it; }
            });
        }
        if (target != Entity.Null) { _combat.TryPickUp(player, target); return; }
        if (_combat.IsArmed(player)) { _combat.RequestStow(player); return; }
        var carried = _combat.CarriedWeapons(player);
        if (carried.Count > 0) _combat.RequestDraw(player, carried[0].Id);
    }
}
