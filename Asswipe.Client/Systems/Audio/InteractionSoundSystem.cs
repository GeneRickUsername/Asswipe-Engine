using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Events.Machines;

namespace Asswipe.Client.Systems.Audio;

/// <summary>Picking things up, putting them away, and working machines.</summary>
public sealed class InteractionSoundSystem : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private SoundCueSystem _cues = default!;

    private readonly List<Entity> _released = [];

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 49; // just before SoundSystem places the sounds

    /// <summary>What falls once it is let go of is heard when it lands (KnockSoundSystem).</summary>
    public override void Update(float deltaTime)
    {
        foreach (var item in _released)
            if (item.IsAlive() && !item.Has<FloorItemComponent>() && !item.Has<RigidBodyComponent>()) _sound.PlayOn(item, _cues.Cues.ItemDrop);
        _released.Clear();
    }

    [Event]
    public void OnPickup(Entity owner, ref ItemPickedUpEvent ev) => _sound.PlayOn(ev.Item, _cues.Cues.ItemPickup);

    [Event]
    public void OnRelease(Entity owner, ref ItemReleasedEvent ev) => _released.Add(ev.Item);

    [Event]
    public void OnPress(Entity<MachineControlComponent> control, ref ControlPressedEvent ev) => _sound.PlayOn(control.Owner, _cues.Cues.ControlPress);

    [Event]
    public void OnLift(Entity<MachineControlComponent> control, ref ControlReleasedEvent ev) => _sound.PlayOn(control.Owner, _cues.Cues.ControlRelease);

    [Event]
    public void OnDetent(Entity<MachineControlComponent> control, ref ControlChangedEvent ev) => _sound.PlayOn(control.Owner, _cues.Cues.ControlDetent);

    [Event]
    public void OnVended(ref ItemVendedEvent ev) => _sound.PlayOn(ev.Item, _cues.Cues.ItemVended);
}
