using BepuPhysics;

namespace Asswipe.Shared.Physics;

/// <summary>
/// Per-body collision group read by <see cref="SimpleNarrowPhaseCallbacks"/>. Bodies never assigned stay in group 0 and
/// collide with everything. Two bodies in the same non-zero group (one ragdoll):
/// <list type="bullet">
/// <item>without a member index (-1) never generate contacts;</item>
/// <item>with member indices (0..63) collide unless either one's mask lists the other: a ragdoll lists the bodies its
/// joints already keep apart (parent and child, the bodies round the same trunk joint), so an arm still cannot pass through
/// its own chest, nor a leg through the other leg.</item>
/// </list>
/// A <b>proxy</b> body (a standing character's moving copy of its own shapes, see RagdollSystem's proxies) touches only
/// other characters' bodies: never the static world (it follows the animation, the floor is the character controller's
/// business) and never another proxy.
/// Written only between timesteps; the narrow phase only reads, so no locking is needed.
/// </summary>
public sealed class BodyCollisionGroups
{
    private int[] _groups = new int[256];
    private sbyte[] _members = new sbyte[256];
    private ulong[] _masks = new ulong[256];
    private bool[] _proxies = new bool[256];

    public void Set(BodyHandle handle, int group) => Set(handle, group, -1, 0UL);

    /// <summary>Puts a body in <paramref name="group"/> as member <paramref name="member"/> (0..63, or -1 for no
    /// self-collision), not colliding with the members whose bits are set in <paramref name="ignore"/>.</summary>
    public void Set(BodyHandle handle, int group, int member, ulong ignore) => Set(handle, group, member, ignore, false);

    /// <summary>As above; <paramref name="proxy"/> marks a character proxy body (see the class notes).</summary>
    public void Set(BodyHandle handle, int group, int member, ulong ignore, bool proxy)
    {
        if (handle.Value < 0) return;
        if (handle.Value >= _groups.Length)
        {
            int size = Math.Max(handle.Value + 1, _groups.Length * 2);
            Array.Resize(ref _groups, size);
            Array.Resize(ref _members, size);
            Array.Resize(ref _masks, size);
            Array.Resize(ref _proxies, size);
        }
        _groups[handle.Value] = group;
        _members[handle.Value] = (sbyte)(member is >= 0 and < 64 ? member : -1);
        _masks[handle.Value] = ignore;
        _proxies[handle.Value] = proxy;
    }

    /// <summary>True for a character proxy body.</summary>
    public bool IsProxy(BodyHandle handle)
    {
        var proxies = _proxies;
        return (uint)handle.Value < (uint)proxies.Length && proxies[handle.Value];
    }

    public void Clear(BodyHandle handle) => Set(handle, 0, -1, 0UL);

    public int Get(BodyHandle handle)
    {
        var groups = _groups;
        return (uint)handle.Value < (uint)groups.Length ? groups[handle.Value] : 0;
    }

    /// <summary>True when the two bodies may generate contacts.</summary>
    public bool Allows(BodyHandle a, BodyHandle b)
    {
        var groups = _groups;
        if ((uint)a.Value >= (uint)groups.Length || (uint)b.Value >= (uint)groups.Length) return true;
        if (_proxies[a.Value] && _proxies[b.Value]) return false;
        int ga = groups[a.Value];
        if (ga == 0 || ga != groups[b.Value]) return true;
        int ma = _members[a.Value], mb = _members[b.Value];
        if (ma < 0 || mb < 0) return false;
        return ((_masks[a.Value] >> mb) & 1UL) == 0 && ((_masks[b.Value] >> ma) & 1UL) == 0;
    }
}
