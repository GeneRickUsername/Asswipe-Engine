using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Machines;
using Asswipe.Client.Systems.Movement;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.Inventory.CloseLook;

/// <summary>
/// Toggles looking down at your hands / inspecting what's in your active hand (<see cref="GameAction.LookClosely"/>, B).
/// Works at any time (including empty hands and while moving) unless incapacitated/in pain/unconscious, leaves the next active
/// hand tracking the cursor to manipulate what's in the active hand, and supports live hand switching via X.
/// </summary>
public sealed class CloseLookSystem : EntitySystem
{
    [Dependency] private AltClickSystem _clicks = default!;
    [Dependency] private AimCameraSystem _aim = default!;
    [Dependency] private DevicePanelSystem _panel = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -80; // before DevicePanelSystem, which has the same Escape and may be opened next

    private static readonly QueryDescription Lookers = new QueryDescription().WithAll<LookingCloselyComponent>();
    private readonly List<Entity> _scratch = new();

    /// <summary>Returns the item held in the character's active hand (or Entity.Null when empty).</summary>
    public static Entity ItemInHand(Entity character, out Entity hand)
    {
        hand = HandsSystem.Active(character);
        if (!HandsSystem.Valid(hand))
        {
            hand = Entity.Null;
            return Entity.Null;
        }
        var item = HandsSystem.Held(hand);
        if (item != Entity.Null && SkeletonHierarchy.TryGetParent(item, out var holder) && holder == hand)
            return item;
        return Entity.Null;
    }

    /// <summary>True when the character is conscious, upright enough, and not incapacitated by pain/knockout/ragdoll.</summary>
    public static bool CanLookAtHands(Entity e)
    {
        if (!SkeletonHierarchy.IsAlive(e) || !ActRules.CanAct(e)) return false;
        if (e.Has<KnockoutComponent>() && e.Get<KnockoutComponent>().State != KnockoutState.None) return false;
        if (e.Has<NerveComponent>())
        {
            var n = e.Get<NerveComponent>();
            if (n.Unconscious || n.InPain || n.DazedOut || n.Down || n.Shock > 0.5f) return false;
        }
        if (e.Has<RagdollComponent>())
        {
            var r = e.Get<RagdollComponent>();
            if (r.PhysicsOwnsPose || r.Mode is RagdollMode.Active or RagdollMode.Limp) return false;
        }
        if (e.Has<HitReactionComponent>())
        {
            var hr = e.Get<HitReactionComponent>();
            if (hr.Dead || hr.Dying || hr.KnockedDown || hr.HeldDown || hr.SelfRagdoll || hr.Falling) return false;
        }
        if (e.Has<PainStateComponent>() && e.Get<PainStateComponent>().PainIntensity > 0.35f) return false;
        return true;
    }

    public bool Begin(Entity character)
    {
        if (!Able(character)) return false;
        var item = ItemInHand(character, out var hand);
        if (!HandsSystem.Valid(hand)) return false;
        if (item != Entity.Null && !item.Has<CloseLookComponent>()) AddComponent(item, CloseLookFraming.Of(item, Proto));
        if (character.Has<LookingCloselyComponent>())
        {
            ref var looking = ref character.Get<LookingCloselyComponent>();
            Retarget(ref looking, hand, item);
            (looking.Leaving, looking.KeysUp) = (false, false);
        }
        else
        {
            var pos = item != Entity.Null && item.Has<TransformComponent>() ? item.Get<TransformComponent>().Position : default;
            var rot = item != Entity.Null && item.Has<TransformComponent>() ? item.Get<TransformComponent>().Rotation : Quaternion.Identity;
            AddComponent(character, new LookingCloselyComponent
            {
                Item = item,
                Hand = hand,
                HeldPosition = pos,
                HeldRotation = rot,
                FallbackLook = LookingCloselyComponent.DefaultEmptyHandLook,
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

    private void Retarget(ref LookingCloselyComponent looking, Entity newHand, Entity newItem)
    {
        if (looking.Item != newItem && looking.Item.IsAlive() && looking.Item.Has<TransformComponent>()
            && !looking.Item.Has<WeaponItemComponent>() && !looking.Item.Has<LooseBodyComponent>())
        {
            looking.Item.Get<TransformComponent>().Rotation = looking.HeldRotation;
        }
        looking.Hand = newHand;
        looking.Item = newItem;
        if (newItem != Entity.Null)
        {
            if (!newItem.Has<CloseLookComponent>()) AddComponent(newItem, CloseLookFraming.Of(newItem, Proto));
            if (newItem.Has<TransformComponent>())
            {
                var t = newItem.Get<TransformComponent>();
                looking.HeldPosition = t.Position;
                looking.HeldRotation = t.Rotation;
            }
        }
        else
        {
            looking.HeldPosition = default;
            looking.HeldRotation = Quaternion.Identity;
        }
        _panel.ShowOnGlass(newItem);
    }

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Lookers, (Entity e, ref LookingCloselyComponent looking) => { if (!looking.Leaving) _scratch.Add(e); });
        foreach (var e in _scratch)
        {
            if (!Able(e))
            {
                Stop(e);
                continue;
            }
            var curItem = ItemInHand(e, out var curHand);
            if (!HandsSystem.Valid(curHand))
            {
                Stop(e);
                continue;
            }
            ref var looking = ref e.Get<LookingCloselyComponent>();
            if (looking.Hand != curHand || looking.Item != curItem)
                Retarget(ref looking, curHand, curItem);
        }

        var player = _clicks.LocalPlayer();
        if (!player.IsAlive()) return;
        if (InputActions.IsPressed(GameAction.LookClosely))
        {
            if (CloseLookView.Active(player)) Stop(player);
            else Begin(player);
            return;
        }
        if (!CloseLookView.Active(player)) return;
        if (InputActions.IsPressed(GameAction.UseDevice)) Stop(player); // the picture comes out of the glass instead
        else if (Input.IsKeyPressed(Key.Escape))
        {
            Input.ConsumeKeyPress(Key.Escape);
            Stop(player);
        }
    }

    /// <summary>Its hands and eyes are free for it, and the camera is its own.</summary>
    private bool Able(Entity e) =>
        _aim.Active && !_aim.LaneMode && e == _aim.Player && CanLookAtHands(e) && !HandReachSystem.BusyNonSwitch(e) &&
        !e.Has<MachineOperatorComponent>() && !e.Has<BoardWorkerComponent>() && !e.Has<MachineApproachComponent>() &&
        e.Get<CombatMovementComponent>().Mode is MovementMode.Free or MovementMode.Lane or MovementMode.Float;
}
