using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Systems.Physics;
using BepuPhysics;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The weapons' own motion: one <see cref="WeaponOffset"/> per fighter and hand, a second-order system riding on top of the
/// animated pose (see <see cref="SecondOrderDynamics"/>). The pose stays what the animation says. Only knocks are simulated:
/// a parry kicks the attacker's weapon off its line, and the spring brings it home at the weapon's own frequency, damping
/// and response, heavy ones slowly. The animation adds <see cref="OffsetOf"/> to the weapon's tip, and the combat layer asks
/// <see cref="OnLine"/> before it lets a new strike start, so how long a fighter is open is whatever its weapon needs, not a
/// timer. Fists are weapons here too: they get the profile of the fists' prototype.
///
/// <para>Runs at Main / -66, before the combat layer (-65), which feeds it the pose's tip velocity each tick.</para>
/// </summary>
public sealed class WeaponDynamicsSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -66;
    public override void RegisterSystem() { }

    [Dependency] private BepuPhysicsSystem _bepu = default!;
    [Dependency] private RagdollSystem _ragdolls = default!;

    /// <summary>Seconds a physical weapon body stays when nobody feeds it (the weapon was put away).</summary>
    private const float StaleSeconds = 1f;
    private float _clock;

    private sealed class Body
    {
        /// <summary>The weapon as a Bepu body (a drawn blade): a dynamic sphere at the tip, sprung to the animated tip, so a
        /// knock and the bounce off another weapon or a body are the physics engine's. Fists have none and keep the spring.</summary>
        public ColliderBody Phys;
        public bool HasPhys;
        public ConstraintHandle Tether;
        public Vector3 Anchor;
        public float Seen;
        public WeaponSpringProfile Profile;
        public WeaponOffset Offset;
        public Vector3 PoseVelocity;
        public float Idle;
        /// <summary>A parry knocked it off its line and it has not come back yet (its own swing's lag does not count).</summary>
        public bool Knocked;
    }

    private readonly Dictionary<(Entity, bool), Body> _bodies = new();
    private readonly List<(Entity, bool)> _dead = new();

    /// <summary>Bodies being tracked (tests, debug).</summary>
    public int Count => _bodies.Count;

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0f, 0.05f);
        _clock += dt;
        _dead.Clear();
        foreach (var (key, b) in _bodies)
        {
            if (!SkeletonHierarchy.IsAlive(key.Item1)) { _dead.Add(key); continue; }
            if (b.HasPhys)
            {
                if (_clock - b.Seen > StaleSeconds) { _dead.Add(key); continue; }
                if (b.Knocked && PhysOnLine(b)) b.Knocked = false;
                continue;
            }
            b.Offset.Step(dt, b.PoseVelocity);
            if (b.Knocked && b.Offset.OnLine) b.Knocked = false;
            b.PoseVelocity = Vector3.Zero;
            if (b.Offset.Value == Vector3.Zero) { b.Idle += dt; if (b.Idle > 5f) _dead.Add(key); } else b.Idle = 0f;
        }
        foreach (var k in _dead) Remove(k);
    }

    private void Remove((Entity, bool) key)
    {
        if (_bodies.Remove(key, out var b) && b.HasPhys) Free(b);
    }

    private void Free(Body b)
    {
        _bepu.RemoveConstraint(b.Tether);
        _bepu.RemoveColliderBody(ref b.Phys);
        b.HasPhys = false;
    }

    private Vector3 PhysOffset(Body b) => _bepu.GetPose(b.Phys.Handle).Position - b.Anchor;
    private bool PhysOnLine(Body b) => PhysOffset(b).Length() < WeaponOffset.OnLineDistance && _bepu.GetVelocity(b.Phys.Handle).Linear.Length() < WeaponOffset.OnLineSpeed;

    /// <summary>
    /// Feeds a drawn blade's tip to its physical body (every tick). <paramref name="tip"/> is where the weapon is shown, which
    /// already carries the knock, so the anchor (where the animation alone puts it) is the tip less the offset. The body is
    /// carried with the anchor, and its tether pulls it home at the weapon's own stiffness; contacts with other weapons and
    /// bodies are Bepu's.
    /// </summary>
    public void SetTip(Entity e, bool left, WeaponSpringProfile profile, Vector3 tip, float massKg, float radius)
    {
        var b = Get(e, left, profile);
        b.Seen = _clock;
        b.Profile = profile;
        float mass = Math.Clamp(massKg, 0.2f, 20f);
        if (!b.HasPhys)
        {
            int group = _ragdolls.GroupOf(e);
            if (group == 0) group = _bepu.AllocateCollisionGroup();
            var def = new Asswipe.Shared.Prototypes.Physics.BoneColliderDefinition { Shape = Asswipe.Shared.Prototypes.Physics.ColliderShapeKind.Sphere, Radius = MathF.Max(0.03f, radius) };
            b.Phys = _bepu.AddColliderBody(def, new RigidPose(tip, Quaternion.Identity), mass, false, group, 0.02f, collisionMember: -1);
            b.Tether = _bepu.AddTether(b.Phys.Handle, Vector3.Zero, tip, mass * 600f, profile.F);
            b.Anchor = tip;
            b.HasPhys = true;
            b.Offset.Clear();
            return;
        }
        var at = _bepu.GetPose(b.Phys.Handle);
        Vector3 anchor = tip - (at.Position - b.Anchor);
        // Carry the body along with the animation, so only the knock is left in the offset.
        _bepu.Teleport(b.Phys.Handle, new RigidPose(at.Position + (anchor - b.Anchor), at.Orientation));
        b.Anchor = anchor;
        _bepu.SetTether(b.Tether, Vector3.Zero, anchor, mass * 600f, profile.F);
    }

    private Body Get(Entity e, bool left, WeaponSpringProfile profile)
    {
        if (!_bodies.TryGetValue((e, left), out var b)) _bodies[(e, left)] = b = new Body();
        b.Offset.Tune(profile);
        return b;
    }

    /// <summary>Tells the weapon in <paramref name="e"/>'s hand on this side how its pose's tip is moving (m/s) this tick.</summary>
    public void SetPoseVelocity(Entity e, bool left, WeaponSpringProfile profile, Vector3 velocity) => Get(e, left, profile).PoseVelocity = velocity;

    /// <summary>One velocity kick (m/s) into the weapon on this side.</summary>
    public void Kick(Entity e, bool left, WeaponSpringProfile profile, Vector3 deltaV)
    {
        var b = Get(e, left, profile);
        // No second-order spring any more: a drawn blade is a physics body, and a bare limb is knocked by the ragdoll
        // (CombatActionSystem.DeflectStrike). A weapon with no body yet takes no knock.
        if (!b.HasPhys) return;
        _bepu.AddVelocity(b.Phys.Handle, deltaV, Vector3.Zero);
        b.Knocked = true;
        b.Idle = 0f;
    }

    /// <summary>How far the weapon on this side is off its pose (world, m); zero when untouched.</summary>
    public Vector3 OffsetOf(Entity e, bool left) => _bodies.TryGetValue((e, left), out var b) ? (b.HasPhys ? PhysOffset(b) : b.Offset.Value) : Vector3.Zero;

    /// <summary>How fast the weapon on this side is moving off its pose (m/s).</summary>
    public Vector3 VelocityOf(Entity e, bool left) => _bodies.TryGetValue((e, left), out var b) ? (b.HasPhys ? _bepu.GetVelocity(b.Phys.Handle).Linear : b.Offset.Velocity) : Vector3.Zero;

    /// <summary>Both hands' weapons are back on their lines.</summary>
    public bool OnLine(Entity e) => OnLine(e, true) && OnLine(e, false);

    /// <summary>The weapon on this side is back on its line.</summary>
    public bool OnLine(Entity e, bool left) => !_bodies.TryGetValue((e, left), out var b) || !b.Knocked || (b.HasPhys ? PhysOnLine(b) : b.Offset.OnLine);

    /// <summary>Seconds the weapon on this side takes to come back on line from its state now.</summary>
    public float TimeToLine(Entity e, bool left) => _bodies.TryGetValue((e, left), out var b) ? (b.HasPhys ? PhysTimeToLine(b, Vector3.Zero) : WeaponOffsetMath.TimeToLine(b.Offset, Vector3.Zero)) : 0f;

    private float PhysTimeToLine(Body b, Vector3 extra)
    {
        var est = new WeaponOffset();
        est.Tune(b.Profile);
        est.Kick(_bepu.GetVelocity(b.Phys.Handle).Linear);
        return WeaponOffsetMath.TimeToLine(est, extra);
    }

    /// <summary>Seconds the weapon on this side would take to come back on line if it were kicked by <paramref name="deltaV"/> now.</summary>
    public float TimeToLineAfter(Entity e, bool left, WeaponSpringProfile profile, Vector3 deltaV)
    {
        var b = Get(e, left, profile);
        return b.HasPhys ? PhysTimeToLine(b, deltaV) : WeaponOffsetMath.TimeToLine(b.Offset, deltaV);
    }

    /// <summary>Every weapon spring being tracked: its fighter, hand, offset off the pose (m), velocity (m/s) and whether it is back
    /// on its line (debug overlay's <c>springs</c> layer, tests). Fills <paramref name="into"/> after clearing it.</summary>
    public void CopyActive(List<(Entity Rig, bool Left, Vector3 Offset, Vector3 Velocity, bool OnLine)> into)
    {
        into.Clear();
        foreach (var (key, b) in _bodies)
            if (SkeletonHierarchy.IsAlive(key.Item1)) into.Add(b.HasPhys ? (key.Item1, key.Item2, PhysOffset(b), _bepu.GetVelocity(b.Phys.Handle).Linear, PhysOnLine(b)) : (key.Item1, key.Item2, b.Offset.Value, b.Offset.Velocity, b.Offset.OnLine));
    }

    /// <summary>Puts a fighter's weapons back on their lines (it is disabled, or lost the weapon).</summary>
    public void Clear(Entity e)
    {
        Remove((e, true));
        Remove((e, false));
    }
}
