using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Machines;
using Asswipe.Client.Systems.Movement;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.Inventory.CloseLook;

/// <summary>
/// Brings the item in the active hand up to the player's eyes (<see cref="GameAction.LookClosely"/>, P), which leaves the other hand
/// for working on it, and ends that: the same key, Escape, switching hands, or no longer being able to. The screen of a device is worked on its glass meanwhile.
/// </summary>
public sealed class CloseLookSystem : EntitySystem
{
    [Dependency] private AltClickSystem _clicks = default!;
    [Dependency] private AimCameraSystem _aim = default!;
    [Dependency] private DevicePanelSystem _panel = default!;
    [Dependency] private HandsSystem _hands = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -80; // before DevicePanelSystem, which has the same Escape and may be opened next

    private static readonly QueryDescription Lookers = new QueryDescription().WithAll<LookingCloselyComponent>();
    private readonly List<Entity> _scratch = new();

    /// <summary>What the character could look at: what is in the active hand, else (when that is empty) in another.</summary>
    public static Entity ItemInHand(Entity character, out Entity hand)
    {
        var active = HandsSystem.Active(character);
        var wanted = active != Entity.Null ? HandsSystem.Held(active) : Entity.Null;
        foreach (var h in HandsSystem.All(character).OrderByDescending(h => h == active))
        {
            // Of the hands on an item, the one it hangs from.
            if (HandsSystem.Held(h) is var item && item != Entity.Null && (wanted == Entity.Null || item == wanted) &&
                SkeletonHierarchy.TryGetParent(item, out var holder) && holder == h)
            {
                hand = h;
                return item;
            }
        }
        hand = Entity.Null;
        return Entity.Null;
    }

    public bool Begin(Entity character)
    {
        if (!Able(character) || ItemInHand(character, out var hand) is var item && item == Entity.Null) return false;
        // The hand that brings it up is the active one, so the free hand is the other.
        if (HandsSystem.Held(HandsSystem.Active(character)) != item)
            for (int i = HandsSystem.All(character).Length; i > 1 && HandsSystem.Active(character) != hand; i--) _hands.SwitchHand(character);
        if (!item.Has<CloseLookComponent>()) AddComponent(item, CloseLookFraming.Of(item, Proto));
        if (character.Has<LookingCloselyComponent>())
        {
            ref var lowering = ref character.Get<LookingCloselyComponent>();
            if (lowering.Item != item) return false;
            (lowering.Leaving, lowering.KeysUp) = (false, false);
        }
        else
        {
            var t = item.Get<TransformComponent>();
            AddComponent(character, new LookingCloselyComponent
            {
                Item = item, Hand = hand, HeldPosition = t.Position, HeldRotation = t.Rotation,
                Eyes = CloseLookView.EyesOf(character, character.Get<CharacterRigComponent>())
            });
        }
        _panel.ShowOnGlass(item);
        return true;
    }

    public void Stop(Entity character)
    {
        if (!character.IsAlive() || !CloseLookView.Active(character)) return;
        character.Get<LookingCloselyComponent>().Leaving = true;
        _panel.Show(Entity.Null);
    }

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Lookers, (Entity e, ref LookingCloselyComponent looking) => { if (!looking.Leaving) _scratch.Add(e); });
        foreach (var e in _scratch)
            if (!Able(e) || HandsSystem.Held(e.Get<LookingCloselyComponent>().Hand) != e.Get<LookingCloselyComponent>().Item ||
                HandsSystem.Held(HandsSystem.Active(e)) != e.Get<LookingCloselyComponent>().Item) Stop(e);

        var player = _clicks.LocalPlayer();
        if (!player.IsAlive()) return;
        if (!CloseLookView.Active(player))
        {
            if (InputActions.IsPressed(GameAction.LookClosely)) Begin(player);
        }
        else if (InputActions.IsPressed(GameAction.LookClosely) || InputActions.IsPressed(GameAction.UseDevice)) Stop(player); // the picture comes out of the glass instead
        else if (Input.IsKeyPressed(Key.Escape))
        {
            Input.ConsumeKeyPress(Key.Escape);
            Stop(player);
        }
    }

    /// <summary>Its hands and eyes are free for it, and the camera is its own.</summary>
    private bool Able(Entity e) =>
        _aim.Active && !_aim.LaneMode && e == _aim.Player && ActRules.CanAct(e) && !HandReachSystem.Busy(e) &&
        !e.Has<MachineOperatorComponent>() && !e.Has<BoardWorkerComponent>() && !e.Has<MachineApproachComponent>() &&
        e.Get<CombatMovementComponent>().Mode is MovementMode.Free or MovementMode.Lane or MovementMode.Float;
}
