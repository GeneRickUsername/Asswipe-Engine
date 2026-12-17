using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Keeps every <see cref="RigMap{TKey, TValue}"/> free of dead rigs: an entity's entries go when it is deleted, and once a
/// second or so a sweep drops entries for entities that died without the delete event.
/// </summary>
public sealed class RigMapCleanupSystem : EntitySystem
{
    /// <summary>Frames between sweeps for dead entities.</summary>
    public int SweepInterval = 120;

    private int _frames;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;

    /// <summary>Last, after the palette is built, so nothing reads a map after its sweep this frame.</summary>
    public override int Order => 1000;

    public override void Update(float deltaTime)
    {
        if (++_frames < SweepInterval) return;
        _frames = 0;
        RigMaps.SweepDead();
    }

    [Event]
    public void OnDeleted(ref EntityBeforeDeletedEvent ev) => RigMaps.Forget(ev.Entity);
}
