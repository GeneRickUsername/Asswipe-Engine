using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Network.Messages;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What the server accepts from a client at a machine (no sockets, physics or GPU).</summary>
public sealed class MachineAuthorityTests : IDisposable
{
    private readonly World _world = World.Create();
    private readonly MachineAuthority _authority = new();
    private readonly Entity _machine, _lever, _button, _me;

    public MachineAuthorityTests()
    {
        _machine = _world.Create(At(0), new MachineComponent());
        _lever = _world.Create(new MachineControlComponent { Machine = _machine, Index = 0, Min = -20f, Max = 20f });
        _button = _world.Create(new MachineControlComponent { Machine = _machine, Index = 1, Kind = ControlKind.Button, Min = 0f, Max = 0.01f });
        _me = _world.Create(At(1));
    }

    public void Dispose() => World.Destroy(_world);

    private static TransformComponent At(double x) =>
        new() { Position = new Vector3D<double>(x, 0, 0), Rotation = Quaternion.Identity, Scale = Vector3.One };

    private static MachineInputMessage Holding(sbyte control, float target) =>
        new() { MachineNetId = 1, Grab = control, Hover = control, Target = target };

    private float Target(Entity control) => control.Get<MachineControlComponent>().Target;
    private bool Grabbed(Entity control) => control.Get<MachineControlComponent>().Grabbed;

    [Fact]
    public void AWildTargetIsClampedAndCannotTeleportTheControl()
    {
        _authority.Apply(_world, _me, _machine, Holding(0, 1e9f), 1.0);
        Assert.True(Grabbed(_lever));
        Assert.InRange(Target(_lever), 0.1f, 8f); // one message's worth of travel
        _authority.Apply(_world, _me, _machine, Holding(0, float.NaN), 1.1);
        Assert.True(float.IsFinite(Target(_lever)));
        _authority.Apply(_world, _me, _machine, Holding(0, 1e9f), 2.0);
        Assert.Equal(20f, Target(_lever));
    }

    [Fact]
    public void AClickShorterThanATickStillPressesTheButton()
    {
        _authority.Apply(_world, _me, _machine, Holding(1, 0.01f), 1.0);
        _authority.Apply(_world, _me, _machine, Holding(-1, 0f), 1.0);
        Assert.True(Grabbed(_button));
        _authority.Tick(_world, 1.0 + MachineAuthority.MinimumHold);
        Assert.False(Grabbed(_button));
    }

    [Fact]
    public void SomeoneOutOfReachIsRefusedAndASecondHandCannotTakeAHeldControl()
    {
        var far = _world.Create(At(9));
        _authority.Apply(_world, far, _machine, Holding(0, 5f), 1.0);
        Assert.False(far.Has<MachineOperatorComponent>());
        Assert.False(Grabbed(_lever));

        _machine.Get<MachineComponent>().Exclusive = false;
        var other = _world.Create(At(-1));
        _authority.Apply(_world, _me, _machine, Holding(0, 5f), 1.0);
        _authority.Apply(_world, other, _machine, Holding(0, -5f), 1.0);
        Assert.Equal(Entity.Null, other.Get<MachineOperatorComponent>().Grab);
        Assert.True(Target(_lever) > 0f);
    }

    [Fact]
    public void LeavingLetsGo()
    {
        _authority.Apply(_world, _me, _machine, Holding(0, 5f), 1.0);
        _authority.Apply(_world, _me, Entity.Null, new MachineInputMessage { Grab = -1, Hover = -1 }, 1.5);
        Assert.False(_me.Has<MachineOperatorComponent>());
        Assert.False(Grabbed(_lever));
    }

    [Fact]
    public void AHandLeftOnALeverHoldsItWhileTheOtherPressesAButton()
    {
        _authority.Apply(_world, _me, _machine, Holding(0, 5f), 1.0);
        float at = Target(_lever);
        // The hands are switched, then the new one presses.
        _authority.Apply(_world, _me, _machine, new MachineInputMessage { MachineNetId = 1, Held = 0, HeldTarget = at }, 1.5);
        _authority.Tick(_world, 3.0);
        Assert.True(Grabbed(_lever));
        _authority.Apply(_world, _me, _machine, new MachineInputMessage { MachineNetId = 1, Grab = 1, Target = 0.01f, Held = 0, HeldTarget = at }, 3.1);
        var op = _me.Get<MachineOperatorComponent>();
        Assert.True(Grabbed(_lever) && Grabbed(_button));
        Assert.Equal((_button, _lever), (op.Grab, op.Held));
        Assert.Equal(at, Target(_lever), 3);

        // Switched back, and let go.
        _authority.Apply(_world, _me, _machine, new MachineInputMessage { MachineNetId = 1 }, 4.0);
        Assert.False(Grabbed(_lever) || Grabbed(_button));
    }

    [Fact]
    public void LeavingLetsGoWithBothHands()
    {
        _authority.Apply(_world, _me, _machine, new MachineInputMessage { MachineNetId = 1, Grab = 1, Target = 0.01f, Held = 0, HeldTarget = 5f }, 1.0);
        Assert.True(Grabbed(_lever) && Grabbed(_button));
        MachineInteraction.Exit(_world, _me);
        Assert.False(Grabbed(_lever) || Grabbed(_button));
    }

    [Fact]
    public void AFootPressesAPedalAllTheWayAndNothingElse()
    {
        var gas = _world.Create(new MachineControlComponent { Machine = _machine, Index = 2, Max = 18f }, new PedalComponent());
        var drives = new MachineInputMessage { MachineNetId = 1, Grab = 0, Target = 5f, Foot = 2 };
        // Standing up nobody can.
        _authority.Apply(_world, _me, _machine, drives, 1.0);
        Assert.False(Grabbed(gas));

        _me.Add(new SeatedComponent());
        _authority.Apply(_world, _me, _machine, drives, 1.1);
        _authority.Apply(_world, _me, _machine, drives, 2.0);
        Assert.True(Grabbed(gas) && Grabbed(_lever));
        Assert.Equal(18f, Target(gas));
        Assert.Equal(gas, _me.Get<MachineOperatorComponent>().Foot);

        drives.Foot = 1; // no pedal
        _authority.Apply(_world, _me, _machine, drives, 3.0);
        Assert.False(Grabbed(gas) || Grabbed(_button));

        drives.Foot = 2;
        _authority.Apply(_world, _me, _machine, drives, 4.0);
        MachineInteraction.Exit(_world, _me);
        Assert.False(Grabbed(gas));
    }

    [Fact]
    public void TheRightLegDrivesOrElseTheLeft()
    {
        _me.Add(new SeatedComponent());
        _me.Add(new LimbConditionComponent());
        Assert.Equal(Limb.LegR, Pedals.Foot(_me));
        _me.Get<LimbConditionComponent>().WorksLegR = 0f;
        Assert.Equal(Limb.LegL, Pedals.Foot(_me));
        _me.Get<LimbConditionComponent>().WorksLegL = 0f;
        Assert.Null(Pedals.Foot(_me));
    }

    [Fact]
    public void KeysTurnTheWheelToTheSideAndBack()
    {
        Assert.Equal(-10f, SteeringControlComponent.Toward(0f, -1f, -120f, 120f, 10f));
        Assert.Equal(120f, SteeringControlComponent.Toward(115f, 1f, -120f, 120f, 10f));
        Assert.Equal(-5f, SteeringControlComponent.Toward(-15f, 0f, -120f, 120f, 10f));
    }
}
