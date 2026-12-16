using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.IK;

namespace Asswipe.Systems.Physics;

/// <summary>
/// The IK chain settings a balance system changes on a rig's FABRIK chains (PoseLock, the target rotation), as they were
/// before it took them, so it can hand them back exactly. Claims clear themselves every frame, but a lock or a target
/// rotation left behind would keep bending the limb after the balance has let go (feet left pointed at the last sole
/// angle the stumble gave them).
/// </summary>
public sealed class BalanceChainClaims
{
    private readonly Dictionary<(Entity Rig, string Bone), (float PoseLock, bool HasRotation, Quaternion Rotation)> _saved = new();

    /// <summary>Remembers the chain's own settings the first time the balance writes to it.</summary>
    public void Take(Entity rig, in FabrikChainSpec spec)
    {
        var key = (rig, spec.EndEffectorBone);
        if (!_saved.ContainsKey(key)) _saved[key] = (spec.PoseLock, spec.HasTargetRotation, spec.TargetRotation);
    }

    /// <summary>Puts back the settings of every chain of <paramref name="rig"/> the balance took (and drops its claims).</summary>
    public void Release(Entity rig)
    {
        if (_saved.Count == 0) return;
        List<(Entity, string)>? done = null;
        foreach (var (key, saved) in _saved)
        {
            if (key.Rig != rig) continue;
            (done ??= new()).Add(key);
            if (!rig.IsAlive() || !rig.Has<FabrikChainSourceComponent>()) continue;
            var chains = rig.Get<FabrikChainSourceComponent>().Chains;
            if (chains == null) continue;
            for (int i = 0; i < chains.Count; i++)
            {
                if (chains[i].EndEffectorBone != key.Bone) continue;
                var spec = chains[i];
                spec.PoseLock = saved.PoseLock;
                spec.HasTargetRotation = saved.HasRotation;
                spec.TargetRotation = saved.Rotation;
                spec.Claimed = false;
                spec.HasPole = false;
                chains[i] = spec;
            }
        }
        if (done != null) foreach (var key in done) _saved.Remove(key);
    }

    /// <summary>Forgets rigs that no longer exist.</summary>
    public void Purge()
    {
        if (_saved.Count == 0) return;
        foreach (var key in _saved.Keys.Where(k => !k.Rig.IsAlive()).ToList()) _saved.Remove(key);
    }
}
