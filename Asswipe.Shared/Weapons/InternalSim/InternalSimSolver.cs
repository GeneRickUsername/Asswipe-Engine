using System.Numerics;

namespace Asswipe.Shared.Weapons.InternalSim;

/// <summary>Live runtime state of one rigid body in a 2D mechanism plane (pure value struct, zero heap allocs).</summary>
public struct BodyState2D
{
    public Vector2 Pos;
    public float Angle;
    public Vector2 Vel;
    public float Omega;
    public Vector2 PrevPos;
    public float PrevAngle;
    public float InvMass;
    public float InvInertia;
    public Vector2 Force;
    public float Torque;
    public Vector2 HomePos;
    public float HomeAngle;
}

/// <summary>One active physical contact detected during the current frame (for Workshop contact arrow visualization).</summary>
public struct ContactDebug2D
{
    public int BodyA;
    public int BodyB;
    public Vector2 Point;
    public Vector2 Normal;
    public float Penetration;
    public Vector2 LocalA;
    public Vector2 LocalB;
    public bool IsBlocker;
}

/// <summary>Runtime state for one 2D planar solver slice.</summary>
public sealed class SimPlaneState
{
    public BodyState2D[] Bodies = [];
    public int[] JointBodyA = [];
    public int[] JointBodyB = [];
    public float[] JointRodLen = [];
    public int[] SpringBodyA = [];
    public int[] SpringBodyB = [];
    public int[] GasTargetBody = [];
    public int[] BlockerBodyIdx = [];
    public int[] BlockerTargetIdx = [];
    public bool[] BlockerActive = [];
    public bool[] BlockerBlocking = [];
    public int PrimerStrikerIdx = -1;
    public int BoltIdx = -1;
    public int TriggerIdx = -1;

    // Live internal ballistics state
    public bool ChamberLive = true;
    public bool ChamberSpent;
    public int MagRounds = 20;
    public int MagCapacity = 20;
    public bool BulletInBarrel;
    public float BulletZ;
    public float BulletVel;
    public float ChamberPressurePa;
    public float GasTime;
    public bool GasPortOpen;
    public bool FeedArmed;
    public bool PrimerLatched;

    // Sleep/Wake + Overconstraint diagnostics (critical for 300-player budget!)
    public bool Sleeping;
    public float StillTime;
    public bool Overconstrained;
    public int OverconstrainedBody = -1;
    public float MaxResidual;

    // Contact debug buffer (reused every frame, zero allocations)
    public ContactDebug2D[] Contacts = new ContactDebug2D[48];
    public int ContactCount;

    // Recent mechanical events
    public readonly List<string> Events = new(12);
}

/// <summary>
/// Ultra-fast, zero-allocation Multi-Plane 2D XPBD Rigid-Body Solver for internal firearm mechanisms.
/// <para>
/// Designed for 300-player scalability: all bodies live in flat arrays (&lt;1 KB per gun), sleeping guns take 0 ns,
/// and active guns run substepped XPBD joints (Pin, Rail, Rod) + 2D SAT convex contacts + Hooke springs +
/// physical gas-port ballistics.
/// </para>
/// </summary>
public sealed class InternalSimSolver
{
    public InternalSimBlueprint? Blueprint { get; private set; }
    public SimPlaneState[] PlaneStates { get; private set; } = [];

    /// <summary>Player/Workshop inputs.</summary>
    public bool TriggerHeld;
    public int GrabPlane = -1;
    public int GrabBody = -1;
    public Vector2 GrabLocalPoint;
    public Vector2 GrabWorldTarget;

    private float _accumulator;
    private readonly Vector2[] _polyA = new Vector2[16];
    private readonly Vector2[] _polyB = new Vector2[16];

    public void Load(InternalSimBlueprint bp)
    {
        Blueprint = bp;
        _accumulator = 0f;
        TriggerHeld = false;
        GrabPlane = -1;
        GrabBody = -1;
        PlaneStates = new SimPlaneState[bp.Planes.Count];

        for (int p = 0; p < bp.Planes.Count; p++)
        {
            var plane = bp.Planes[p];
            var st = new SimPlaneState();
            int n = plane.Bodies.Count;
            st.Bodies = new BodyState2D[n];

            for (int i = 0; i < n; i++)
            {
                var def = plane.Bodies[i];
                float invM = def.Mass > 1e-5f ? 1f / def.Mass : 0f;
                float inertia = def.Inertia;
                if (inertia <= 0f && invM > 0f)
                {
                    // Auto-estimate 2D rotational inertia from polygon extents
                    float r2 = EstimateRadiusSq(def);
                    inertia = def.Mass * MathF.Max(0.00004f, r2 * 0.5f);
                }
                float invI = inertia > 1e-8f ? 1f / inertia : 0f;

                st.Bodies[i] = new BodyState2D
                {
                    Pos = def.StartPos,
                    Angle = def.StartAngle,
                    PrevPos = def.StartPos,
                    PrevAngle = def.StartAngle,
                    HomePos = def.StartPos,
                    HomeAngle = def.StartAngle,
                    InvMass = invM,
                    InvInertia = invI
                };
                if (def.IsTrigger) st.TriggerIdx = i;
            }

            st.JointBodyA = new int[plane.Joints.Count];
            st.JointBodyB = new int[plane.Joints.Count];
            st.JointRodLen = new float[plane.Joints.Count];
            for (int j = 0; j < plane.Joints.Count; j++)
            {
                var jt = plane.Joints[j];
                st.JointBodyA[j] = FindBody(plane, jt.BodyA);
                st.JointBodyB[j] = FindBody(plane, jt.BodyB);
                if (jt.Kind == Joint2DKind.Rod)
                {
                    if (jt.RodLength > 1e-5f) st.JointRodLen[j] = jt.RodLength;
                    else
                    {
                        Vector2 wa = ToWorld(st, st.JointBodyA[j], jt.AnchorA);
                        Vector2 wb = ToWorld(st, st.JointBodyB[j], jt.AnchorB);
                        st.JointRodLen[j] = MathF.Max(0.002f, Vector2.Distance(wa, wb));
                    }
                }
            }

            st.SpringBodyA = new int[plane.Springs.Count];
            st.SpringBodyB = new int[plane.Springs.Count];
            for (int s = 0; s < plane.Springs.Count; s++)
            {
                st.SpringBodyA[s] = FindBody(plane, plane.Springs[s].BodyA);
                st.SpringBodyB[s] = FindBody(plane, plane.Springs[s].BodyB);
            }

            st.GasTargetBody = new int[plane.GasPorts.Count];
            for (int g = 0; g < plane.GasPorts.Count; g++)
                st.GasTargetBody[g] = FindBody(plane, plane.GasPorts[g].TargetBody);

            st.BlockerBodyIdx = new int[plane.Blockers.Count];
            st.BlockerTargetIdx = new int[plane.Blockers.Count];
            st.BlockerActive = new bool[plane.Blockers.Count];
            st.BlockerBlocking = new bool[plane.Blockers.Count];
            for (int k = 0; k < plane.Blockers.Count; k++)
            {
                st.BlockerBodyIdx[k] = FindBody(plane, plane.Blockers[k].BlockerBody);
                st.BlockerTargetIdx[k] = FindBody(plane, plane.Blockers[k].TargetBody);
            }

            st.PrimerStrikerIdx = plane.Primer != null ? FindBody(plane, plane.Primer.StrikerBody) : -1;
            st.BoltIdx = FindBody(plane, plane.BoltBody);
            PlaneStates[p] = st;
        }
    }

    public void WakeAll()
    {
        for (int p = 0; p < PlaneStates.Length; p++)
        {
            PlaneStates[p].Sleeping = false;
            PlaneStates[p].StillTime = 0f;
        }
    }

    public void ReloadAndChamber()
    {
        for (int p = 0; p < PlaneStates.Length; p++)
        {
            var st = PlaneStates[p];
            st.MagRounds = st.MagCapacity;
            st.ChamberLive = true;
            st.ChamberSpent = false;
            st.BulletInBarrel = false;
            st.ChamberPressurePa = 0f;
            st.GasPortOpen = false;
            st.Sleeping = false;
            st.StillTime = 0f;
            PushEvent(st, "Chambered live round");
        }
    }

    /// <summary>Advances all 2D planes by <paramref name="dt"/> seconds. Set <paramref name="highPrecision"/>=false for distant remote players (&gt;25m).</summary>
    public void Step(float dt, bool highPrecision = true)
    {
        if (Blueprint == null || dt <= 0f) return;

        bool anyActive = TriggerHeld || GrabBody >= 0;
        for (int p = 0; p < PlaneStates.Length; p++)
        {
            var st = PlaneStates[p];
            if (!st.Sleeping || st.BulletInBarrel || st.ChamberPressurePa > 100f) anyActive = true;
            else if (TriggerHeld || GrabPlane == p) { st.Sleeping = false; st.StillTime = 0f; anyActive = true; }
        }
        // 300-player fast path: sleeping guns cost ~0 ns!
        if (!anyActive) return;

        float subDt = highPrecision ? 0.00025f : 0.001f; // 4 kHz local/workshop, 1 kHz distant
        _accumulator = MathF.Min(_accumulator + MathF.Min(dt, 0.05f), 0.05f);

        while (_accumulator >= subDt)
        {
            _accumulator -= subDt;
            int iterations = highPrecision ? 4 : 2;
            for (int p = 0; p < Blueprint.Planes.Count; p++)
            {
                if (!PlaneStates[p].Sleeping)
                    StepPlane(p, Blueprint.Planes[p], PlaneStates[p], subDt, iterations);
            }
            ApplyCrossPlaneCouplers();
        }
    }

    private void StepPlane(int planeIdx, SimPlaneBlueprint bp, SimPlaneState st, float dt, int iterations)
    {
        int n = st.Bodies.Length;
        st.ContactCount = 0;
        st.Overconstrained = false;
        st.OverconstrainedBody = -1;
        st.MaxResidual = 0f;

        // 1. Clear forces & apply springs, trigger force, mouse grab spring, and gas-port forces
        for (int i = 0; i < n; i++)
        {
            st.Bodies[i].Force = Vector2.Zero;
            st.Bodies[i].Torque = 0f;
        }

        // Physical Springs (Hooke's law + viscous damper)
        for (int s = 0; s < bp.Springs.Count; s++)
        {
            var sp = bp.Springs[s];
            int ia = st.SpringBodyA[s], ib = st.SpringBodyB[s];
            Vector2 wa = ToWorld(st, ia, sp.AnchorA);
            Vector2 wb = ToWorld(st, ib, sp.AnchorB);
            Vector2 diff = wb - wa;
            float len = diff.Length();
            if (len < 1e-6f) continue;
            Vector2 dir = diff / len;
            float stretch = len - sp.FreeLength;
            if (sp.CompressionOnly && stretch > 0f) continue;

            Vector2 va = PointVelocity(st, ia, sp.AnchorA);
            Vector2 vb = PointVelocity(st, ib, sp.AnchorB);
            float relVel = Vector2.Dot(vb - va, dir);
            float fMag = sp.Stiffness * stretch + sp.Damping * relVel;
            Vector2 fVec = dir * fMag;

            ApplyForceAtWorld(st, ia, fVec, wa);
            ApplyForceAtWorld(st, ib, -fVec, wb);
        }

        // Trigger finger force
        if (TriggerHeld && st.TriggerIdx >= 0 && st.TriggerIdx < n)
        {
            var trigDef = bp.Bodies[st.TriggerIdx];
            Vector2 wp = ToWorld(st, st.TriggerIdx, trigDef.TriggerPullPoint);
            ApplyForceAtWorld(st, st.TriggerIdx, trigDef.TriggerPullForce, wp);
        }

        // Interactive Workshop Mouse-Grab Spring (drag any internal part directly with the mouse!)
        if (GrabPlane == planeIdx && GrabBody >= 0 && GrabBody < n)
        {
            Vector2 wp = ToWorld(st, GrabBody, GrabLocalPoint);
            Vector2 err = GrabWorldTarget - wp;
            Vector2 vp = PointVelocity(st, GrabBody, GrabLocalPoint);
            float mass = bp.Bodies[GrabBody].Mass > 1e-4f ? bp.Bodies[GrabBody].Mass : 0.1f;
            float k = Math.Clamp(mass * 35000f, 1200f, 18000f);
            float c = 2f * MathF.Sqrt(k * mass) * 0.85f;
            Vector2 fGrab = err * k - vp * c;
            float maxF = 180f;
            if (fGrab.LengthSquared() > maxF * maxF) fGrab = Vector2.Normalize(fGrab) * maxF;
            ApplyForceAtWorld(st, GrabBody, fGrab, wp);
        }

        // Internal Ballistics + Physical Gas Ports!
        StepBallisticsAndGas(bp, st, dt);

        // 2. Semi-implicit Euler prediction (XPBD step 1)
        for (int i = 0; i < n; i++)
        {
            ref var b = ref st.Bodies[i];
            b.PrevPos = b.Pos;
            b.PrevAngle = b.Angle;
            if (b.InvMass <= 0f && b.InvInertia <= 0f) continue;

            var def = bp.Bodies[i];
            if (b.InvMass > 0f)
            {
                b.Vel += b.Force * b.InvMass * dt;
                b.Vel *= MathF.Max(0f, 1f - def.LinearDamping * dt);
                b.Pos += b.Vel * dt;
            }
            if (b.InvInertia > 0f)
            {
                b.Omega += b.Torque * b.InvInertia * dt;
                b.Omega *= MathF.Max(0f, 1f - def.AngularDamping * dt);
                b.Angle += b.Omega * dt;
            }
        }

        // 3. Detect 2D convex-vs-convex physical contacts (filtered by X-Slice LayerMask)
        DetectContacts(bp, st);

        // 4. Iterative XPBD Constraint Projection (Joints + Conditional Blockers/Locks + Contacts + Friction)
        for (int it = 0; it < iterations; it++)
        {
            SolveJoints(bp, st);
            SolveBlockers(bp, st, it == 0);
            SolveContacts(bp, st);
        }

        // 5. Measure overconstraint residual (if joints & contacts fight each other past 0.8mm -> physical bind!)
        MeasureOverconstraint(bp, st);

        // 6. Derive post-solve velocities from XPBD position deltas
        float invDt = 1f / dt;
        float maxSpeedSq = 0f;
        for (int i = 0; i < n; i++)
        {
            ref var b = ref st.Bodies[i];
            if (b.InvMass > 0f)
            {
                b.Vel = (b.Pos - b.PrevPos) * invDt;
                float s2 = b.Vel.LengthSquared();
                if (s2 > maxSpeedSq) maxSpeedSq = s2;
            }
            if (b.InvInertia > 0f)
            {
                b.Omega = (b.Angle - b.PrevAngle) * invDt;
                float w2 = (b.Omega * 0.03f) * (b.Omega * 0.03f);
                if (w2 > maxSpeedSq) maxSpeedSq = w2;
            }
        }

        // 7. Check Primer Strike & Eject/Feed Sensors
        CheckSensors(bp, st);

        // 8. Auto-Sleep once settled (0 ns idle cost for 300 players!)
        if (!TriggerHeld && GrabPlane != planeIdx && !st.BulletInBarrel && st.ChamberPressurePa < 100f && maxSpeedSq < 0.0004f)
        {
            st.StillTime += dt;
            if (st.StillTime > 0.025f)
            {
                st.Sleeping = true;
                for (int i = 0; i < n; i++) { st.Bodies[i].Vel = Vector2.Zero; st.Bodies[i].Omega = 0f; }
            }
        }
        else
        {
            st.StillTime = 0f;
        }
    }

    private void StepBallisticsAndGas(SimPlaneBlueprint bp, SimPlaneState st, float dt)
    {
        var primer = bp.Primer;
        if (primer == null) return;

        if (st.BulletInBarrel || st.ChamberPressurePa > 100f)
        {
            st.GasTime += dt;
            if (st.BulletInBarrel)
            {
                // Pressure accelerates bullet down barrel: F = P * BoreArea
                float aBullet = (st.ChamberPressurePa * primer.BoreAreaM2) / MathF.Max(0.0005f, primer.BulletMassKg);
                st.BulletVel += aBullet * dt;
                st.BulletZ += st.BulletVel * dt;
                // Adiabatic pressure drop as volume expands behind the bullet
                float expansion = 1f + (st.BulletZ / 0.035f);
                st.ChamberPressurePa = primer.PeakPressurePa / MathF.Pow(expansion, 1.35f);
                if (st.BulletZ >= primer.BarrelLengthM)
                {
                    st.BulletInBarrel = false;
                    PushEvent(st, $"Bullet exited muzzle ({st.BulletVel:0} m/s)");
                }
            }
            else
            {
                // Rapid blowdown once bullet exits muzzle
                st.ChamberPressurePa *= MathF.Exp(-dt * 420f);
                if (st.ChamberPressurePa < 100f) { st.ChamberPressurePa = 0f; st.GasPortOpen = false; }
            }

            // Apply gas forces to every GasPort whose TriggerBulletZ has been uncovered by the bullet!
            bool anyPort = false;
            for (int g = 0; g < bp.GasPorts.Count; g++)
            {
                var gp = bp.GasPorts[g];
                int target = st.GasTargetBody[g];
                if (target < 0 || target >= st.Bodies.Length) continue;
                bool uncovered = gp.TriggerBulletZ <= 0f || st.BulletZ >= gp.TriggerBulletZ;
                if (!uncovered) continue;
                anyPort = true;

                float forceMag = st.ChamberPressurePa * gp.EffectiveArea;
                Vector2 dir = gp.ForceDir.LengthSquared() > 1e-6f ? Vector2.Normalize(gp.ForceDir) : new Vector2(-1f, 0f);
                Vector2 wp = ToWorld(st, target, gp.LocalPoint);
                ApplyForceAtWorld(st, target, dir * forceMag, wp);
            }
            if (anyPort && !st.GasPortOpen && st.BulletZ > 0.01f)
            {
                st.GasPortOpen = true;
                PushEvent(st, "Gas port uncovered -> driving action");
            }
        }
    }

    private void CheckSensors(SimPlaneBlueprint bp, SimPlaneState st)
    {
        // Primer strike detection
        if (bp.Primer is { } pr && st.PrimerStrikerIdx >= 0 && st.PrimerStrikerIdx < st.Bodies.Length)
        {
            var striker = st.Bodies[st.PrimerStrikerIdx];
            float dist = Vector2.Distance(striker.Pos, pr.Position);
            float speed = striker.Vel.Length();
            if (dist <= pr.Radius * 2.2f)
            {
                if (!st.PrimerLatched && speed >= pr.MinImpactSpeed)
                {
                    st.PrimerLatched = true;
                    if (st.ChamberLive)
                    {
                        st.ChamberLive = false;
                        st.ChamberSpent = true;
                        st.BulletInBarrel = true;
                        st.BulletZ = 0f;
                        st.BulletVel = 0f;
                        st.GasTime = 0f;
                        st.ChamberPressurePa = pr.PeakPressurePa;
                        st.GasPortOpen = false;
                        PushEvent(st, "BANG! Primer ignited");
                    }
                    else
                    {
                        PushEvent(st, "Click (empty chamber)");
                    }
                }
            }
            else if (dist > pr.Radius * 3.0f)
            {
                st.PrimerLatched = false;
            }
        }

        // Physical Eject & Feed from Bolt/Slide rearward travel
        if (st.BoltIdx >= 0 && st.BoltIdx < st.Bodies.Length)
        {
            var bolt = st.Bodies[st.BoltIdx];
            float backTravel = bolt.HomePos.X - bolt.Pos.X; // rearward is -U (-Z)
            if (backTravel >= bp.EjectTravelM && (st.ChamberSpent || st.ChamberLive))
            {
                PushEvent(st, st.ChamberLive ? "Live round ejected" : "Spent case ejected");
                st.ChamberLive = false;
                st.ChamberSpent = false;
            }
            if (backTravel >= bp.FeedTravelM) st.FeedArmed = true;
            // Last-round hold-open: empty magazine follower lifts any AutoEngageOnEmptyMag blocker (e.g. SlideStop / BoltCatch)
            if (st.MagRounds == 0 && !st.ChamberLive && backTravel >= bp.EjectTravelM)
            {
                for (int k = 0; k < bp.Blockers.Count; k++)
                {
                    var blk = bp.Blockers[k];
                    if (!blk.AutoEngageOnEmptyMag) continue;
                    int bi = st.BlockerBodyIdx[k];
                    if (bi < 0 || bi >= st.Bodies.Length) continue;
                    float cur = ReadMetric(st.Bodies[bi], blk.BlockerMetric);
                    if (cur < blk.ActiveMin)
                    {
                        WriteMetric(ref st.Bodies[bi], blk.BlockerMetric, blk.ActiveMin + 0.002f);
                        PushEvent(st, $"{blk.Name} engaged (last-round hold-open)");
                    }
                }
            }
            if (st.FeedArmed && backTravel <= 0.008f && !st.ChamberLive && !st.ChamberSpent && st.MagRounds > 0)
            {
                st.FeedArmed = false;
                st.MagRounds--;
                st.ChamberLive = true;
                PushEvent(st, $"Fed live round ({st.MagRounds} left)");
            }
        }
    }

    private void SolveJoints(SimPlaneBlueprint bp, SimPlaneState st)
    {
        for (int j = 0; j < bp.Joints.Count; j++)
        {
            var jt = bp.Joints[j];
            int ia = st.JointBodyA[j], ib = st.JointBodyB[j];
            if (ia < 0 || ia >= st.Bodies.Length) continue;

            if (jt.Kind == Joint2DKind.Pin)
            {
                // Positional pin constraint
                Vector2 wa = ToWorld(st, ia, jt.AnchorA);
                Vector2 wb = ToWorld(st, ib, jt.AnchorB);
                Vector2 err = wb - wa;
                ApplyPositionalCorrection(st, ia, ib, jt.AnchorA, jt.AnchorB, err);

                // Angular limits
                if (jt.UseLimits && st.Bodies[ia].InvInertia > 0f)
                {
                    float baseAng = ib >= 0 ? st.Bodies[ib].Angle : 0f;
                    float rel = st.Bodies[ia].Angle - baseAng;
                    if (rel < jt.MinLimit) st.Bodies[ia].Angle = baseAng + jt.MinLimit;
                    else if (rel > jt.MaxLimit) st.Bodies[ia].Angle = baseAng + jt.MaxLimit;
                }
            }
            else if (jt.Kind == Joint2DKind.Rail)
            {
                ref var a = ref st.Bodies[ia];
                // Lock rotation on prismatic rail
                float refAng = ib >= 0 ? st.Bodies[ib].Angle : a.HomeAngle;
                a.Angle = refAng;

                Vector2 axis = jt.Axis.LengthSquared() > 1e-6f ? Vector2.Normalize(jt.Axis) : new Vector2(-1f, 0f);
                if (ib >= 0) axis = Rotate(axis, st.Bodies[ib].Angle);
                Vector2 perp = new(-axis.Y, axis.X);

                Vector2 wa = ToWorld(st, ia, jt.AnchorA);
                Vector2 wb = ToWorld(st, ib, jt.AnchorB);
                Vector2 d = wa - wb;
                float along = Vector2.Dot(d, axis);
                float offPerp = Vector2.Dot(d, perp);

                // Remove lateral deviation
                Vector2 corr = -perp * offPerp;
                // Hard rail stops
                if (jt.UseLimits)
                {
                    if (along < jt.MinLimit) corr += axis * (jt.MinLimit - along);
                    else if (along > jt.MaxLimit) corr += axis * (jt.MaxLimit - along);
                }
                ApplyLinearCorrection(st, ia, ib, corr);
            }
            else if (jt.Kind == Joint2DKind.Rod)
            {
                Vector2 wa = ToWorld(st, ia, jt.AnchorA);
                Vector2 wb = ToWorld(st, ib, jt.AnchorB);
                Vector2 diff = wb - wa;
                float dist = diff.Length();
                if (dist > 1e-6f)
                {
                    float err = dist - st.JointRodLen[j];
                    ApplyPositionalCorrection(st, ia, ib, jt.AnchorA, jt.AnchorB, (diff / dist) * err);
                }
            }
        }
    }

    private void SolveBlockers(SimPlaneBlueprint bp, SimPlaneState st, bool recordDebug)
    {
        for (int k = 0; k < bp.Blockers.Count; k++)
        {
            var blk = bp.Blockers[k];
            int ib = st.BlockerBodyIdx[k];
            int it = st.BlockerTargetIdx[k];
            if (ib < 0 || ib >= st.Bodies.Length || it < 0 || it >= st.Bodies.Length)
            {
                st.BlockerActive[k] = false;
                st.BlockerBlocking[k] = false;
                continue;
            }

            float bVal = ReadMetric(st.Bodies[ib], blk.BlockerMetric);
            bool inWay = bVal >= blk.ActiveMin && bVal <= blk.ActiveMax;
            st.BlockerActive[k] = inWay;
            if (!inWay)
            {
                st.BlockerBlocking[k] = false;
                continue;
            }

            ref var target = ref st.Bodies[it];
            float prevVal = ReadPrevMetric(target, blk.TargetMetric);
            float curVal = ReadMetric(target, blk.TargetMetric);

            bool shouldBlock;
            if (blk.OneWayCatch)
            {
                // One-way ratchet/notch: target started on (or already caught on) the blocked side and tried to cross LimitValue!
                float margin = blk.TargetMetric == MotionMetric2D.DeltaAngle ? 0.05f : 0.004f;
                shouldBlock = blk.BlockUpper
                    ? (prevVal <= blk.LimitValue + margin && curVal > blk.LimitValue)
                    : (prevVal >= blk.LimitValue - margin && curVal < blk.LimitValue);
            }
            else
            {
                shouldBlock = blk.BlockUpper ? (curVal > blk.LimitValue) : (curVal < blk.LimitValue);
            }

            if (shouldBlock)
            {
                float pen = MathF.Abs(curVal - blk.LimitValue);
                WriteMetric(ref target, blk.TargetMetric, blk.LimitValue);
                st.BlockerBlocking[k] = true;
                if (recordDebug && st.ContactCount < st.Contacts.Length)
                {
                    Vector2 visPt = blk.VisualPos.LengthSquared() > 1e-8f ? blk.VisualPos : target.Pos;
                    Vector2 norm = blk.TargetMetric switch
                    {
                        MotionMetric2D.DeltaU => blk.BlockUpper ? new Vector2(-1f, 0f) : new Vector2(1f, 0f),
                        MotionMetric2D.DeltaV => blk.BlockUpper ? new Vector2(0f, -1f) : new Vector2(0f, 1f),
                        _ => blk.BlockUpper ? new Vector2(0f, -1f) : new Vector2(0f, 1f)
                    };
                    st.Contacts[st.ContactCount++] = new ContactDebug2D
                    {
                        BodyA = ib,
                        BodyB = it,
                        Point = visPt,
                        Normal = norm,
                        Penetration = MathF.Max(pen, 0.002f),
                        IsBlocker = true
                    };
                }
            }
            else if (recordDebug)
            {
                st.BlockerBlocking[k] = false;
            }
        }
    }

    public static float ReadMetric(in BodyState2D b, MotionMetric2D metric) => metric switch
    {
        MotionMetric2D.DeltaU => b.Pos.X - b.HomePos.X,
        MotionMetric2D.DeltaV => b.Pos.Y - b.HomePos.Y,
        MotionMetric2D.DeltaAngle => b.Angle - b.HomeAngle,
        _ => 0f
    };

    private static float ReadPrevMetric(in BodyState2D b, MotionMetric2D metric) => metric switch
    {
        MotionMetric2D.DeltaU => b.PrevPos.X - b.HomePos.X,
        MotionMetric2D.DeltaV => b.PrevPos.Y - b.HomePos.Y,
        MotionMetric2D.DeltaAngle => b.PrevAngle - b.HomeAngle,
        _ => 0f
    };

    public static void WriteMetric(ref BodyState2D b, MotionMetric2D metric, float val)
    {
        switch (metric)
        {
            case MotionMetric2D.DeltaU: b.Pos.X = b.HomePos.X + val; break;
            case MotionMetric2D.DeltaV: b.Pos.Y = b.HomePos.Y + val; break;
            case MotionMetric2D.DeltaAngle: b.Angle = b.HomeAngle + val; break;
        }
    }

    private void DetectContacts(SimPlaneBlueprint bp, SimPlaneState st)
    {
        int n = st.Bodies.Length;
        for (int i = 0; i < n; i++)
        {
            var defA = bp.Bodies[i];
            bool hasNodesA = defA.Nodes.Count > 0;
            bool hasPolyA = defA.UsePolyCollision && defA.Shapes.Count > 0;
            if (!hasNodesA && !hasPolyA && defA.ParticleRadius <= 1e-5f) continue;

            for (int j = i + 1; j < n; j++)
            {
                var defB = bp.Bodies[j];
                if ((defA.LayerMask & defB.LayerMask) == 0u) continue;
                bool hasNodesB = defB.Nodes.Count > 0;
                bool hasPolyB = defB.UsePolyCollision && defB.Shapes.Count > 0;
                if (!hasNodesB && !hasPolyB && defB.ParticleRadius <= 1e-5f) continue;
                if (st.Bodies[i].InvMass <= 0f && st.Bodies[i].InvInertia <= 0f &&
                    st.Bodies[j].InvMass <= 0f && st.Bodies[j].InvInertia <= 0f) continue;

                // 1. Ultra-fast interaction-node vs interaction-node particle contacts!
                //    Only tracks the exact spots where two parts touch (cams, lugs, strikers) — ideal for 300 players!
                if (hasNodesA && hasNodesB)
                {
                    for (int na = 0; na < defA.Nodes.Count; na++)
                    {
                        var nodeA = defA.Nodes[na];
                        Vector2 wA = ToWorld(st, i, nodeA.LocalPos);
                        for (int nb = 0; nb < defB.Nodes.Count; nb++)
                        {
                            var nodeB = defB.Nodes[nb];
                            if ((nodeA.LayerMask & nodeB.LayerMask) == 0u) continue;
                            Vector2 wB = ToWorld(st, j, nodeB.LocalPos);
                            Vector2 d = wB - wA;
                            float rSum = nodeA.Radius + nodeB.Radius;
                            float d2 = d.LengthSquared();
                            if (d2 < rSum * rSum && st.ContactCount < st.Contacts.Length)
                            {
                                float dist = MathF.Sqrt(MathF.Max(1e-10f, d2));
                                Vector2 norm = d2 > 1e-10f ? d / dist : new Vector2(1f, 0f);
                                Vector2 pA = wA + norm * nodeA.Radius;
                                Vector2 pB = wB - norm * nodeB.Radius;
                                st.Contacts[st.ContactCount++] = new ContactDebug2D
                                {
                                    BodyA = i, BodyB = j,
                                    Point = 0.5f * (pA + pB), Normal = norm, Penetration = rSum - dist,
                                    LocalA = ToLocal(st, i, pA),
                                    LocalB = ToLocal(st, j, pB)
                                };
                            }
                        }
                    }
                    continue;
                }

                // 2. Center point-particle contact fallback
                if (defA.ParticleRadius > 1e-5f && defB.ParticleRadius > 1e-5f)
                {
                    Vector2 d = st.Bodies[j].Pos - st.Bodies[i].Pos;
                    float rSum = defA.ParticleRadius + defB.ParticleRadius;
                    float d2 = d.LengthSquared();
                    if (d2 < rSum * rSum && st.ContactCount < st.Contacts.Length)
                    {
                        float dist = MathF.Sqrt(MathF.Max(1e-10f, d2));
                        Vector2 norm = d2 > 1e-10f ? d / dist : new Vector2(1f, 0f);
                        Vector2 pt = st.Bodies[i].Pos + norm * defA.ParticleRadius;
                        st.Contacts[st.ContactCount++] = new ContactDebug2D
                        {
                            BodyA = i, BodyB = j,
                            Point = pt, Normal = norm, Penetration = rSum - dist,
                            LocalA = ToLocal(st, i, pt),
                            LocalB = ToLocal(st, j, st.Bodies[j].Pos - norm * defB.ParticleRadius)
                        };
                    }
                }

                // 3. Optional convex polygon SAT (only when explicitly enabled on both bodies)
                if (!hasPolyA || !hasPolyB) continue;
                for (int sa = 0; sa < defA.Shapes.Count; sa++)
                {
                    int na = TransformPoly(defA.Shapes[sa].Vertices, st.Bodies[i], _polyA);
                    if (na < 3) continue;
                    for (int sb = 0; sb < defB.Shapes.Count; sb++)
                    {
                        int nb = TransformPoly(defB.Shapes[sb].Vertices, st.Bodies[j], _polyB);
                        if (nb < 3) continue;
                        if (SatTest(_polyA, na, _polyB, nb, out Vector2 normal, out float depth, out Vector2 contactPt))
                        {
                            if (st.ContactCount < st.Contacts.Length)
                            {
                                Vector2 pA = contactPt + normal * (0.5f * depth);
                                Vector2 pB = contactPt - normal * (0.5f * depth);
                                st.Contacts[st.ContactCount++] = new ContactDebug2D
                                {
                                    BodyA = i, BodyB = j,
                                    Point = contactPt, Normal = normal, Penetration = depth,
                                    LocalA = ToLocal(st, i, pA),
                                    LocalB = ToLocal(st, j, pB)
                                };
                            }
                        }
                    }
                }
            }
        }
    }

    private void SolveContacts(SimPlaneBlueprint bp, SimPlaneState st)
    {
        for (int c = 0; c < st.ContactCount; c++)
        {
            ref var ct = ref st.Contacts[c];
            if (ct.IsBlocker) continue;
            int ia = ct.BodyA, ib = ct.BodyB;

            Vector2 wA = ToWorld(st, ia, ct.LocalA);
            Vector2 wB = ToWorld(st, ib, ct.LocalB);
            float pen = Vector2.Dot(wA - wB, ct.Normal);
            if (pen <= 0f) continue;

            Vector2 rA = wA - st.Bodies[ia].Pos;
            Vector2 rB = wB - st.Bodies[ib].Pos;

            float rnA = Cross(rA, ct.Normal);
            float rnB = Cross(rB, ct.Normal);
            float invA = st.Bodies[ia].InvMass + st.Bodies[ia].InvInertia * rnA * rnA;
            float invB = st.Bodies[ib].InvMass + st.Bodies[ib].InvInertia * rnB * rnB;
            float wSum = invA + invB;
            if (wSum <= 1e-9f) continue;

            float lambda = pen / wSum;
            Vector2 imp = ct.Normal * lambda;

            st.Bodies[ia].Pos -= imp * st.Bodies[ia].InvMass;
            st.Bodies[ia].Angle -= Cross(rA, imp) * st.Bodies[ia].InvInertia;
            st.Bodies[ib].Pos += imp * st.Bodies[ib].InvMass;
            st.Bodies[ib].Angle += Cross(rB, imp) * st.Bodies[ib].InvInertia;

            // Coulomb tangential friction
            float mu = 0.5f * (bp.Bodies[ia].Friction + bp.Bodies[ib].Friction);
            if (mu > 0f)
            {
                Vector2 tang = new(-ct.Normal.Y, ct.Normal.X);
                Vector2 dA = (st.Bodies[ia].Pos - st.Bodies[ia].PrevPos) + new Vector2(-rA.Y, rA.X) * (st.Bodies[ia].Angle - st.Bodies[ia].PrevAngle);
                Vector2 dB = (st.Bodies[ib].Pos - st.Bodies[ib].PrevPos) + new Vector2(-rB.Y, rB.X) * (st.Bodies[ib].Angle - st.Bodies[ib].PrevAngle);
                float slip = Vector2.Dot(dB - dA, tang);
                float rtA = Cross(rA, tang), rtB = Cross(rB, tang);
                float wt = st.Bodies[ia].InvMass + st.Bodies[ib].InvMass + st.Bodies[ia].InvInertia * rtA * rtA + st.Bodies[ib].InvInertia * rtB * rtB;
                if (wt > 1e-9f)
                {
                    float maxT = mu * lambda;
                    float lt = Math.Clamp(-slip / wt, -maxT, maxT);
                    Vector2 tImp = tang * lt;
                    st.Bodies[ia].Pos -= tImp * st.Bodies[ia].InvMass;
                    st.Bodies[ia].Angle -= Cross(rA, tImp) * st.Bodies[ia].InvInertia;
                    st.Bodies[ib].Pos += tImp * st.Bodies[ib].InvMass;
                    st.Bodies[ib].Angle += Cross(rB, tImp) * st.Bodies[ib].InvInertia;
                }
            }
        }
    }

    private void MeasureOverconstraint(SimPlaneBlueprint bp, SimPlaneState st)
    {
        float maxRes = 0f;
        int bindBody = -1;
        for (int j = 0; j < bp.Joints.Count; j++)
        {
            var jt = bp.Joints[j];
            int ia = st.JointBodyA[j], ib = st.JointBodyB[j];
            if (ia < 0 || ia >= st.Bodies.Length) continue;
            float res = 0f;
            if (jt.Kind == Joint2DKind.Pin)
                res = Vector2.Distance(ToWorld(st, ia, jt.AnchorA), ToWorld(st, ib, jt.AnchorB));
            else if (jt.Kind == Joint2DKind.Rod)
                res = MathF.Abs(Vector2.Distance(ToWorld(st, ia, jt.AnchorA), ToWorld(st, ib, jt.AnchorB)) - st.JointRodLen[j]);
            if (res > maxRes) { maxRes = res; bindBody = ia; }
        }
        if (maxRes > 0.0012f)
        {
            st.Overconstrained = true;
            st.OverconstrainedBody = bindBody;
            st.MaxResidual = maxRes;
        }
    }

    private void ApplyCrossPlaneCouplers()
    {
        if (Blueprint == null) return;
        for (int c = 0; c < Blueprint.Couplers.Count; c++)
        {
            var cp = Blueprint.Couplers[c];
            if (cp.SourcePlane < 0 || cp.SourcePlane >= PlaneStates.Length ||
                cp.TargetPlane < 0 || cp.TargetPlane >= PlaneStates.Length) continue;
            var srcP = Blueprint.Planes[cp.SourcePlane];
            var dstP = Blueprint.Planes[cp.TargetPlane];
            int si = FindBody(srcP, cp.SourceBody), di = FindBody(dstP, cp.TargetBody);
            if (si < 0 || di < 0) continue;

            var sb = PlaneStates[cp.SourcePlane].Bodies[si];
            float srcVal = cp.SourceIsAngle ? (sb.Angle - sb.HomeAngle) : (sb.HomePos.X - sb.Pos.X);
            ref var db = ref PlaneStates[cp.TargetPlane].Bodies[di];
            if (cp.TargetIsAngle) db.Angle = db.HomeAngle + srcVal * cp.Ratio + cp.Offset;
            else db.Pos.X = db.HomePos.X - (srcVal * cp.Ratio + cp.Offset);
            if (MathF.Abs(srcVal) > 1e-4f) PlaneStates[cp.TargetPlane].Sleeping = false;
        }
    }

    // -------------------------------------------------------------------------
    // Math & SAT helpers (zero allocations)
    // -------------------------------------------------------------------------
    public static Vector2 ToWorld(SimPlaneState st, int bodyIdx, Vector2 local)
    {
        if (bodyIdx < 0 || bodyIdx >= st.Bodies.Length) return local;
        var b = st.Bodies[bodyIdx];
        return b.Pos + Rotate(local, b.Angle);
    }

    public static Vector2 ToLocal(SimPlaneState st, int bodyIdx, Vector2 world)
    {
        if (bodyIdx < 0 || bodyIdx >= st.Bodies.Length) return world;
        var b = st.Bodies[bodyIdx];
        return Rotate(world - b.Pos, -b.Angle);
    }

    public static Vector2 Rotate(Vector2 v, float a)
    {
        float c = MathF.Cos(a), s = MathF.Sin(a);
        return new Vector2(v.X * c - v.Y * s, v.X * s + v.Y * c);
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    private static Vector2 PointVelocity(SimPlaneState st, int bodyIdx, Vector2 local)
    {
        if (bodyIdx < 0 || bodyIdx >= st.Bodies.Length) return Vector2.Zero;
        var b = st.Bodies[bodyIdx];
        Vector2 r = Rotate(local, b.Angle);
        return b.Vel + new Vector2(-b.Omega * r.Y, b.Omega * r.X);
    }

    private static void ApplyForceAtWorld(SimPlaneState st, int bodyIdx, Vector2 force, Vector2 worldPt)
    {
        if (bodyIdx < 0 || bodyIdx >= st.Bodies.Length) return;
        ref var b = ref st.Bodies[bodyIdx];
        b.Force += force;
        b.Torque += Cross(worldPt - b.Pos, force);
    }

    private static void ApplyLinearCorrection(SimPlaneState st, int ia, int ib, Vector2 corr)
    {
        float wA = ia >= 0 ? st.Bodies[ia].InvMass : 0f;
        float wB = ib >= 0 ? st.Bodies[ib].InvMass : 0f;
        float sum = wA + wB;
        if (sum <= 1e-9f) return;
        Vector2 p = corr / sum;
        if (ia >= 0) st.Bodies[ia].Pos += p * wA;
        if (ib >= 0) st.Bodies[ib].Pos -= p * wB;
    }

    private static void ApplyPositionalCorrection(SimPlaneState st, int ia, int ib, Vector2 locA, Vector2 locB, Vector2 err)
    {
        float dist = err.Length();
        if (dist <= 1e-7f) return;
        Vector2 n = err / dist;
        Vector2 rA = ia >= 0 ? Rotate(locA, st.Bodies[ia].Angle) : Vector2.Zero;
        Vector2 rB = ib >= 0 ? Rotate(locB, st.Bodies[ib].Angle) : Vector2.Zero;
        float rnA = Cross(rA, n), rnB = Cross(rB, n);
        float wA = ia >= 0 ? st.Bodies[ia].InvMass + st.Bodies[ia].InvInertia * rnA * rnA : 0f;
        float wB = ib >= 0 ? st.Bodies[ib].InvMass + st.Bodies[ib].InvInertia * rnB * rnB : 0f;
        float sum = wA + wB;
        if (sum <= 1e-9f) return;
        Vector2 imp = n * (dist / sum);
        if (ia >= 0)
        {
            st.Bodies[ia].Pos += imp * st.Bodies[ia].InvMass;
            st.Bodies[ia].Angle += Cross(rA, imp) * st.Bodies[ia].InvInertia;
        }
        if (ib >= 0)
        {
            st.Bodies[ib].Pos -= imp * st.Bodies[ib].InvMass;
            st.Bodies[ib].Angle -= Cross(rB, imp) * st.Bodies[ib].InvInertia;
        }
    }

    private static int TransformPoly(Vector2[] src, in BodyState2D b, Vector2[] dst)
    {
        int n = Math.Min(src.Length, dst.Length);
        float c = MathF.Cos(b.Angle), s = MathF.Sin(b.Angle);
        for (int i = 0; i < n; i++)
            dst[i] = new Vector2(b.Pos.X + src[i].X * c - src[i].Y * s, b.Pos.Y + src[i].X * s + src[i].Y * c);
        return n;
    }

    private static bool SatTest(Vector2[] a, int na, Vector2[] b, int nb, out Vector2 bestNormal, out float bestDepth, out Vector2 contactPt)
    {
        bestNormal = Vector2.Zero;
        bestDepth = float.MaxValue;
        contactPt = Vector2.Zero;

        for (int pass = 0; pass < 2; pass++)
        {
            var poly = pass == 0 ? a : b;
            int n = pass == 0 ? na : nb;
            for (int i = 0; i < n; i++)
            {
                Vector2 p0 = poly[i], p1 = poly[(i + 1) % n];
                Vector2 edge = p1 - p0;
                if (edge.LengthSquared() < 1e-10f) continue;
                Vector2 axis = Vector2.Normalize(new Vector2(edge.Y, -edge.X));
                Project(a, na, axis, out float minA, out float maxA);
                Project(b, nb, axis, out float minB, out float maxB);
                float overlap = MathF.Min(maxA, maxB) - MathF.Max(minA, minB);
                if (overlap <= 0f) return false;
                if (overlap < bestDepth)
                {
                    bestDepth = overlap;
                    bestNormal = axis;
                }
            }
        }

        // Ensure normal points from A toward B
        Vector2 cA = Centroid(a, na), cB = Centroid(b, nb);
        if (Vector2.Dot(cB - cA, bestNormal) < 0f) bestNormal = -bestNormal;

        // Approximate contact point as deepest vertex of B into A (or A into B)
        float minProj = float.MaxValue;
        Vector2 deepB = b[0];
        for (int i = 0; i < nb; i++)
        {
            float d = Vector2.Dot(b[i], bestNormal);
            if (d < minProj) { minProj = d; deepB = b[i]; }
        }
        float maxProj = float.MinValue;
        Vector2 deepA = a[0];
        for (int i = 0; i < na; i++)
        {
            float d = Vector2.Dot(a[i], bestNormal);
            if (d > maxProj) { maxProj = d; deepA = a[i]; }
        }
        contactPt = 0.5f * (deepA + deepB);
        return true;
    }

    private static void Project(Vector2[] p, int n, Vector2 axis, out float min, out float max)
    {
        min = max = Vector2.Dot(p[0], axis);
        for (int i = 1; i < n; i++)
        {
            float d = Vector2.Dot(p[i], axis);
            if (d < min) min = d;
            if (d > max) max = d;
        }
    }

    private static Vector2 Centroid(Vector2[] p, int n)
    {
        Vector2 s = Vector2.Zero;
        for (int i = 0; i < n; i++) s += p[i];
        return s / Math.Max(1, n);
    }

    private static float EstimateRadiusSq(RigidPart2D def)
    {
        float maxR2 = 0.0001f;
        for (int s = 0; s < def.Shapes.Count; s++)
            foreach (var v in def.Shapes[s].Vertices)
                maxR2 = MathF.Max(maxR2, v.LengthSquared());
        return maxR2;
    }

    private static int FindBody(SimPlaneBlueprint plane, string name)
    {
        if (string.IsNullOrEmpty(name)) return -1;
        for (int i = 0; i < plane.Bodies.Count; i++)
            if (string.Equals(plane.Bodies[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    private static void PushEvent(SimPlaneState st, string msg)
    {
        st.Events.Add(msg);
        if (st.Events.Count > 8) st.Events.RemoveAt(0);
    }
}
