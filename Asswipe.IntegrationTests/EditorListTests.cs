using System.Numerics;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Machines;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What the editors' lists and fields take, and which of two sockets with the same name counts.</summary>
public sealed class EditorListTests
{
    [Fact]
    public void TypingLeavesOnlyMatches()
    {
        string[] names = ["PlayerHand", "HandAxe", "Sword", "hand"];
        Assert.Equal([1, 3, 0], SearchMenu.Find(names, " HAND "));
        Assert.Equal([0, 1, 2, 3], SearchMenu.Find(names, ""));
        Assert.Empty(SearchMenu.Find(names, "bow"));
    }

    [Fact]
    public void AFieldTakesNumbersInItsUnitAndNothingElse()
    {
        float length = 0.012f;
        var row = new PropertyTable.Row("Length", () => $"{length * 1000f:0.#} mm", v => length = v);
        Assert.True(PropertyTable.Apply(row, "25"));
        Assert.Equal(0.025f, length, 5);
        Assert.True(PropertyTable.Apply(row, "3 cm"));
        Assert.Equal(0.03f, length, 5);
        Assert.False(PropertyTable.Apply(row, "long"));
        Assert.Equal(0.03f, length, 5);
    }

    [Fact]
    public void AnAuthoredSocketWinsOverTheModels()
    {
        PanelSocket mine = PanelSocketAuthoring.At("Front", new(0f, 1f, 0f), Quaternion.Identity);
        PanelSocket model = PanelSocketAuthoring.At("front", new(0f, 2f, 0f), Quaternion.Identity), other = PanelSocketAuthoring.At("Back", default, Quaternion.Identity);
        Assert.Equal([mine, other], PanelSockets.Together([mine], [model, other]));
        Assert.Equal([model, other], PanelSockets.Together([], [model, other]));
    }

    [Fact]
    public void ASocketKeepsItsTurn()
    {
        var turn = Quaternion.CreateFromYawPitchRoll(0.7f, -0.4f, 0.2f);
        var socket = PanelSocketAuthoring.At("Front", default, turn);
        Assert.True(MathF.Abs(Quaternion.Dot(turn, PanelSocketAuthoring.RotationOf(in socket))) > 0.9999f);
    }
}
