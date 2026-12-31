using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Furniture;
using Xunit;

namespace Asswipe.ServerTests;

/// <summary>Sitting on a server: a player asks, the server decides, and everyone sees who sits where.</summary>
[Collection(OnlineCollection.Name)]
public sealed class ChairOnlineTests(OnlineServer online)
{
    private bool SeenSitting => online.Seen<SeatedComponent>(online.IdOf(online.Player)) != null;

    [Fact]
    public void APlayerSitsDownAndGetsUp()
    {
        var chair = online.Spawn("Chair", new Vector3(0f, 0f, 0.9f));
        Assert.True(online.Until(() => online.Seen<ChairComponent>(online.IdOf(chair)) != null));
        online.Send(new ChairUseMessage { Chair = online.IdOf(chair) });
        Assert.True(online.Until(() => SeenSitting));
        Assert.Equal(online.Player, online.System<ChairSystem>().Sitter(chair));
        online.Run(3);
        Assert.Equal(MovementMode.Sit, online.Player.Get<CombatMovementComponent>().Mode);

        online.Send(new ChairUseMessage { Chair = 0 });
        Assert.True(online.Until(() => !SeenSitting));
        Assert.False(online.Player.Has<HeldInPlaceComponent>());
    }

    [Fact]
    public void AChairOutOfReachIsRefused()
    {
        var chair = online.Spawn("Chair", new Vector3(0f, 0f, 9f));
        online.Send(new ChairUseMessage { Chair = online.IdOf(chair) });
        online.Run(10);
        Assert.False(online.Player.Has<SeatedComponent>());
    }
}
