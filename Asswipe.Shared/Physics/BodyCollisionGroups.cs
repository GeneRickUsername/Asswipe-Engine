using BepuPhysics;

namespace Asswipe.Shared.Physics;

/// <summary>
/// Per-body collision group read by <see cref="SimpleNarrowPhaseCallbacks"/>: two bodies with the same non-zero group never
/// generate contacts (a ragdoll's own bodies, which joint limits already keep apart). Bodies never assigned stay in group 0
/// and collide with everything. Written only between timesteps; the narrow phase only reads, so no locking is needed.
/// </summary>
public sealed class BodyCollisionGroups
{
    private int[] _groups = new int[256];

    public void Set(BodyHandle handle, int group)
    {
        if (handle.Value < 0) return;
        if (handle.Value >= _groups.Length)
            Array.Resize(ref _groups, Math.Max(handle.Value + 1, _groups.Length * 2));
        _groups[handle.Value] = group;
    }

    public void Clear(BodyHandle handle) => Set(handle, 0);

    public int Get(BodyHandle handle)
    {
        var groups = _groups;
        return (uint)handle.Value < (uint)groups.Length ? groups[handle.Value] : 0;
    }
}
