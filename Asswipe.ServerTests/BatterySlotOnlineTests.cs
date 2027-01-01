using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Power;
using Xunit;

namespace Asswipe.ServerTests;

/// <summary>A battery bay drives its machine's net only while its battery holds charge.</summary>
[Collection(OnlineCollection.Name)]
public sealed class BatterySlotOnlineTests(OnlineServer online)
{
    [Fact]
    public void ADrainedOrRemovedBatteryStopsPoweringItsMachine()
    {
        const string net = "bay";
        var machine = online.Spawn("VendingMachine", new Vector3(0f, 0f, -0.9f));
        var bay = online.Spawn("FittedBatterySlot", new Vector3(0f, 1f, -0.9f));
        ref var fitted = ref bay.Get<MachineIndicatorComponent>();
        fitted.Machine = machine;
        fitted.Net = net;
        float Level() => machine.Get<BoardComponent>().Logic?.Level(net) ?? 0f;

        Assert.True(online.Until(() => Level() > 1f), $"a charged battery should power the net (level {Level()})");

        bay.Get<BatterySlotComponent>().StoredKwh = 0f;
        Assert.True(online.Until(() => Level() == 0f, 2), $"a drained battery still gives {Level()}");

        bay.Get<BatterySlotComponent>().StoredKwh = 1f;
        Assert.True(online.Until(() => Level() > 1f), "a recharged battery should power the net again");

        bay.Get<BatterySlotComponent>().HasBattery = false;
        Assert.True(online.Until(() => Level() == 0f, 2), $"an empty bay still gives {Level()}");
    }
}
