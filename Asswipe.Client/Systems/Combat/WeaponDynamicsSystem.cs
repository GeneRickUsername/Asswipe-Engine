using System.Numerics;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Impact recoil relative to the animated pose. Blade sweeps resolve contact. Only a resolved
/// impulse moves the wrist, so translating or rotating the weapon cannot create its own recoil.
/// </summary>
public sealed class WeaponDynamicsSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -66;
    public override void RegisterSystem() { }

    private sealed class Body
    {
        public WeaponOffset Offset;
    }

    private readonly Dictionary<(Entity, bool), Body> _bodies = new();
    private readonly List<(Entity, bool)> _dead = new();

    /// <summary>Bodies being tracked (tests, debug).</summary>
    public int Count => _bodies.Count;

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0f, 0.05f);
        _dead.Clear();
        foreach (var (key, b) in _bodies)
        {
            b.Offset.Step(dt, Vector3.Zero);
            if (!SkeletonHierarchy.IsAlive(key.Item1) ||
                (b.Offset.Value == Vector3.Zero && b.Offset.Velocity == Vector3.Zero))
                _dead.Add(key);
        }
        foreach (var key in _dead) _bodies.Remove(key);
    }

    private Body Get(Entity e, bool left, WeaponSpringProfile profile)
    {
        if (!_bodies.TryGetValue((e, left), out var b)) _bodies[(e, left)] = b = new Body();
        b.Offset.Tune(profile);
        return b;
    }

    /// <summary>One velocity impulse in metres per second from a resolved contact.</summary>
    public void Kick(Entity e, bool left, WeaponSpringProfile profile, Vector3 deltaV)
    {
        Get(e, left, profile).Offset.Kick(deltaV);
    }

    /// <summary>How far the weapon on this side is off its pose (world, m); zero when untouched.</summary>
    public Vector3 OffsetOf(Entity e, bool left) => _bodies.TryGetValue((e, left), out var b) ? b.Offset.Value : Vector3.Zero;

    /// <summary>How fast the weapon on this side is moving off its pose (m/s).</summary>
    public Vector3 VelocityOf(Entity e, bool left) => _bodies.TryGetValue((e, left), out var b) ? b.Offset.Velocity : Vector3.Zero;

    /// <summary>Both hands' weapons are back on their lines.</summary>
    public bool OnLine(Entity e) => OnLine(e, true) && OnLine(e, false);

    /// <summary>The weapon on this side is back on its line.</summary>
    public bool OnLine(Entity e, bool left) => !_bodies.TryGetValue((e, left), out var b) || b.Offset.OnLine;

    /// <summary>Seconds the weapon on this side takes to come back on line from its state now.</summary>
    public float TimeToLine(Entity e, bool left) => _bodies.TryGetValue((e, left), out var b) ? WeaponOffsetMath.TimeToLine(b.Offset, Vector3.Zero) : 0f;

    public float TimeToLineAfter(Entity e, bool left, WeaponSpringProfile profile, Vector3 deltaV)
    {
        var offset = _bodies.TryGetValue((e, left), out var b) ? b.Offset : default;
        offset.Tune(profile);
        return WeaponOffsetMath.TimeToLine(offset, deltaV);
    }

    /// <summary>Every weapon spring being tracked: its fighter, hand, offset off the pose (m), velocity (m/s) and whether it is back
    /// on its line (debug overlay's <c>springs</c> layer, tests). Fills <paramref name="into"/> after clearing it.</summary>
    public void CopyActive(List<(Entity Rig, bool Left, Vector3 Offset, Vector3 Velocity, bool OnLine)> into)
    {
        into.Clear();
        foreach (var (key, b) in _bodies)
            if (SkeletonHierarchy.IsAlive(key.Item1)) into.Add((key.Item1, key.Item2, b.Offset.Value, b.Offset.Velocity, b.Offset.OnLine));
    }

    public void Clear(Entity e)
    {
        _bodies.Remove((e, true));
        _bodies.Remove((e, false));
    }
}
