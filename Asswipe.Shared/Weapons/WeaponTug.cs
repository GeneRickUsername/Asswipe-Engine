using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Weapons;

/// <summary>
/// How a gun gives way in the hand when one of its parts is pulled: the part's springs pull the gun along, and a part that is at its end
/// takes the gun with it. Let go, the gun swings back, and is jolted when the part slams home.
/// </summary>
public static class WeaponTug
{
    /// <summary>How much of a shot's kick gets through: more with one hand on the gun, less with its butt in the shoulder.</summary>
    public static float Recoil(WeaponDefinitionPrototype? def, HeldPartComponent? held)
    {
        if (def?.Mechanism is not { } m) return 1f;
        bool both = m.Hold.AutoSupport || held is { Part: HeldPartComponent.Support };
        return (both ? 1f : m.Hold.OneHandRecoil) * (def.FindSocket(WeaponSocketKind.Shoulder) != null ? m.Hold.ShoulderedRecoil : 1f);
    }

    private const float Step = 1f / 240f;
    /// <summary>What counts as at rest (m and radians).</summary>
    private const float Rest = 0.0002f;

    /// <summary>The force (N) of a hand on a part, along the part's way: against its springs, and past its ends.</summary>
    public static float Force(WeaponMechanism m, in FirearmComponent f, in HeldPartComponent held)
    {
        if (held.Part == HeldPartComponent.Support) return Math.Clamp(held.Over * m.Hold.StopStiffness, -m.Hold.MostPull, m.Hold.MostPull);
        if (f.Mechanism is not { } s || held.Part < 0 || held.Part >= s.X.Length) return 0f;
        var hold = m.Hold;
        float force = Load(m, s, held.Part);
        // And those of what it takes along: a charging handle pulls the bolt.
        foreach (var link in m.Links)
            if (link.Kind == MechanismLinkKind.Push && m.IndexOf(link.Part) == held.Part && m.IndexOf(link.By) is >= 0 and var along && along != held.Part)
                force += Load(m, s, along) * link.Ratio;
        // A magazine comes off at the end of its way instead of holding on.
        bool comesOff = !m.HasCylinder && held.Part == m.IndexOf(m.Magazine) && held.Over > 0f;
        if (!comesOff) force += held.Over * hold.StopStiffness;
        return Math.Clamp(force, -hold.MostPull, hold.MostPull);
    }

    /// <summary>How hard a part's own spring pulls it home (N).</summary>
    private static float Load(WeaponMechanism m, MechanismState s, int part) =>
        s.X[part] <= Rest ? 0f : m.Parts[part].Spring * s.X[part] + m.Parts[part].Preload;

    /// <summary>The momentum of the sliding parts, in the gun's frame.</summary>
    public static Vector3 Momentum(WeaponMechanism m, MechanismState s)
    {
        var sum = Vector3.Zero;
        for (int i = 0; i < m.Parts.Count && i < s.V.Length; i++)
            if (m.Parts[i] is { Motion: MechanismMotion.Slide } part && part.Axis.LengthSquared() > 1e-8f) sum += Vector3.Normalize(part.Axis) * (part.Mass * s.V[i]);
        return sum;
    }

    /// <summary>Moves the gun on. <paramref name="force"/> acts at <paramref name="lever"/> from the grip, <paramref name="jolt"/> (kg m/s) at once.</summary>
    /// <returns>False when it is back where it belongs and nothing pulls on it.</returns>
    public static bool Run(ref WeaponTugComponent t, WeaponHold hold, Vector3 force, Vector3 lever, Vector3 jolt, float dt)
    {
        float mass = MathF.Max(0.1f, hold.Mass), inertia = MathF.Max(0.001f, hold.Inertia);
        t.Velocity += jolt / mass;
        t.Spin += Vector3.Cross(lever, jolt) / inertia;
        var torque = Vector3.Cross(lever, force);
        // Damping as a share of what would just stop it from swinging.
        float damp = 2f * hold.Damping * MathF.Sqrt(hold.Stiffness * mass), dampTurn = 2f * hold.Damping * MathF.Sqrt(hold.TurnStiffness * inertia);
        int steps = Math.Max(1, (int)MathF.Ceiling(dt / Step));
        float h = dt / steps;
        for (int i = 0; i < steps; i++)
        {
            t.Velocity += (force - t.Offset * hold.Stiffness - t.Velocity * damp) / mass * h;
            t.Offset += t.Velocity * h;
            t.Spin += (torque - t.Turn * hold.TurnStiffness - t.Spin * dampTurn) / inertia * h;
            t.Turn += t.Spin * h;
        }
        if (force != Vector3.Zero || t.Offset.Length() > Rest || t.Turn.Length() > Rest || t.Velocity.Length() > Rest * 10f || t.Spin.Length() > Rest * 10f) return true;
        (t.Offset, t.Velocity, t.Turn, t.Spin) = (Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero);
        return false;
    }

    public static Quaternion Rotation(in WeaponTugComponent t) =>
        t.Turn.Length() is > 1e-6f and var angle ? Quaternion.CreateFromAxisAngle(t.Turn / angle, angle) : Quaternion.Identity;
}
