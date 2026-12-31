using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Physics;
using Silk.NET.Maths;

namespace Asswipe.Systems.Physics;

/// <summary>
/// Lightweight Jakobsen (Hitman: Codename 47) / David Rosen (Gibbon) Verlet point-stick ragdoll for crowd/distant LOD.
/// Simulates particles directly at anatomical bone joint heads (zero BoneFromColliderPose drift), enforces a rigid torso
/// tetrahedral cage, 1-axis knee/elbow hinge anti-hyperextension, minimum-distance anti-fold constraints, and
/// momentum-conserving active muscle pull.
/// </summary>
public sealed class VerletRagdoll
{
    public struct Particle
    {
        public Vector3 Pos;
        public Vector3 PrevPos;
        public float InvMass;
        public float Radius;
        public int Parent;
        public int PrimaryChild;
        public int SideA;
        public int SideB;
        /// <summary>Unit direction along the bone/link at rest/init (world frame).</summary>
        public Vector3 RefDir;
        /// <summary>Unit side axis orthogonal to RefDir at init (world frame).</summary>
        public Vector3 RefSide;
        /// <summary>Bone world rotation at init (world frame).</summary>
        public Quaternion RefBoneRot;
        /// <summary>Collider offset in bone local space (for promoting back to Bepu bodies cleanly).</summary>
        public Vector3 ColliderOffsetLocal;
        public Quaternion ColliderRotLocal;
    }

    public readonly struct Stick
    {
        public readonly int A;
        public readonly int B;
        public readonly float RestLength;
        public readonly float Stiffness;
        public readonly bool MinOnly;

        public Stick(int a, int b, float restLength, float stiffness, bool minOnly = false)
        {
            A = a;
            B = b;
            RestLength = restLength;
            Stiffness = stiffness;
            MinOnly = minOnly;
        }
    }

    /// <summary>Hinge triplet (Parent -> Joint -> Child) with preferred bend sign relative to torso forward.</summary>
    public readonly struct HingeTriplet
    {
        public readonly int Parent;
        public readonly int Joint;
        public readonly int Child;
        /// <summary>+1 = bends toward torso back (knees), -1 = bends toward torso front (elbows).</summary>
        public readonly float BendSign;

        public HingeTriplet(int parent, int joint, int child, float bendSign)
        {
            Parent = parent;
            Joint = joint;
            Child = child;
            BendSign = bendSign;
        }
    }

    public Vector3D<double> Origin;
    public readonly Particle[] Particles;
    public readonly Stick[] Sticks;
    public readonly HingeTriplet[] Hinges;
    public readonly Vector3[] AnimTargets;
    public readonly int RootSlot;

    // Key anatomical indices for torso orientation tracking.
    private readonly int _spineSlot = -1;
    private readonly int _chestSlot = -1;
    private readonly int _shoulderL = -1;
    private readonly int _shoulderR = -1;
    private readonly int _thighL = -1;
    private readonly int _thighR = -1;
    private readonly Vector3 _refTorsoUp = Vector3.UnitY;
    private readonly Vector3 _refTorsoRight = Vector3.UnitX;

    // Cached ground + optional wall plane (refreshed periodically).
    public Vector3 GroundPoint;
    public Vector3 GroundNormal = Vector3.UnitY;
    public bool HasGround;
    public Vector3 WallPoint;
    public Vector3 WallNormal;
    public bool HasWall;
    public Vector3D<double> LastGroundProbeRoot;
    public int GroundProbeCooldown;

    public float StillTime;
    public bool Asleep;
    public float LastDt = 1f / 60f;

    public VerletRagdoll(
        List<RagdollSystem.BodySlot> slots,
        int rootSlot,
        Vector3D<double>[]? initialBoneHeads = null,
        Quaternion[]? initialBoneRots = null,
        Vector3[]? initialVelocities = null)
    {
        RootSlot = rootSlot >= 0 && rootSlot < slots.Count ? rootSlot : 0;
        int n = slots.Count;
        Particles = new Particle[n];
        AnimTargets = new Vector3[n];

        bool hasHandoff = initialBoneHeads != null && initialBoneHeads.Length == n;

        static Vector3D<double> AnimBoneHead(RagdollSystem.BodySlot s)
        {
            BoneColliderMath.BoneFromColliderPose(s.Animated, s.Def, out var head, out _);
            return head;
        }

        Origin = n > 0
            ? (hasHandoff ? initialBoneHeads![RootSlot] : AnimBoneHead(slots[RootSlot]))
            : Vector3D<double>.Zero;

        int shinL = -1, shinR = -1, footL = -1, footR = -1;
        int forearmL = -1, forearmR = -1, handL = -1, handR = -1;

        for (int i = 0; i < n; i++)
        {
            string name = slots[i].Def.Bone ?? string.Empty;
            if (name == "spine") _spineSlot = i;
            else if (name == "chest") _chestSlot = i;
            else if (name == "upper_arm.L") _shoulderL = i;
            else if (name == "upper_arm.R") _shoulderR = i;
            else if (name == "forearm.L") forearmL = i;
            else if (name == "forearm.R") forearmR = i;
            else if (name == "hand.L") handL = i;
            else if (name == "hand.R") handR = i;
            else if (name == "thigh.L") _thighL = i;
            else if (name == "thigh.R") _thighR = i;
            else if (name == "shin.L") shinL = i;
            else if (name == "shin.R") shinR = i;
            else if (name == "foot.L") footL = i;
            else if (name == "foot.R") footR = i;
        }

        float initDt = LastDt;
        for (int i = 0; i < n; i++)
        {
            var s = slots[i];
            BoneColliderMath.BoneFromColliderPose(s.Animated, s.Def, out var animHead, out var animBoneRot);
            Vector3D<double> worldHead = hasHandoff ? initialBoneHeads![i] : animHead;
            Quaternion worldBoneRot = (initialBoneRots != null && initialBoneRots.Length == n)
                ? initialBoneRots[i]
                : animBoneRot;
            Vector3 vel = (initialVelocities != null && initialVelocities.Length == n)
                ? initialVelocities[i]
                : Vector3.Zero;

            Vector3 p = (worldHead - Origin).ToFloat();
            float r = Math.Clamp(s.Def.Radius > 0f ? s.Def.Radius : 0.08f, 0.04f, 0.20f);
            Particles[i] = new Particle
            {
                Pos = p,
                PrevPos = p - vel * initDt,
                InvMass = 1f / MathF.Max(0.2f, s.Mass),
                Radius = r,
                Parent = s.Parent,
                PrimaryChild = -1,
                SideA = -1,
                SideB = -1,
                RefDir = Vector3.UnitY,
                RefSide = Vector3.UnitX,
                RefBoneRot = worldBoneRot.LengthSquared() > 1e-8f ? Quaternion.Normalize(worldBoneRot) : Quaternion.Identity,
                ColliderOffsetLocal = s.Def.Offset,
                ColliderRotLocal = s.Def.Rotation.LengthSquared() > 1e-12f ? Quaternion.Normalize(s.Def.Rotation) : Quaternion.Identity
            };
            AnimTargets[i] = (animHead - Origin).ToFloat();
        }

        // Assign anatomically meaningful primary children (torso chain first, never leg/arm driving torso).
        for (int i = 0; i < n; i++)
        {
            int p = Particles[i].Parent;
            if (p < 0 || p >= n) continue;
            string childName = slots[i].Def.Bone ?? string.Empty;
            string parentName = slots[p].Def.Bone ?? string.Empty;

            bool preferred = (parentName == "hips" && (childName == "spine" || childName == "chest"))
                || (parentName == "spine" && childName == "chest")
                || (parentName == "chest" && (childName == "neck" || childName == "head"))
                || (parentName == "neck" && childName == "head");

            if (preferred || Particles[p].PrimaryChild < 0)
                Particles[p].PrimaryChild = i;
        }

        // Twist-locking side pairs.
        int torsoSideA = _shoulderL >= 0 ? _shoulderL : _thighL;
        int torsoSideB = _shoulderR >= 0 ? _shoulderR : _thighR;
        for (int i = 0; i < n; i++)
        {
            string name = slots[i].Def.Bone ?? string.Empty;
            if ((name == "hips" || name.StartsWith("thigh") || name.StartsWith("shin") || name.StartsWith("foot"))
                && _thighL >= 0 && _thighR >= 0)
            {
                Particles[i].SideA = _thighL;
                Particles[i].SideB = _thighR;
            }
            else if (torsoSideA >= 0 && torsoSideB >= 0)
            {
                Particles[i].SideA = torsoSideA;
                Particles[i].SideB = torsoSideB;
            }
        }

        var sticks = new List<Stick>(n * 3);
        var seenPairs = new HashSet<long>();
        void AddStick(int a, int b, float restLen, float stiffness, bool minOnly = false)
        {
            if (a < 0 || b < 0 || a == b || a >= n || b >= n || restLen <= 1e-3f) return;
            int lo = Math.Min(a, b), hi = Math.Max(a, b);
            long key = ((long)lo << 32) | (uint)hi;
            if (!minOnly && !seenPairs.Add(key)) return;
            sticks.Add(new Stick(a, b, restLen, stiffness, minOnly));
        }

        // 1. Exact anatomical bone-head to bone-head structural sticks.
        for (int i = 0; i < n; i++)
        {
            int p = Particles[i].Parent;
            if (p >= 0 && p < n)
                AddStick(p, i, Vector3.Distance(AnimTargets[p], AnimTargets[i]), 1.0f);
        }

        // 2. Rigid torso & pelvis tetrahedral cage.
        int upperTrunk = _chestSlot >= 0 ? _chestSlot : _spineSlot;
        if (upperTrunk >= 0 && upperTrunk != RootSlot)
            AddStick(RootSlot, upperTrunk, Vector3.Distance(AnimTargets[RootSlot], AnimTargets[upperTrunk]), 0.94f);
        if (_shoulderL >= 0 && _shoulderR >= 0)
        {
            AddStick(_shoulderL, _shoulderR, Vector3.Distance(AnimTargets[_shoulderL], AnimTargets[_shoulderR]), 0.94f);
            AddStick(RootSlot, _shoulderL, Vector3.Distance(AnimTargets[RootSlot], AnimTargets[_shoulderL]), 0.88f);
            AddStick(RootSlot, _shoulderR, Vector3.Distance(AnimTargets[RootSlot], AnimTargets[_shoulderR]), 0.88f);
            if (upperTrunk >= 0)
            {
                AddStick(upperTrunk, _shoulderL, Vector3.Distance(AnimTargets[upperTrunk], AnimTargets[_shoulderL]), 0.92f);
                AddStick(upperTrunk, _shoulderR, Vector3.Distance(AnimTargets[upperTrunk], AnimTargets[_shoulderR]), 0.92f);
            }
        }
        if (_thighL >= 0 && _thighR >= 0)
        {
            AddStick(_thighL, _thighR, Vector3.Distance(AnimTargets[_thighL], AnimTargets[_thighR]), 0.94f);
            if (upperTrunk >= 0)
            {
                AddStick(upperTrunk, _thighL, Vector3.Distance(AnimTargets[upperTrunk], AnimTargets[_thighL]), 0.84f);
                AddStick(upperTrunk, _thighR, Vector3.Distance(AnimTargets[upperTrunk], AnimTargets[_thighR]), 0.84f);
            }
        }

        // 3. Minimum-distance anti-fold constraints for grandparent <-> child (knees, elbows, neck).
        for (int i = 0; i < n; i++)
        {
            int p = Particles[i].Parent;
            if (p < 0 || p >= n) continue;
            int gp = Particles[p].Parent;
            if (gp < 0 || gp >= n) continue;
            float restLen = Vector3.Distance(AnimTargets[gp], AnimTargets[i]);
            if (restLen > 0.08f)
                AddStick(gp, i, restLen * 0.52f, 0.78f, minOnly: true);
        }

        Sticks = sticks.ToArray();

        // 4. Anatomical 1-axis hinge triplets (knees bend backward, elbows bend forward).
        var hinges = new List<HingeTriplet>(4);
        if (_thighL >= 0 && shinL >= 0 && footL >= 0) hinges.Add(new HingeTriplet(_thighL, shinL, footL, +1f));
        if (_thighR >= 0 && shinR >= 0 && footR >= 0) hinges.Add(new HingeTriplet(_thighR, shinR, footR, +1f));
        if (_shoulderL >= 0 && forearmL >= 0 && handL >= 0) hinges.Add(new HingeTriplet(_shoulderL, forearmL, handL, -1f));
        if (_shoulderR >= 0 && forearmR >= 0 && handR >= 0) hinges.Add(new HingeTriplet(_shoulderR, forearmR, handR, -1f));
        Hinges = hinges.ToArray();

        // Store reference 3-axis frames for bone orientation reconstruction.
        for (int i = 0; i < n; i++)
        {
            ref var pt = ref Particles[i];
            Vector3 d = ComputePrimaryDir(i);
            pt.RefDir = d.LengthSquared() > 1e-6f ? Vector3.Normalize(d) : Vector3.UnitY;
            pt.RefSide = ComputeOrthoSide(i, pt.RefDir);
        }

        ComputeTorsoBasis(AnimTargets, out _refTorsoUp, out _refTorsoRight);
    }

    public Vector3D<double> RootWorldPosition =>
        Particles.Length > 0 ? Origin + Particles[RootSlot].Pos.ToDouble() : Origin;

    public Vector3 RootVelocity
    {
        get
        {
            if (Particles.Length == 0 || LastDt <= 1e-5f) return Vector3.Zero;
            ref readonly var r = ref Particles[RootSlot];
            return (r.Pos - r.PrevPos) / LastDt;
        }
    }

    public Vector3 GetSlotVelocity(int slot)
    {
        if (slot < 0 || slot >= Particles.Length || LastDt <= 1e-5f) return Vector3.Zero;
        ref readonly var p = ref Particles[slot];
        return (p.Pos - p.PrevPos) / LastDt;
    }

    /// <summary>Mass-weighted Center of Mass (world) and whole-body linear velocity of all Verlet particles.</summary>
    public bool TryGetCenterOfMass(out Vector3D<double> worldCenter, out Vector3 velocity, out float totalMass)
    {
        worldCenter = default;
        velocity = Vector3.Zero;
        totalMass = 0f;
        if (Particles.Length == 0 || LastDt <= 1e-5f) return false;
        Vector3 localCom = Vector3.Zero;
        Vector3 velSum = Vector3.Zero;
        float invDt = 1f / LastDt;
        for (int i = 0; i < Particles.Length; i++)
        {
            ref readonly var p = ref Particles[i];
            float m = p.InvMass > 1e-5f ? 1f / p.InvMass : 0f;
            if (m <= 0f) continue;
            localCom += p.Pos * m;
            velSum += ((p.Pos - p.PrevPos) * invDt) * m;
            totalMass += m;
        }
        if (totalMass <= 1e-5f) return false;
        localCom /= totalMass;
        velocity = velSum / totalMass;
        worldCenter = Origin + localCom.ToDouble();
        return true;
    }

    public void SetVelocity(Vector3 linear, Vector3 angular = default)
    {
        if (Particles.Length == 0) return;
        float dt = MathF.Max(1f / 120f, LastDt);
        bool hasSpin = angular.LengthSquared() > 1e-4f;
        Vector3 com = Vector3.Zero;
        if (hasSpin)
        {
            float totalMass = 0f;
            for (int i = 0; i < Particles.Length; i++)
            {
                float m = Particles[i].InvMass > 1e-5f ? 1f / Particles[i].InvMass : 0f;
                com += Particles[i].Pos * m;
                totalMass += m;
            }
            if (totalMass > 1e-5f) com /= totalMass;
        }
        for (int i = 0; i < Particles.Length; i++)
        {
            Vector3 v = linear;
            if (hasSpin) v += Vector3.Cross(angular, Particles[i].Pos - com);
            Particles[i].PrevPos = Particles[i].Pos - v * dt;
        }
        Asleep = false;
        StillTime = 0f;
    }

    public void ApplyImpulse(int slot, Vector3 impulse)
    {
        if (slot < 0 || slot >= Particles.Length) return;
        if (!float.IsFinite(impulse.X) || !float.IsFinite(impulse.Y) || !float.IsFinite(impulse.Z)) return;
        float dt = MathF.Max(1f / 120f, LastDt);
        Vector3 dv = impulse * Particles[slot].InvMass;
        float dvSq = dv.LengthSquared();
        if (dvSq > 25f * 25f) dv *= 25f / MathF.Sqrt(dvSq);
        Particles[slot].PrevPos -= dv * dt;
        Asleep = false;
        StillTime = 0f;
    }

    /// <summary>Captures the latest animated bone-head target positions in local origin space (main thread).</summary>
    public void CaptureAnimatedTargets(List<RagdollSystem.BodySlot> slots)
    {
        int n = Math.Min(slots.Count, AnimTargets.Length);
        for (int i = 0; i < n; i++)
        {
            BoneColliderMath.BoneFromColliderPose(slots[i].Animated, slots[i].Def, out var head, out _);
            AnimTargets[i] = (head - Origin).ToFloat();
        }
    }

    /// <summary>
    /// Advances the Verlet point-stick simulation by <paramref name="dt"/> (thread-safe, runs in Parallel.For).
    /// </summary>
    public void Step(float dt, Vector3 gravity, float muscle, float balance = 0f, float poseMatch = 0f)
    {
        bool activeDrive = muscle > 0.01f || balance > 0.01f || poseMatch > 0.01f;
        if (Asleep && !activeDrive) return;
        dt = Math.Clamp(dt, 1f / 240f, 1f / 30f);
        LastDt = dt;
        float dt2 = dt * dt;
        const float AirDamping = 0.988f;
        const float GroundFriction = 0.55f;
        int n = Particles.Length;

        // 1. Verlet integration (with NaN & extreme-displacement guard)
        Vector3 rootGuard = Particles.Length > 0 && float.IsFinite(Particles[RootSlot].Pos.X) ? Particles[RootSlot].Pos : Vector3.Zero;
        for (int i = 0; i < n; i++)
        {
            ref var p = ref Particles[i];
            if (!float.IsFinite(p.Pos.X) || !float.IsFinite(p.Pos.Y) || !float.IsFinite(p.Pos.Z)
                || !float.IsFinite(p.PrevPos.X) || !float.IsFinite(p.PrevPos.Y) || !float.IsFinite(p.PrevPos.Z))
            {
                p.Pos = rootGuard;
                p.PrevPos = rootGuard;
            }
            Vector3 vel = (p.Pos - p.PrevPos) * AirDamping;
            float v2 = vel.LengthSquared();
            if (v2 > 4f) vel *= 2f / MathF.Sqrt(v2);
            p.PrevPos = p.Pos;
            p.Pos += vel + gravity * dt2;
        }

        // 2. Momentum-conserving Gibbon-style active muscle pull (writhing/kicking) + optional upright balance/pose match
        if (muscle > 0.01f && n > 1)
        {
            ComputeTorsoBasis(AnimTargets, out var animUp, out var animRight);
            ComputeCurrentTorsoBasis(out var curUp, out var curRight);
            Quaternion animToCur = FromTwoAxes(animUp, animRight, curUp, curRight);

            float pull = Math.Clamp(muscle * dt * 8f, 0f, 0.25f);
            Vector3 rootPos = Particles[RootSlot].Pos;
            Vector3 animRoot = AnimTargets[RootSlot];

            // Active ragdoll crowd LOD: gentle upright balance + root pose match so distant active ragdolls stand/stumble naturally.
            if (poseMatch > 0.01f)
            {
                Vector3 rootErr = animRoot - rootPos;
                if (rootErr.LengthSquared() < 2.25f)
                {
                    float matchPull = Math.Clamp(poseMatch * muscle * dt * 9f, 0f, 0.30f);
                    Vector3 shift = rootErr * matchPull;
                    for (int i = 0; i < n; i++)
                    {
                        Particles[i].Pos += shift;
                        Particles[i].PrevPos += shift * 0.7f;
                    }
                    rootPos = Particles[RootSlot].Pos;
                }
            }
            if (balance > 0.01f)
            {
                int upper = _chestSlot >= 0 ? _chestSlot : _spineSlot;
                if (upper >= 0 && upper != RootSlot)
                {
                    Vector3 upDir = gravity.LengthSquared() > 1e-4f ? Vector3.Normalize(-gravity) : Vector3.UnitY;
                    Vector3 curTrunk = Particles[upper].Pos - rootPos;
                    float trunkLen = curTrunk.Length();
                    if (trunkLen > 0.05f)
                    {
                        Vector3 wantPos = rootPos + upDir * trunkLen;
                        Vector3 upCorr = (wantPos - Particles[upper].Pos) * Math.Clamp(balance * muscle * dt * 6f, 0f, 0.22f);
                        Particles[upper].Pos += upCorr;
                        Particles[upper].PrevPos += upCorr * 0.6f;
                    }
                }
            }

            Vector3 weightedShift = Vector3.Zero;
            float totalMass = 0f;
            for (int i = 0; i < n; i++)
            {
                Vector3 target = rootPos + Vector3.Transform(AnimTargets[i] - animRoot, animToCur);
                Vector3 disp = (target - Particles[i].Pos) * pull;
                float m = Particles[i].InvMass > 1e-5f ? 1f / Particles[i].InvMass : 1f;
                weightedShift += disp * m;
                totalMass += m;
            }
            Vector3 comCorrection = totalMass > 1e-5f ? weightedShift / totalMass : Vector3.Zero;

            for (int i = 0; i < n; i++)
            {
                Vector3 target = rootPos + Vector3.Transform(AnimTargets[i] - animRoot, animToCur);
                Vector3 disp = (target - Particles[i].Pos) * pull - comCorrection;
                Particles[i].Pos += disp;
                Particles[i].PrevPos += disp * 0.85f;
            }
            Asleep = false;
            StillTime = 0f;
        }

        // Compute torso forward vector once for knee/elbow hinge anti-hyperextension.
        ComputeCurrentTorsoBasis(out var torsoUp, out var torsoRight);
        Vector3 torsoForward = Vector3.Cross(torsoRight, torsoUp);
        if (torsoForward.LengthSquared() > 1e-6f) torsoForward = Vector3.Normalize(torsoForward);

        // 3. Constraint relaxation + hinge anti-hyperextension + ground/wall collision
        int iterations = muscle > 0.01f ? 5 : 4;
        for (int iter = 0; iter < iterations; iter++)
        {
            for (int s = 0; s < Sticks.Length; s++)
            {
                ref readonly var st = ref Sticks[s];
                ref var a = ref Particles[st.A];
                ref var b = ref Particles[st.B];
                Vector3 delta = b.Pos - a.Pos;
                float len2 = delta.LengthSquared();
                if (len2 < 1e-8f) continue;
                float len = MathF.Sqrt(len2);
                if (st.MinOnly && len >= st.RestLength) continue;
                float invMassSum = a.InvMass + b.InvMass;
                if (invMassSum <= 0f) continue;
                float diff = (len - st.RestLength) / (len * invMassSum) * st.Stiffness;
                Vector3 corr = delta * diff;
                a.Pos += corr * a.InvMass;
                b.Pos -= corr * b.InvMass;
            }

            // Enforce 1-axis knee/elbow hinge polarity (stop backward hyperextension)
            if (torsoForward.LengthSquared() > 0.5f)
            {
                for (int h = 0; h < Hinges.Length; h++)
                {
                    ref readonly var hg = ref Hinges[h];
                    Vector3 mid = (Particles[hg.Parent].Pos + Particles[hg.Child].Pos) * 0.5f;
                    Vector3 bend = Particles[hg.Joint].Pos - mid;
                    // Knees (BendSign > 0) should sit in front of the thigh-foot chord (bend along +torsoForward);
                    // Elbows (BendSign < 0) should sit behind the shoulder-hand chord (bend along -torsoForward).
                    float wrong = -Vector3.Dot(bend, torsoForward) * hg.BendSign;
                    if (wrong > 0.02f)
                    {
                        Vector3 fix = torsoForward * (wrong * hg.BendSign * 0.35f);
                        Particles[hg.Joint].Pos += fix;
                        Particles[hg.Child].Pos -= fix * 0.5f;
                    }
                }
            }

            if (HasGround)
            {
                for (int i = 0; i < n; i++)
                {
                    ref var p = ref Particles[i];
                    float d = Vector3.Dot(p.Pos - GroundPoint, GroundNormal);
                    if (d < p.Radius)
                    {
                        p.Pos += GroundNormal * (p.Radius - d);
                        if (iter == iterations - 1)
                        {
                            Vector3 disp = p.Pos - p.PrevPos;
                            float vn = Vector3.Dot(disp, GroundNormal);
                            Vector3 vt = disp - GroundNormal * vn;
                            float fric = (!activeDrive && vt.LengthSquared() < 0.000016f) ? 0.15f : GroundFriction;
                            p.PrevPos = p.Pos - vt * fric;
                        }
                    }
                }
            }

            if (HasWall)
            {
                for (int i = 0; i < n; i++)
                {
                    ref var p = ref Particles[i];
                    float dw = Vector3.Dot(p.Pos - WallPoint, WallNormal);
                    if (dw < p.Radius)
                        p.Pos += WallNormal * (p.Radius - dw);
                }
            }
        }

        // Anti-stretch safety clamp: no particle may drift more than 2.5 m from RootSlot.
        if (n > 1)
        {
            Vector3 rp = Particles[RootSlot].Pos;
            for (int i = 0; i < n; i++)
            {
                if (i == RootSlot) continue;
                Vector3 rel = Particles[i].Pos - rp;
                float d2 = rel.LengthSquared();
                if (!float.IsFinite(d2)) { Particles[i].Pos = rp; Particles[i].PrevPos = rp; }
                else if (d2 > 2.5f * 2.5f)
                {
                    Particles[i].Pos = rp + rel * (2.5f / MathF.Sqrt(d2));
                    Particles[i].PrevPos = Particles[i].Pos;
                }
            }
        }

        // 4. Sleep check when limp & still (generous enough to ignore sub-mm constraint jitter)
        if (!activeDrive)
        {
            float maxDisp2 = 0f;
            for (int i = 0; i < n; i++)
            {
                float d2 = (Particles[i].Pos - Particles[i].PrevPos).LengthSquared();
                if (d2 > maxDisp2) maxDisp2 = d2;
            }
            float speedSq = maxDisp2 / MathF.Max(1e-6f, dt2);
            if (speedSq < 0.045f)
            {
                StillTime += dt;
                if (StillTime >= 0.35f)
                {
                    Asleep = true;
                    for (int i = 0; i < n; i++) Particles[i].PrevPos = Particles[i].Pos;
                }
            }
            else StillTime = 0f;
        }
    }

    /// <summary>Reconstructs the exact world bone head and twist-stabilized bone rotation for <paramref name="slot"/>.</summary>
    public bool TryGetBonePose(int slot, out Vector3D<double> boneHead, out Quaternion boneRotation)
    {
        if (slot < 0 || slot >= Particles.Length)
        {
            boneHead = default;
            boneRotation = Quaternion.Identity;
            return false;
        }
        ref readonly var p = ref Particles[slot];
        boneHead = Origin + p.Pos.ToDouble();
        Vector3 dir = ComputePrimaryDir(slot);
        if (dir.LengthSquared() > 1e-6f)
        {
            dir = Vector3.Normalize(dir);
            Vector3 side = ComputeOrthoSide(slot, dir);
            Quaternion delta = FromTwoAxes(p.RefDir, p.RefSide, dir, side);
            boneRotation = Quaternion.Normalize(Quaternion.Concatenate(p.RefBoneRot, delta));
        }
        else
        {
            boneRotation = p.RefBoneRot;
        }
        return true;
    }

    /// <summary>Reconstructs the world collider pose for promoting back to a Bepu rigid body.</summary>
    public bool TryGetColliderPose(int slot, out Vector3D<double> center, out Quaternion rotation)
    {
        if (!TryGetBonePose(slot, out var head, out var boneRot))
        {
            center = default;
            rotation = Quaternion.Identity;
            return false;
        }
        ref readonly var p = ref Particles[slot];
        center = head + Vector3.Transform(p.ColliderOffsetLocal, boneRot).ToDouble();
        rotation = Quaternion.Normalize(Quaternion.Concatenate(p.ColliderRotLocal, boneRot));
        return true;
    }

    private Vector3 ComputePrimaryDir(int slot)
    {
        ref readonly var p = ref Particles[slot];
        if (p.PrimaryChild >= 0) return Particles[p.PrimaryChild].Pos - p.Pos;
        if (p.Parent >= 0) return p.Pos - Particles[p.Parent].Pos;
        return Vector3.UnitY;
    }

    private Vector3 ComputeOrthoSide(int slot, Vector3 dir)
    {
        ref readonly var p = ref Particles[slot];
        Vector3 raw = Vector3.UnitX;
        if (p.SideA >= 0 && p.SideB >= 0)
            raw = Particles[p.SideB].Pos - Particles[p.SideA].Pos;
        Vector3 proj = raw - dir * Vector3.Dot(raw, dir);
        if (proj.LengthSquared() < 1e-6f)
        {
            Vector3 fallback = MathF.Abs(dir.X) < 0.9f ? Vector3.UnitX : Vector3.UnitZ;
            proj = fallback - dir * Vector3.Dot(fallback, dir);
        }
        return Vector3.Normalize(proj);
    }

    private void ComputeTorsoBasis(Vector3[] positions, out Vector3 up, out Vector3 right)
    {
        int upper = _chestSlot >= 0 ? _chestSlot : _spineSlot;
        Vector3 rawUp = upper >= 0 ? positions[upper] - positions[RootSlot] : Vector3.UnitY;
        up = rawUp.LengthSquared() > 1e-6f ? Vector3.Normalize(rawUp) : _refTorsoUp;

        Vector3 rawRight = (_shoulderL >= 0 && _shoulderR >= 0)
            ? positions[_shoulderR] - positions[_shoulderL]
            : (_thighL >= 0 && _thighR >= 0 ? positions[_thighR] - positions[_thighL] : Vector3.UnitX);
        rawRight -= up * Vector3.Dot(rawRight, up);
        right = rawRight.LengthSquared() > 1e-6f ? Vector3.Normalize(rawRight) : (MathF.Abs(up.X) < 0.9f ? Vector3.Normalize(Vector3.Cross(up, Vector3.UnitX)) : Vector3.UnitZ);
    }

    private void ComputeCurrentTorsoBasis(out Vector3 up, out Vector3 right)
    {
        int upper = _chestSlot >= 0 ? _chestSlot : _spineSlot;
        Vector3 rawUp = upper >= 0 ? Particles[upper].Pos - Particles[RootSlot].Pos : Vector3.UnitY;
        up = rawUp.LengthSquared() > 1e-6f ? Vector3.Normalize(rawUp) : _refTorsoUp;

        Vector3 rawRight = (_shoulderL >= 0 && _shoulderR >= 0)
            ? Particles[_shoulderR].Pos - Particles[_shoulderL].Pos
            : (_thighL >= 0 && _thighR >= 0 ? Particles[_thighR].Pos - Particles[_thighL].Pos : Vector3.UnitX);
        rawRight -= up * Vector3.Dot(rawRight, up);
        right = rawRight.LengthSquared() > 1e-6f ? Vector3.Normalize(rawRight) : (MathF.Abs(up.X) < 0.9f ? Vector3.Normalize(Vector3.Cross(up, Vector3.UnitX)) : Vector3.UnitZ);
    }

    private static Quaternion FromTwoAxes(Vector3 fromA, Vector3 fromB, Vector3 toA, Vector3 toB)
    {
        Vector3 fC = Vector3.Cross(fromA, fromB);
        Vector3 tC = Vector3.Cross(toA, toB);
        if (fC.LengthSquared() < 1e-6f || tC.LengthSquared() < 1e-6f) return FromTo(fromA, toA);
        fC = Vector3.Normalize(fC);
        tC = Vector3.Normalize(tC);

        var fT = new Matrix4x4(
            fromA.X, fromB.X, fC.X, 0,
            fromA.Y, fromB.Y, fC.Y, 0,
            fromA.Z, fromB.Z, fC.Z, 0,
            0, 0, 0, 1);
        var tM = new Matrix4x4(
            toA.X, toA.Y, toA.Z, 0,
            toB.X, toB.Y, toB.Z, 0,
            tC.X, tC.Y, tC.Z, 0,
            0, 0, 0, 1);
        var q = Quaternion.CreateFromRotationMatrix(fT * tM);
        return q.LengthSquared() > 1e-8f && float.IsFinite(q.W) ? Quaternion.Normalize(q) : Quaternion.Identity;
    }

    private static Quaternion FromTo(Vector3 from, Vector3 to)
    {
        float dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
        if (dot > 0.99999f) return Quaternion.Identity;
        if (dot < -0.99999f)
        {
            Vector3 ortho = MathF.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitZ;
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(from, ortho)), MathF.PI);
        }
        Vector3 axis = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(axis.X, axis.Y, axis.Z, 1f + dot));
    }
}
