using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Machines;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Whether a move key drives a machine or walks away from it.</summary>
public sealed class MachineKeysTests : IDisposable
{
    private static readonly Vector2 None = default, W = new(0, 1), A = new(-1, 0);
    private readonly World _world = World.Create();
    private readonly Entity _machine, _player, _wheel, _lever;

    public MachineKeysTests()
    {
        _machine = _world.Create(new MachineComponent());
        _player = _world.Create(new MachineOperatorComponent { Machine = _machine });
        _wheel = _world.Create(new MachineControlComponent { Machine = _machine }, new SteeringControlComponent());
        _lever = _world.Create(new MachineControlComponent { Machine = _machine });
    }

    public void Dispose() => World.Destroy(_world);

    private ref MachineOperatorComponent Op => ref _player.Get<MachineOperatorComponent>();
    private bool Leaves(Vector2 keys) => MachineKeys.Leaves(_world, _player, keys);
    private void AddPedal() => _world.Create(new MachineControlComponent { Machine = _machine }, new PedalComponent { Kind = PedalKind.Gas });

    [Fact]
    public void AKeyStillDownFromTheWayThereDoesNotLeaveButANewOneDoes()
    {
        Assert.False(Leaves(W));
        Assert.False(Leaves(None));
        Assert.True(Leaves(W));
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public void AWheelInEitherHandTakesTheSideKeysUntilTheyAreUpAgain(bool other)
    {
        Leaves(None);
        if (other) Op.Held = _wheel;
        else Op.Grab = _wheel;
        Assert.Equal(_wheel, MachineKeys.Wheel(in Op));
        Assert.False(Leaves(A));
        (Op.Grab, Op.Held) = (Entity.Null, Entity.Null);
        Assert.False(Leaves(A));
        Assert.False(Leaves(None));
        Assert.True(Leaves(A));
    }

    [Fact]
    public void PedalsTakeTheOtherKeysOnlyWhileAHandHoldsSomething()
    {
        AddPedal();
        Leaves(None);
        Op.Held = _lever;
        Assert.False(Leaves(W));
        Leaves(None);
        Assert.True(Leaves(A)); // a lever has no use for it
        Op.Held = Entity.Null;
        Assert.True(Leaves(W));
    }

    [Fact]
    public void AWheelWithoutPedalsLeavesTheOtherKeysToWalk()
    {
        Leaves(None);
        Op.Grab = _wheel;
        Assert.False(Leaves(A));
        Assert.True(Leaves(A + W));
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public void AltZoomsOutAndInWhileEitherHandHoldsAndLettingGoOutThereLeaves(bool other)
    {
        Assert.True(MachineKeys.Look(ref Op, true));
        Assert.False(Op.Away); // nothing in hand
        if (other) Op.Held = _lever;
        else Op.Grab = _lever;
        Assert.True(MachineKeys.Look(ref Op, true));
        Assert.True(Op.Away);
        Assert.True(MachineKeys.Look(ref Op, false));
        Assert.True(Op.Away);
        Assert.True(MachineKeys.Look(ref Op, true));
        Assert.False(Op.Away);
        MachineKeys.Look(ref Op, true);
        (Op.Grab, Op.Held) = (Entity.Null, Entity.Null);
        Assert.False(MachineKeys.Look(ref Op, false));
    }

    [Fact]
    public void SomeoneHeldInPlaceStays()
    {
        _player.Add(new HeldInPlaceComponent());
        Leaves(None);
        Assert.False(Leaves(W));
    }
}
