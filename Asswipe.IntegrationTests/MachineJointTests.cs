using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Machines;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The 1-DOF joints of machine controls: springs, stops, detents, inertia, grabbing, button hysteresis.</summary>
public sealed class MachineJointTests
{
    private const float Dt = 1f / 60f;

    private static void Run(ref MachineControlComponent c, float seconds)
    {
        for (float t = 0; t < seconds; t += Dt) MachineJoint.Step(ref c, Dt);
    }

    private static MachineControlComponent Lever(float spring = 6f) => new()
    {
        Kind = ControlKind.Lever,
        Min = 0f,
        Max = 70f,
        Rest = 0f,
        Spring = spring,
        Damping = 4f,
        Inertia = 1f,
    };

    [Fact]
    public void SpringReturnsALeverToRestAndItNeverLeavesItsStops()
    {
        var c = Lever();
        MachineJoint.Initialize(ref c);
        c.Value = 60f;
        Run(ref c, 8f);
        Assert.InRange(c.Value, 0f, 0.5f);

        c.Grabbed = true; c.Target = 500f; // a hand pulling far past the end
        Run(ref c, 2f);
        Assert.Equal(70f, c.Value, 3);
        Assert.Equal(0f, c.Velocity, 3);
    }

    [Fact]
    public void WithoutASpringALeverStaysWhereItIsLeft()
    {
        var c = Lever(spring: 0f);
        MachineJoint.Initialize(ref c);
        c.Grabbed = true; c.Target = 40f;
        Run(ref c, 3f);
        Assert.InRange(c.Value, 39.5f, 40.5f);
        c.Grabbed = false;
        Run(ref c, 3f);
        Assert.InRange(c.Value, 38f, 41f);
    }

    [Fact]
    public void ADetentCatchesAControlLetGoNearIt()
    {
        var c = Lever(spring: 0f);
        c.Detents = new[] { 0f, 35f, 70f };
        MachineJoint.Initialize(ref c);
        c.Value = 33f; // inside the 35 detent's band (5 percent of 70 = 3.5)
        Run(ref c, 4f);
        Assert.Equal(35f, c.Value, 1);
        Assert.Equal(1, MachineJoint.StepOf(in c, c.Value));
    }

    [Fact]
    public void AHeavyWheelKeepsSpinningAfterReleaseAndSlowsDown()
    {
        var c = new MachineControlComponent { Kind = ControlKind.Rotary, Multiturn = true, Spring = 0f, Damping = 0.5f, Inertia = 4f };
        MachineJoint.Initialize(ref c);
        c.Velocity = 360f;
        Run(ref c, 1f);
        float after1 = c.Value;
        Assert.True(after1 > 200f, $"wheel should coast, was {after1}");
        Assert.True(c.Velocity < 360f && c.Velocity > 0f);
        Run(ref c, 80f); // velocity decays as exp(-damping/inertia * t) = exp(-10)
        Assert.True(c.Velocity < 1f, "friction slows it eventually");
        Assert.True(c.Value > 360f, "a multiturn rotary is not clamped");
    }

    [Fact]
    public void AStiffButtonStaysStableAtOneFrameStep()
    {
        var c = new MachineControlComponent { Kind = ControlKind.Button, Min = 0f, Max = 0.006f, Spring = 40f, Damping = 8f, Inertia = 0.02f, GrabStiffness = 4000f };
        MachineJoint.Initialize(ref c);
        c.Grabbed = true; c.Target = 0.006f;
        Run(ref c, 0.5f);
        Assert.InRange(c.Value, 0f, 0.006f);
        Assert.True(float.IsFinite(c.Value));
    }

    [Fact]
    public void ButtonHysteresisGivesOnePressAndOneRelease()
    {
        var c = new MachineControlComponent { Kind = ControlKind.Button, Min = 0f, Max = 10f };
        MachineJoint.Initialize(ref c);
        int presses = 0, releases = 0;
        foreach (float v in new[] { 0f, 5f, 7.9f, 8.1f, 7f, 6f, 5.1f, 4.9f, 9f, 3f })
        {
            c.Value = v;
            int e = MachineJoint.UpdatePressed(ref c);
            if (e > 0) presses++; else if (e < 0) releases++;
        }
        Assert.Equal(2, presses);   // 8.1 and again at 9 after the release at 4.9
        Assert.Equal(2, releases);  // 4.9 and 3
    }

    [Fact]
    public void ALatchingSwitchTogglesOncePerPush()
    {
        var c = new MachineControlComponent { Kind = ControlKind.Switch, Min = 0f, Max = 10f, Latching = true };
        MachineJoint.Initialize(ref c);
        foreach (float v in new[] { 9f, 9.5f, 4f }) { c.Value = v; MachineJoint.UpdatePressed(ref c); }
        Assert.True(c.Pressed);
        foreach (float v in new[] { 9f, 4f }) { c.Value = v; MachineJoint.UpdatePressed(ref c); }
        Assert.False(c.Pressed);
    }

    [Fact]
    public void SteppedControlsQuantiseBothWays()
    {
        var c = new MachineControlComponent { Kind = ControlKind.Rotary, Min = 0f, Max = 100f, Steps = 5 };
        Assert.Equal(0, MachineJoint.StepOf(in c, 0f));
        Assert.Equal(2, MachineJoint.StepOf(in c, 50f));
        Assert.Equal(4, MachineJoint.StepOf(in c, 100f));
        Assert.Equal(75f, MachineJoint.ValueOfStep(in c, 3));
    }

    [Fact]
    public void ANonFiniteStepIsIgnored()
    {
        var c = Lever();
        MachineJoint.Initialize(ref c);
        c.Value = 10f;
        MachineJoint.Step(ref c, float.NaN);
        MachineJoint.Step(ref c, -1f);
        Assert.Equal(10f, c.Value);
    }
}
