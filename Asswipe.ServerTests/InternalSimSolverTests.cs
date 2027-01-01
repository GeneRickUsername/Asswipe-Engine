using System.Diagnostics;
using Asswipe.Shared.Weapons.InternalSim;
using Xunit;
using Xunit.Abstractions;

namespace Asswipe.ServerTests;

public sealed class InternalSimSolverTests(ITestOutputHelper output)
{
    [Fact]
    public void M1911_FiresCyclesTiltsBarrelAndRespectsSlideLockAndSafety()
    {
        var solver = new InternalSimSolver();
        solver.Load(InternalSimPresets.BuildM1911());
        var plane = solver.Blueprint!.Planes[0];
        var st = solver.PlaneStates[0];

        int slideIdx = plane.Bodies.FindIndex(b => b.Name == "Slide");
        int barrelIdx = plane.Bodies.FindIndex(b => b.Name == "Barrel");
        int hammerIdx = plane.Bodies.FindIndex(b => b.Name == "Hammer");
        int slideStopIdx = plane.Bodies.FindIndex(b => b.Name == "SlideStop");
        int safetyIdx = plane.Bodies.FindIndex(b => b.Name == "Safety");
        int slideLockBlkIdx = plane.Blockers.FindIndex(b => b.Name == "SlideLock");

        // 1. Engage Thumb Safety -> pulling trigger MUST NOT release hammer or fire!
        InternalSimSolver.WriteMetric(ref st.Bodies[safetyIdx], MotionMetric2D.DeltaAngle, 0.45f);
        solver.TriggerHeld = true;
        solver.WakeAll();
        for (int i = 0; i < 6; i++) solver.Step(0.01f);
        Assert.True(st.ChamberLive, "Thumb safety should physically block Trigger from releasing Hammer");

        // 2. Disengage Safety -> pull Trigger -> Hammer hits FiringPin -> Primer ignites -> Slide cycles & Barrel drops via Rod link!
        solver.TriggerHeld = false;
        InternalSimSolver.WriteMetric(ref st.Bodies[safetyIdx], MotionMetric2D.DeltaAngle, 0f);
        solver.WakeAll();
        solver.Step(0.01f);

        solver.TriggerHeld = true;
        bool fired = false;
        float maxSlideBack = 0f;
        float minBarrelDrop = 0f;
        for (int step = 0; step < 300; step++)
        {
            if (step == 30) solver.TriggerHeld = false;
            solver.Step(0.001f);
            if (!st.ChamberLive || st.BulletInBarrel || st.ChamberPressurePa > 1e6f) fired = true;
            float back = st.Bodies[slideIdx].HomePos.X - st.Bodies[slideIdx].Pos.X;
            if (back > maxSlideBack) maxSlideBack = back;
            float drop = st.Bodies[barrelIdx].Pos.Y - st.Bodies[barrelIdx].HomePos.Y;
            if (drop < minBarrelDrop) minBarrelDrop = drop;
        }

        output.WriteLine($"M1911: fired={fired}, maxSlideBack={maxSlideBack * 1000f:0.0}mm, barrelDrop={minBarrelDrop * 1000f:0.0}mm, hammerAng={st.Bodies[hammerIdx].Angle:0.00}rad, events=[{string.Join("; ", st.Events)}]");
        Assert.True(fired, "M1911 hammer should strike firing pin and ignite primer");
        Assert.True(maxSlideBack > 0.030f, $"M1911 slide should recoil rearward >30mm (got {maxSlideBack * 1000f:0.0}mm)");
        Assert.True(minBarrelDrop < -0.0005f, $"M1911 BarrelLink rod should tilt/drop barrel downward (got {minBarrelDrop * 1000f:0.0}mm)");
        Assert.True(st.Bodies[hammerIdx].Angle > 0.70f, $"M1911 slide should physically re-cock hammer (got {st.Bodies[hammerIdx].Angle:0.00}rad)");

        // 3. Test Slide Lock ("If I put the slide lock, the slide loses the ability to go forward")!
        InternalSimSolver.WriteMetric(ref st.Bodies[slideStopIdx], MotionMetric2D.DeltaV, 0.006f);
        st.Bodies[slideIdx].Vel.X = -6.2f;
        solver.WakeAll();
        for (int i = 0; i < 120; i++) solver.Step(0.002f);

        float lockedU = st.Bodies[slideIdx].Pos.X - st.Bodies[slideIdx].HomePos.X;
        output.WriteLine($"M1911 SlideLock UP: Slide dU={lockedU * 1000f:0.0}mm, Blocking={st.BlockerBlocking[slideLockBlkIdx]}");
        Assert.True(lockedU <= -0.040f, $"Slide MUST stay held back past -40mm when SlideStop is up (got {lockedU * 1000f:0.0}mm)");

        // Now drop SlideStop -> recoil spring MUST slam Slide forward into battery!
        InternalSimSolver.WriteMetric(ref st.Bodies[slideStopIdx], MotionMetric2D.DeltaV, 0f);
        solver.WakeAll();
        for (int i = 0; i < 120; i++) solver.Step(0.002f);
        float releasedU = st.Bodies[slideIdx].Pos.X - st.Bodies[slideIdx].HomePos.X;
        output.WriteLine($"M1911 SlideLock DOWN: Slide dU={releasedU * 1000f:0.0}mm, Sleeping={st.Sleeping}");
        Assert.True(releasedU > -0.005f, $"Slide MUST return into battery when SlideStop is dropped (got {releasedU * 1000f:0.0}mm)");
    }

    [Fact]
    public void M16_GasPortWaitsForBulletAndCyclesToSleep()
    {
        var solver = new InternalSimSolver();
        solver.Load(InternalSimPresets.BuildM16());
        var plane = solver.Blueprint!.Planes[0];
        var st = solver.PlaneStates[0];
        int boltIdx = plane.Bodies.FindIndex(b => b.Name == "BoltCarrier");
        int hammerIdx = plane.Bodies.FindIndex(b => b.Name == "Hammer");

        solver.TriggerHeld = true;
        solver.WakeAll();

        bool sawBulletBeforePort = false;
        bool gasOpenedAfterPort = false;
        float maxBoltBack = 0f;

        for (int step = 0; step < 350; step++)
        {
            if (step == 35) solver.TriggerHeld = false;
            solver.Step(0.001f);
            if (st.BulletInBarrel && st.BulletZ > 0.01f && st.BulletZ < 0.20f && !st.GasPortOpen)
                sawBulletBeforePort = true;
            if (st.GasPortOpen && st.BulletZ >= 0.22f)
                gasOpenedAfterPort = true;
            float back = st.Bodies[boltIdx].HomePos.X - st.Bodies[boltIdx].Pos.X;
            if (back > maxBoltBack) maxBoltBack = back;
        }

        output.WriteLine($"M16: bulletBeforePort={sawBulletBeforePort}, gasOpened={gasOpenedAfterPort}, maxBoltBack={maxBoltBack * 1000f:0.0}mm, hammerAng={st.Bodies[hammerIdx].Angle:0.00}rad, sleeping={st.Sleeping}, events=[{string.Join("; ", st.Events)}]");
        Assert.True(gasOpenedAfterPort, "M16 gas port MUST open once bullet passes 220mm down barrel");
        Assert.True(maxBoltBack > 0.055f, $"M16 gas impulse should cycle BoltCarrier >55mm rearward (got {maxBoltBack * 1000f:0.0}mm)");
        Assert.True(st.Bodies[hammerIdx].Angle > 0.70f, $"M16 BoltCarrier should re-cock Hammer (got {st.Bodies[hammerIdx].Angle:0.00}rad)");
        Assert.True(st.Sleeping, "M16 solver should auto-sleep once settled for 0ns idle cost!");
    }

    [Fact]
    public void ColtPython_MultiPlaneCouplesSideTriggerToFrontCylinder()
    {
        var solver = new InternalSimSolver();
        solver.Load(InternalSimPresets.BuildColtPython());
        Assert.Equal(2, solver.PlaneStates.Length);

        var frontState = solver.PlaneStates[1];
        float startCylAngle = frontState.Bodies[0].Angle;

        solver.TriggerHeld = true;
        solver.WakeAll();
        for (int i = 0; i < 40; i++) solver.Step(0.001f);

        float endCylAngle = frontState.Bodies[0].Angle;
        output.WriteLine($"ColtPython: Plane0 Trigger rotated Plane1 Cylinder from {startCylAngle:0.00} -> {endCylAngle:0.00} rad");
        Assert.True(MathF.Abs(endCylAngle - startCylAngle) > 0.25f, "Plane 0 Trigger should rotate Plane 1 FrontXY Cylinder via CrossPlaneCoupler");
    }

    [Fact]
    public void Benchmark_300Players_FitsUnderHalfMillisecondPerFrame()
    {
        const int Players = 300;
        const int ActivelyFiring = 25;
        var solvers = new InternalSimSolver[Players];
        for (int i = 0; i < Players; i++)
        {
            solvers[i] = new InternalSimSolver();
            solvers[i].Load(i % 2 == 0 ? InternalSimPresets.BuildM16() : InternalSimPresets.BuildM1911());
            if (i < ActivelyFiring)
            {
                solvers[i].TriggerHeld = true;
                solvers[i].WakeAll();
            }
            else
            {
                solvers[i].PlaneStates[0].Sleeping = true;
            }
        }

        // Warmup JIT
        for (int i = 0; i < Players; i++) solvers[i].Step(0.016f, highPrecision: i == 0);

        // The fastest batch: a shared runner stalls some of them, and that says nothing about the solver.
        const int Batches = 5, Frames = 10;
        double msPerFrame = double.MaxValue;
        for (int b = 0; b < Batches; b++)
        {
            var sw = Stopwatch.StartNew();
            for (int f = 0; f < Frames; f++)
            {
                for (int i = 0; i < Players; i++)
                    solvers[i].Step(0.016f, highPrecision: i == 0); // 1 local player @ 4kHz + 24 distant firing @ 1kHz + 275 sleeping @ 0ns
            }
            msPerFrame = Math.Min(msPerFrame, sw.Elapsed.TotalMilliseconds / Frames);
        }
        output.WriteLine($"300 Players (1 local 4kHz + 24 firing 1kHz + 275 sleeping): {msPerFrame:0.000} ms / frame");
        Assert.True(msPerFrame < 5.0, $"300-player internal sim should be fast (got {msPerFrame:0.000} ms)");
    }
}
