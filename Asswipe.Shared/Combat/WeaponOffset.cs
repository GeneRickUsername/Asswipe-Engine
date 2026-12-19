using System.Numerics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>
/// How far a weapon is displaced from the pose that drives it, as a second-order system (<see cref="SecondOrderDynamics"/>:
/// stable at any step, so a dipped frame rate or a hard knock cannot blow it up). The animation adds <see cref="Value"/>
/// to the weapon's tip; a parry puts one velocity kick into it (<see cref="Kick"/>) and the spring does the rest. At rest
/// it is exactly zero, so a weapon nobody touched moves as it always did.
/// </summary>
public struct WeaponOffset
{
    private SecondOrderDynamics _spring;
    private bool _live;
    private WeaponSpringProfile _profile;

    /// <summary>Distance (m) the tip is within to count as back on line, and the speed (m/s) it is within to count as still.</summary>
    public const float OnLineDistance = 0.08f;
    public const float OnLineSpeed = 0.5f;
    /// <summary>The longest step (s) the spring takes in one go. The stable update of <see cref="SecondOrderDynamics"/> never blows
    /// up, but at a big step it also stops being the same system (the knock grows with the frame time). Longer frames are
    /// stepped in several, so the knock and the recovery do not depend on the frame rate.</summary>
    public const float MaxSubstep = 1f / 120f;

    /// <summary>The tip's displacement from the pose (m).</summary>
    public readonly Vector3 Value => _live ? _spring.Value : Vector3.Zero;
    public readonly Vector3 Velocity => _live ? _spring.Velocity : Vector3.Zero;
    public readonly WeaponSpringProfile Profile => _profile;

    /// <summary>The weapon is back on its line and still: it can start its next strike.</summary>
    public readonly bool OnLine => !_live || (_spring.Value.Length() < OnLineDistance && _spring.Velocity.Length() < OnLineSpeed);

    /// <summary>Tunes the spring. Unchanged values keep the state; new ones restart it where the tip is.</summary>
    public void Tune(WeaponSpringProfile profile)
    {
        if (_live && _profile == profile) return;
        Vector3 at = _live ? _spring.Value : Vector3.Zero, v = _live ? _spring.Velocity : Vector3.Zero;
        _profile = profile;
        _spring = new SecondOrderDynamics(profile.F, profile.Zeta, profile.R, Vector3.Zero);
        _live = true;
        if (at != Vector3.Zero || v != Vector3.Zero)
        {
            _spring.Reset(at);
            _spring.Kick(v);
        }
    }

    /// <summary>One velocity kick (m/s): the whole of a parry's push.</summary>
    public void Kick(Vector3 deltaV)
    {
        if (!_live) return;
        _spring.Kick(deltaV);
    }

    /// <summary>
    /// Steps by <paramref name="dt"/>. The target is the pose itself (no offset); <paramref name="poseVelocity"/> is how
    /// the pose's tip is moving, which the response <see cref="WeaponSpringProfile.R"/> reacts to.
    /// </summary>
    public void Step(float dt, Vector3 poseVelocity)
    {
        if (!_live || dt <= 0f) return;
        int steps = Math.Clamp((int)MathF.Ceiling(dt / MaxSubstep), 1, 256);
        float h = dt / steps;
        for (int i = 0; i < steps; i++) _spring.Update(h, Vector3.Zero, poseVelocity);
        // At rest to the last digit: it must not hum around zero for ever.
        if (_spring.Value.LengthSquared() < 1e-8f && _spring.Velocity.LengthSquared() < 1e-6f) _spring.Reset(Vector3.Zero);
    }

    public void Clear()
    {
        if (_live) _spring.Reset(Vector3.Zero);
    }
}

