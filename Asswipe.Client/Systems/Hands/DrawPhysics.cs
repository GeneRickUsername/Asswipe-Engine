using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Hands;

/// <summary>
/// Shared directional bore extraction and second-order spring follow-through for drawing weapons and tools
/// from scabbards, holsters, and belt loops. Used by both <see cref="AnimationHandsSystem"/> (Alt-click draws)
/// and <see cref="Asswipe.Client.Systems.Combat.HolsterSystem"/> (weapon-swap draws).
/// </summary>
public static class DrawPhysics
{
    /// <summary>
    /// Computes the exact extraction axis and travel distance for a stowed item.
    /// In weapon local space, +Z is the blade/barrel and -Z is the hilt/grip, so pulling a sword out of a
    /// scabbard always moves along local -Z of the stowed rotation (e.g. up-and-forward for a 127-deg hip scabbard,
    /// or up-over-shoulder for a back scabbard). Tools and compact belt-loop items lift straight up along <paramref name="up"/>.
    /// </summary>
    public static void ComputeBore(
        Quaternion stowedWorldRot,
        Vector3 up,
        CombatWeaponPrototype? weapon,
        out Vector3 drawAxis,
        out float drawLength,
        out bool isBlade)
    {
        isBlade = weapon != null && !weapon.IsRanged && weapon.Kind != WeaponKind.Unarmed && weapon.Reach >= 0.45f;
        if (isBlade)
        {
            var bore = Vector3.Transform(-Vector3.UnitZ, stowedWorldRot);
            drawAxis = bore.LengthSquared() > 1e-6f ? Vector3.Normalize(bore) : up;
            drawLength = Math.Clamp(weapon!.Reach * 0.39f, 0.36f, 0.62f);
            return;
        }
        drawAxis = up.LengthSquared() > 1e-6f ? Vector3.Normalize(up) : Vector3.UnitY;
        drawLength = weapon is { IsRanged: true } ? 0.28f : 0.26f;
    }

    /// <summary>Accelerating extraction curve: brief throat break-free friction then rapid pull to mouth exit.</summary>
    public static float BoreProgress(float u)
    {
        u = Math.Clamp(u, 0f, 1f);
        return MathF.Pow(u, 1.55f);
    }

    /// <summary>Fast ease-out curve for snappy hand reach onto the hilt.</summary>
    public static float FastReach(float u)
    {
        u = Math.Clamp(u, 0f, 1f);
        float inv = 1f - u;
        return 1f - inv * inv * inv;
    }

    /// <summary>
    /// Converts a rig-local hand target to cylindrical coordinates (theta, r, y) around the torso centerline
    /// and enforces a minimum radial clearance <paramref name="torsoRadius"/> within the waist-to-shoulder band
    /// so arms sweep around the ribcage instead of clipping through the torso.
    /// </summary>
    public static Vector3 AvoidTorsoCylindrical(
        Vector3 localPos,
        float torsoRadius = 0.23f,
        float minY = 0.78f,
        float maxY = 1.54f)
    {
        if (localPos.Y < minY - 0.12f || localPos.Y > maxY + 0.12f) return localPos;
        // Smooth vertical envelope so clearance blends gently at hips and shoulders.
        float band = 1f;
        if (localPos.Y < minY) band = Math.Clamp((localPos.Y - (minY - 0.12f)) / 0.12f, 0f, 1f);
        else if (localPos.Y > maxY) band = Math.Clamp(((maxY + 0.12f) - localPos.Y) / 0.12f, 0f, 1f);
        band = band * band * (3f - 2f * band);

        const float centerZ = 0.015f;
        float dx = localPos.X;
        float dz = localPos.Z - centerZ;
        float r = MathF.Sqrt(dx * dx + dz * dz);
        float minR = torsoRadius * band;
        if (r >= minR) return localPos;

        float theta = r > 1e-4f ? MathF.Atan2(dx, dz) : 0f; // default to front (+Z) if dead-center
        return new Vector3(MathF.Sin(theta) * minR, localPos.Y, centerZ + MathF.Cos(theta) * minR);
    }

    /// <summary>
    /// Interpolates between two rig-local hand positions in cylindrical coordinates around the torso, always
    /// sweeping around the front (+Z) rather than cutting straight through the ribcage.
    /// </summary>
    public static Vector3 BlendAroundTorso(
        Vector3 localFrom,
        Vector3 localTo,
        float u,
        float torsoRadius = 0.23f)
    {
        u = Math.Clamp(u, 0f, 1f);
        const float centerZ = 0.015f;
        float fx = localFrom.X, fz = localFrom.Z - centerZ;
        float tx = localTo.X, tz = localTo.Z - centerZ;
        float r0 = MathF.Sqrt(fx * fx + fz * fz);
        float r1 = MathF.Sqrt(tx * tx + tz * tz);
        float th0 = MathF.Atan2(fx, fz); // 0 = +Z (front), +/-pi = -Z (back)
        float th1 = MathF.Atan2(tx, tz);

        // Shortest angular delta in [-pi, pi] naturally sweeps across the front (+Z) for cross-body hip reaches.
        float dTh = th1 - th0;
        while (dTh > MathF.PI) dTh -= MathF.Tau;
        while (dTh < -MathF.PI) dTh += MathF.Tau;

        float th = th0 + dTh * u;
        float arcOut = MathF.Sin(u * MathF.PI) * MathF.Min(0.05f, MathF.Abs(dTh) * 0.03f);
        float r = float.Lerp(r0, r1, u) + arcOut;
        float y = float.Lerp(localFrom.Y, localTo.Y, u);
        var p = new Vector3(MathF.Sin(th) * r, y, centerZ + MathF.Cos(th) * r);
        return AvoidTorsoCylindrical(p, torsoRadius);
    }

    /// <summary>
    /// Evaluates the constrained hand position and rotation while a blade slides out of a scabbard.
    /// When deeply sheathed (<paramref name="s"/> near 0), the scabbard throat tightly locks the blade along
    /// <paramref name="localAxis"/>; as the tip approaches the mouth (<paramref name="s"/> -> 1), constriction
    /// relaxes smoothly so the wrist can lead outward around the torso while the scabbard pivots up to meet the pull.
    /// </summary>
    public static void ConstrainedBladeDrawPose(
        Vector3 localOrigin,
        Quaternion localHandRot,
        Vector3 localAxis,
        float drawLength,
        float s,
        bool isBlade,
        out Vector3 outLocalPos,
        out Quaternion outLocalRot,
        out float scabbardPitchRad)
    {
        s = Math.Clamp(s, 0f, 1f);
        // Constriction is 1.0 when fully sheathed and smoothly loosens as remaining blade depth shrinks to 0.
        float constrict = isBlade ? MathF.Pow(1f - s, 1.4f) : 0f;
        scabbardPitchRad = isBlade ? 0.26f * MathF.Sin(s * MathF.PI) : 0f;

        // As the scabbard tilts slightly upward/outward on its hanger during the pull, the effective bore rotates with it.
        Quaternion boreTilt = isBlade
            ? Quaternion.CreateFromAxisAngle(Vector3.UnitX, -scabbardPitchRad * 0.55f)
            : Quaternion.Identity;
        Vector3 activeAxis = Vector3.Normalize(Vector3.Transform(localAxis, boreTilt));

        // Base linear travel strictly along the throat line, plus gentle outward relief as constriction relaxes.
        Vector3 borePos = localOrigin + activeAxis * (drawLength * s);
        float reliefOut = isBlade ? (1f - constrict) * 0.045f * s : 0f;
        Vector3 outwardDir = new Vector3(localOrigin.X < 0f ? -1f : 1f, 0.25f, 0.35f);
        outwardDir = Vector3.Normalize(outwardDir);
        outLocalPos = AvoidTorsoCylindrical(borePos + outwardDir * reliefOut, torsoRadius: 0.225f);

        // Rotate hand with the dynamic scabbard tilt + subtle wrist lead as constriction loosens near mouth exit.
        float leadPitch = isBlade ? -(scabbardPitchRad * 0.55f + (1f - constrict) * 0.14f) : 0f;
        Quaternion rotDelta = Quaternion.CreateFromAxisAngle(Vector3.UnitX, leadPitch);
        outLocalRot = Quaternion.Normalize(Quaternion.Concatenate(rotDelta, localHandRot));
    }

    /// <summary>
    /// Computes the rig-local position for the off-hand (e.g. left hand) to grip and steady the scabbard mouth
    /// while the primary hand draws a blade, kept cleanly outside the torso cylinder.
    /// </summary>
    public static Vector3 ScabbardSteadyHandLocal(Vector3 scabbardOriginLocal, Vector3 boreAxisLocal, float s)
    {
        // Slightly below the mouth along the scabbard (-boreAxis) and pulled subtly back/down to counter the draw.
        Vector3 p = scabbardOriginLocal - boreAxisLocal * (0.09f + 0.025f * MathF.Sin(s * MathF.PI));
        p += new Vector3(0f, -0.02f * s, 0.025f);
        return AvoidTorsoCylindrical(p, torsoRadius: 0.235f);
    }

    /// <summary>
    /// Returns the dynamic scabbard pitch angle (radians) while a wearer is actively drawing or stowing a blade,
    /// so <see cref="Asswipe.Client.Systems.Combat.GarmentSystem"/> can pivot the scabbard on the hip in sync.
    /// </summary>
    public static float ActiveScabbardTiltRad(Entity wearer)
    {
        if (!SkeletonHierarchy.IsAlive(wearer)) return 0f;
        if (wearer.Has<Asswipe.Shared.Components.Hands.HandReachComponent>())
        {
            var r = wearer.Get<Asswipe.Shared.Components.Hands.HandReachComponent>();
            if (r.DrawingOut && r.DrawIsBlade)
            {
                float s = BoreProgress(Math.Clamp(r.Progress / 0.62f, 0f, 1f));
                return 0.26f * MathF.Sin(s * MathF.PI);
            }
        }
        if (wearer.Has<Asswipe.Shared.Components.Combat.CombatActionComponent>())
        {
            var a = wearer.Get<Asswipe.Shared.Components.Combat.CombatActionComponent>();
            if (a.State == Asswipe.Shared.Components.Combat.CombatActionState.Swapping && a.StateLength > 0f)
            {
                float t = Math.Clamp(a.StateTime / a.StateLength, 0f, 1f);
                return 0.26f * MathF.Sin(t * MathF.PI);
            }
        }
        if (wearer.Has<Asswipe.Shared.Components.Combat.CombatStyleComponent>())
        {
            var cs = wearer.Get<Asswipe.Shared.Components.Combat.CombatStyleComponent>();
            if (cs.ActiveTechnique is Asswipe.Shared.Combat.CombatTechniqueKind.DrawWeapon or Asswipe.Shared.Combat.CombatTechniqueKind.StowWeapon)
                return 0.28f * MathF.Sin(Math.Clamp(cs.TechniquePhase, 0f, 1f) * MathF.PI);
        }
        return 0f;
    }

    /// <summary>
    /// Returns 0..1 Eastern Iaido <i>Saya-biki</i> scabbard counter-pull intensity during Nukitsuke draw-cut or Noto sheathing
    /// so <see cref="Asswipe.Client.Systems.Combat.ScabbardPhysicsSystem"/> pulls &amp; levels the scabbard in sync with the off-hand.
    /// </summary>
    public static float ActiveIaidoSayaBiki(Entity wearer)
    {
        if (!SkeletonHierarchy.IsAlive(wearer) || !wearer.Has<Asswipe.Shared.Components.Combat.CombatStyleComponent>()) return 0f;
        var cs = wearer.Get<Asswipe.Shared.Components.Combat.CombatStyleComponent>();
        if (cs.ActiveTechnique == Asswipe.Shared.Combat.CombatTechniqueKind.Nukitsuke)
            return MathF.Sin(Math.Clamp(cs.TechniquePhase, 0f, 1f) * MathF.PI);
        if (cs.ActiveTechnique == Asswipe.Shared.Combat.CombatTechniqueKind.StowWeapon
            && cs.DrawStyle == Asswipe.Shared.Combat.WeaponDrawStyle.IaidoNukitsuke)
            return 0.65f * MathF.Sin(Math.Clamp(cs.TechniquePhase, 0f, 1f) * MathF.PI);
        return 0f;
    }

    /// <summary>
    /// Rig-local second-order spring for post-mouth whip and damped settle.
    /// Carries real linear exit speed and angular wrist momentum so blades whip cleanly into ready stance
    /// with mass-scaled inertia instead of stopping dead at a waypoint.
    /// </summary>
    public struct DrawSpringState
    {
        public bool Active;
        public string HandBone;
        public SecondOrderDynamics PosSpring;
        public Vector3 AngOffset;   // axis-angle vector (rad) in rig-local space
        public Vector3 AngVel;      // angular velocity (rad/s) in rig-local space
        public float FreqHz;
        public float DampingRatio;
        public float SettleTime;
        public float MaxSettleTime;
        private Vector3 _prevVel;

        public void BeginWhip(
            string handBone,
            Vector3 localPos,
            Quaternion currentLocalRot,
            Quaternion targetLocalRot,
            Vector3 localExitVel,
            Vector3 localAngKick,
            float massKg)
        {
            Active = true;
            HandBone = handBone;
            // Heavier blades have lower natural frequency and slightly more visible follow-through.
            FreqHz = Math.Clamp(5.8f * MathF.Sqrt(1.25f / MathF.Max(0.25f, massKg)), 3.6f, 7.2f);
            DampingRatio = 0.56f;
            SettleTime = 0f;
            MaxSettleTime = 0.38f;

            PosSpring = new SecondOrderDynamics(FreqHz, DampingRatio, 0.22f, localPos);
            PosSpring.Kick(localExitVel);
            _prevVel = localExitVel;

            // Seed angular offset from the exact rotation delta at mouth exit so there is zero snap!
            Quaternion delta = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(targetLocalRot), currentLocalRot));
            if (delta.W < 0f) delta = new Quaternion(-delta.X, -delta.Y, -delta.Z, -delta.W);
            AngOffset = ToAxisAngle(delta);
            AngVel = localAngKick;
        }

        public void Step(
            float dt,
            Vector3 targetLocalPos,
            Quaternion targetLocalRot,
            out Vector3 outLocalPos,
            out Quaternion outLocalRot)
        {
            dt = Math.Clamp(dt, 1e-4f, 0.033f);
            SettleTime += dt;

            outLocalPos = PosSpring.Update(dt, targetLocalPos);
            Vector3 vel = PosSpring.Velocity;
            Vector3 accel = (vel - _prevVel) / dt;
            _prevVel = vel;

            // Damped angular spring + subtle tip-lag torque from hand acceleration (David Rosen follow-through).
            float w = 2f * MathF.PI * (FreqHz * 1.05f);
            float k = w * w;
            float c = 2f * (DampingRatio * 1.05f) * w;

            // Tangential lag: accelerating up/forward lags wrist pitch slightly back, then whips forward on decel.
            Vector3 lagTorque = new Vector3(
                Math.Clamp(-accel.Y * 0.14f + accel.Z * 0.09f, -14f, 14f),
                Math.Clamp(accel.X * 0.12f, -12f, 12f),
                Math.Clamp(-accel.X * 0.08f, -10f, 10f));

            Vector3 angAcc = -k * AngOffset - c * AngVel + lagTorque;
            AngVel += angAcc * dt;
            AngOffset += AngVel * dt;

            // Clamp extreme angles for safety.
            float angMag = AngOffset.Length();
            if (angMag > 2.4f) AngOffset *= 2.4f / angMag;

            Quaternion offsetQ = FromAxisAngle(AngOffset);
            outLocalRot = Quaternion.Normalize(Quaternion.Concatenate(offsetQ, targetLocalRot));

            if (SettleTime >= MaxSettleTime ||
                ((outLocalPos - targetLocalPos).LengthSquared() < 0.000025f &&
                 vel.LengthSquared() < 0.0004f &&
                 AngOffset.LengthSquared() < 0.0002f &&
                 AngVel.LengthSquared() < 0.01f))
            {
                Active = false;
            }
        }

        private static Vector3 ToAxisAngle(Quaternion q)
        {
            q = Quaternion.Normalize(q);
            float sinHalf = MathF.Sqrt(MathF.Max(0f, q.X * q.X + q.Y * q.Y + q.Z * q.Z));
            if (sinHalf < 1e-5f) return Vector3.Zero;
            float angle = 2f * MathF.Atan2(sinHalf, Math.Clamp(q.W, -1f, 1f));
            return new Vector3(q.X, q.Y, q.Z) * (angle / sinHalf);
        }

        private static Quaternion FromAxisAngle(Vector3 axisAngle)
        {
            float angle = axisAngle.Length();
            if (angle < 1e-5f) return Quaternion.Identity;
            return Quaternion.CreateFromAxisAngle(axisAngle / angle, angle);
        }
    }
}
