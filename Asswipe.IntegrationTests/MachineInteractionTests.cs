using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Machines;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Who may operate a machine, and when they must stop (entering and leaving rules, no physics or GPU).</summary>
public sealed class MachineInteractionTests : IDisposable
{
    private readonly World _world = World.Create();
    public void Dispose() => World.Destroy(_world);

    private Entity Machine(double x = 0, double z = 0, bool exclusive = true)
    {
        var t = new TransformComponent { Position = new Vector3D<double>(x, 0, z) };
        var m = new MachineComponent { Exclusive = exclusive, InteractRange = 1.8f, PickCenter = new Vector3(0, 1.2f, 0) };
        return _world.Create(t, m);
    }

    private Entity Character(double x = 1, double z = 0) =>
        _world.Create(new TransformComponent { Position = new Vector3D<double>(x, 0, z) });

    [Fact]
    public void ACharacterInReachEntersAndLeaves()
    {
        var machine = Machine(); var me = Character(1, 0);
        Assert.True(MachineInteraction.TryEnter(_world, me, machine, out _));
        Assert.Equal(machine, MachineInteraction.Operating(_world, me));
        Assert.Equal(me, machine.Get<MachineComponent>().Operator);

        MachineInteraction.Exit(_world, me);
        Assert.Equal(Entity.Null, MachineInteraction.Operating(_world, me));
        Assert.Equal(Entity.Null, machine.Get<MachineComponent>().Operator);
    }

    [Fact]
    public void ReachIsMeasuredAlongTheGroundNotUpThePanel()
    {
        var machine = Machine();
        var near = Character(1.7, 0);   // the pick point is 1.2 m up, but only the ground distance counts
        var far = Character(2.0, 0);
        Assert.True(MachineInteraction.TryEnter(_world, near, machine, out _));
        MachineInteraction.Exit(_world, near);
        Assert.False(MachineInteraction.TryEnter(_world, far, machine, out string why));
        Assert.Equal("out of reach", why);
    }

    [Fact]
    public void ReachGoesByTheMachinesOwnUp()
    {
        var machine = Machine();
        machine.Get<TransformComponent>().Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f); // on a wall: its up is +Z
        Entity At(double y, double z) => _world.Create(new TransformComponent { Position = new Vector3D<double>(0, y, z) });
        Assert.Null(MachineInteraction.WhyNot(_world, At(1, 2.5), machine));
        Assert.Equal("out of reach", MachineInteraction.WhyNot(_world, At(1, 6), machine));
        Assert.Equal("out of reach", MachineInteraction.WhyNot(_world, At(3, 0), machine));
    }

    [Fact]
    public void AnExclusiveMachineHasOneOperatorAtATime()
    {
        var machine = Machine();
        var a = Character(1, 0); var b = Character(-1, 0);
        Assert.True(MachineInteraction.TryEnter(_world, a, machine, out _));
        Assert.False(MachineInteraction.TryEnter(_world, b, machine, out string why));
        Assert.Equal("in use", why);
        MachineInteraction.Exit(_world, a);
        Assert.True(MachineInteraction.TryEnter(_world, b, machine, out _));
    }

    [Fact]
    public void ASharedMachineTakesTwoOperators()
    {
        var machine = Machine(exclusive: false);
        Assert.True(MachineInteraction.TryEnter(_world, Character(1, 0), machine, out _));
        Assert.True(MachineInteraction.TryEnter(_world, Character(-1, 0), machine, out _));
    }

    [Fact]
    public void ACharacterOperatesOnlyOneMachine()
    {
        var m1 = Machine(0, 0); var m2 = Machine(0.5, 0);
        var me = Character(1, 0);
        Assert.True(MachineInteraction.TryEnter(_world, me, m1, out _));
        Assert.False(MachineInteraction.TryEnter(_world, me, m2, out string why));
        Assert.Equal("already operating a machine", why);
    }

    [Fact]
    public void TheDeadAndTheLimpCannotOperate()
    {
        var machine = Machine();
        var dead = Character(); dead.Add(new DeadComponent("test"));
        Assert.Equal("dead", MachineInteraction.WhyNot(_world, dead, machine));

        var limp = Character(); limp.Add(new RagdollComponent { Mode = RagdollMode.Limp });
        Assert.Equal("ragdolled", MachineInteraction.WhyNot(_world, limp, machine));
    }

    [Fact]
    public void AnOperatorMustStopWhenKnockedOutOfRangeOrDying()
    {
        var machine = Machine();
        var me = Character(1, 0);
        MachineInteraction.TryEnter(_world, me, machine, out _);
        Assert.False(MachineInteraction.MustStop(me));

        me.Get<TransformComponent>().Position = new Vector3D<double>(5, 0, 0);
        Assert.True(MachineInteraction.MustStop(me));
        me.Get<TransformComponent>().Position = new Vector3D<double>(1, 0, 0);
        Assert.False(MachineInteraction.MustStop(me));

        me.Add(new DeadComponent("test"));
        Assert.True(MachineInteraction.MustStop(me));
    }

    [Fact]
    public void ADestroyedMachineReleasesItsOperator()
    {
        var machine = Machine();
        var me = Character();
        MachineInteraction.TryEnter(_world, me, machine, out _);
        _world.Destroy(machine);
        Assert.True(MachineInteraction.MustStop(me));
        MachineInteraction.Exit(_world, me);
        Assert.Equal(Entity.Null, MachineInteraction.Operating(_world, me));
    }
}
