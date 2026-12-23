using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Events.Machines;

namespace Asswipe.Client.Systems.Audio;

/// <summary>Picking things up, dropping them, and working machines.</summary>
public sealed class InteractionSoundSystem : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private SoundCueSystem _cues = default!;

    [Event]
    public void OnPickup(Entity owner, ref ItemPickedUpEvent ev) => _sound.PlayOn(ev.Item, _cues.Cues.ItemPickup);

    [Event]
    public void OnRelease(Entity owner, ref ItemReleasedEvent ev) => _sound.PlayOn(ev.Item, _cues.Cues.ItemDrop);

    [Event]
    public void OnPress(Entity<MachineControlComponent> control, ref ControlPressedEvent ev) => _sound.PlayOn(control.Owner, _cues.Cues.ControlPress);

    [Event]
    public void OnLift(Entity<MachineControlComponent> control, ref ControlReleasedEvent ev) => _sound.PlayOn(control.Owner, _cues.Cues.ControlRelease);

    [Event]
    public void OnDetent(Entity<MachineControlComponent> control, ref ControlChangedEvent ev) => _sound.PlayOn(control.Owner, _cues.Cues.ControlDetent);

    [Event]
    public void OnVended(ref ItemVendedEvent ev) => _sound.PlayOn(ev.Item, _cues.Cues.ItemVended);
}
