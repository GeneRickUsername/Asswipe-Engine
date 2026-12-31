using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;
using LiteNetLib.Utils;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Breathing: what lungs get from the air and what ends up in the blood.</summary>
public sealed class BreathTests
{
    private const float Normal = 101.325f;
    private static readonly LungPrototype Human = new();

    private static Lung[] Pair(float left = 1f, float right = 1f) => [new(Human, left), new(Human, right)];
    private static Air Good(float pressure = Normal) => Air.Of(pressure, 15f, Blocks.Breathable);
    private static float Solubility(string gas) => gas == "CarbonDioxide" ? 0.57f : 0f;

    [Theory]
    [InlineData(101.325, 1, 1, 1.0)]
    [InlineData(56, 1, 1, 0.62)] // 5 km up
    [InlineData(56, 0.5, 0.5, 0.31)]
    [InlineData(101.325, 1, 0, 0.5)] // one lung gone
    [InlineData(20, 1, 1, 0.0)]
    [InlineData(0, 1, 1, 0.0)]
    public void ThinAirAndHurtLungsMultiply(double pressure, double left, double right, double share) =>
        Assert.Equal((float)share, Breath.Share(Pair((float)left, (float)right), Good((float)pressure)), 0.01f);

    [Fact]
    public void BadAirFillsTheBloodAndCleanAirClearsIt()
    {
        var blood = new FluidContainer { Capacity = 7f };
        var stale = Air.Of(Normal, 15f, new Dictionary<string, float> { ["Nitrogen"] = 0.75f, ["Oxygen"] = 0.2f, ["CarbonDioxide"] = 0.05f });
        void Breathe(Air air, int seconds) { for (int i = 0; i < seconds; i++) Breath.IntoBlood(blood, 5f, air, Pair(), 0.3f, 1f, Normal, Solubility); }
        Breathe(stale, 60);
        Assert.Equal(5f * 0.57f * 0.05f, blood.Get("CarbonDioxide"), 0.001f);
        Breathe(Good(), 60);
        Assert.Equal(0f, blood.Get("CarbonDioxide"), 0.001f);
        Assert.Equal(0f, blood.Get("Oxygen")); // the blood's saturation stands for it
    }

    [Fact]
    public void HurtLungsLeaveCarbonDioxideInTheBlood()
    {
        float After(float works)
        {
            var blood = new FluidContainer { Capacity = 7f };
            for (int i = 0; i < 120; i++) Breath.IntoBlood(blood, 5f, Good(), Pair(works, works), 3f, 1f, Normal, Solubility);
            return blood.Get("CarbonDioxide");
        }
        Assert.Equal(0f, After(1f), 1e-4f);
        Assert.True(After(0.3f) > After(0.6f) && After(0.6f) > 0.05f, $"{After(0.3f)}, {After(0.6f)}");
    }

    /// <summary>Seconds that a held breath lasts, at so many litres a minute.</summary>
    private static int Lasts(float wants, float outside = Normal, bool covered = false, bool awake = true)
    {
        var b = new BreathingComponent { AirShare = 0f, Wants = wants };
        int seconds = 0;
        while (seconds < 1000 && Breath.Hold(ref b, Human.RestUse, 1f, awake, covered, outside, 1f)) seconds++;
        return seconds;
    }

    [Fact]
    public void AHeldBreathLastsThreeMinutesAtRest()
    {
        Assert.InRange(Lasts(Human.RestUse), 178, 181);
        // As WalkOxygen of the limbs has it, and flailing.
        float walking = 0.03f * 60f * Human.LitresPerEffort;
        Assert.InRange(Lasts(Human.RestUse + walking), 50, 56);
        Assert.InRange(Lasts(Human.RestUse + 2.5f * walking), 24, 28);
    }

    [Fact]
    public void SpaceTakesTheBreathOfAnOpenMouth()
    {
        Assert.Equal(0, Lasts(Human.RestUse, outside: 0f));
        Assert.InRange(Lasts(Human.RestUse, outside: 0f, covered: true), 178, 181);
        Assert.Equal(0, Lasts(Human.RestUse, awake: false));
    }

    [Fact]
    public void GoodAirFillsTheLungsAgain()
    {
        var b = new BreathingComponent { Held = 0f, AirShare = 1f };
        for (int i = 0; i < 4; i++) Assert.False(Breath.Hold(ref b, Human.RestUse, 1f, true, false, Normal, 1f));
        Assert.Equal(1f, b.Held);
    }

    [Fact]
    public void TheAirArrivesAsItWasSent()
    {
        var writer = new NetDataWriter();
        new AirMessage { BodyNetId = 9, Air = Good(80f) }.Serialize(writer);
        var reader = new NetDataReader(writer.CopyData());
        var read = new AirMessage();
        read.Deserialize(reader);
        Assert.Equal((0, 9u, 80f), (reader.AvailableBytes, read.BodyNetId, read.Air.Pressure));
        Assert.Equal(Good(80f).PressureOf("Oxygen"), read.Air.PressureOf("Oxygen"));
    }
}
