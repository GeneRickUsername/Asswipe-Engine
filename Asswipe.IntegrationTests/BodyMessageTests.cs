using Silk.NET.Maths;
using System.Numerics;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using LiteNetLib.Utils;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The messages that let clients work out shots and deaths arrive as they were sent.</summary>
public sealed class BodyMessageTests
{
    private static T Send<T>(T message) where T : INetworkMessage, new()
    {
        var writer = new NetDataWriter();
        message.Serialize(writer);
        var read = new T();
        var reader = new NetDataReader(writer.CopyData());
        read.Deserialize(reader);
        Assert.Equal(0, reader.AvailableBytes);
        return read;
    }

    [Fact]
    public void ADeathReport()
    {
        var sent = new BodyStateMessage { BodyNetId = 12, Dead = true, Cause = "blood loss" };
        Assert.Equal(sent, Send(sent));
    }

    [Fact]
    public void AShot()
    {
        var sent = new ShotFiredMessage { ShooterNetId = 7, Origin = new Vector3D<double>(3000.0001, 2, 3), Direction = Vector3.UnitZ, Ammo = "Pistol9mm", ShotIndex = 4 };
        Assert.Equal(sent, Send(sent));
    }
}
