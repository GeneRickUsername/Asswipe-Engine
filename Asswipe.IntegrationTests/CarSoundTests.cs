using System.Numerics;
using Asswipe.Client.Audio;
using Asswipe.Client.Audio.Synth;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.YAML;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What wheels, brakes, springs and feet sound like, and on what.</summary>
[Collection("Game")]
public sealed class CarSoundTests
{
    private const float Tick = 1f / 60f;
    private static readonly CarSoundsPrototype Rules = new();

    private static PrototypeManager Load()
    {
        var core = new Core();
        core.Initialize(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Audio"));
        return core.PrototypeManager;
    }

    [Fact]
    public void EveryGroundHasItsOwnStepAndWheels()
    {
        var protos = Load();
        var rules = protos.Index<CarSoundsPrototype>(CarSoundsPrototype.DefaultId);
        foreach (var loop in new[] { rules.Roll, rules.Skid, rules.Brake, rules.Squeal }) Assert.True(protos.TryIndex<SoundPrototype>(loop.Id!) is { Loop: true }, $"'{loop}' doesn't go on.");
        foreach (var once in new[] { rules.Thud, rules.Stop, rules.Creak }) Assert.True(protos.TryIndex<SoundPrototype>(once.Id!) is { Loop: false }, $"'{once}' never ends.");

        var grounds = protos.Index<AcousticsPrototype>(AcousticsPrototype.DefaultId).GroundSurfaces;
        var steps = new HashSet<string>();
        foreach (var layer in Enum.GetValues<GroundLayer>())
        {
            var material = protos.Index<AcousticMaterialPrototype>(grounds[layer].Id!);
            Assert.True(steps.Add(material.Footstep.Id!), $"{layer} sounds like another.");
            Assert.NotNull(protos.TryIndex<SoundPrototype>(material.Footstep.Id!));
            Assert.True(protos.TryIndex<SoundPrototype>(material.Roll.Id!) is { Loop: true } && protos.TryIndex<SoundPrototype>(material.Skid.Id!) is { Loop: true }, $"{layer} has no wheels.");
        }
    }

    [Fact]
    public void TheGroundIsWhatIsDrawnThere()
    {
        BiomePrototype[] biomes = [new() { Ground = GroundLayer.Sand, Precipitation = 0.05f, Temperature = 105 }, new() { Ground = GroundLayer.Gravel, Precipitation = 0.25f, Temperature = -75 }];
        Assert.Equal(GroundLayer.Sand, GroundCover.Of(new GroundPoint(10f, 0.1f, 0.8f), 1f, -0.1f, biomes));
        Assert.Equal(GroundLayer.Gravel, GroundCover.Of(new GroundPoint(10f, 0.2f, 0.3f), 1f, -0.1f, biomes));
        Assert.Equal(GroundLayer.Rock, GroundCover.Of(new GroundPoint(10f, 0.1f, 0.8f), 0.7f, -0.1f, biomes));
        Assert.Equal(GroundLayer.Rock, GroundCover.Of(new GroundPoint(-9f, 0.1f, 0.8f), 1f, 0.1f, biomes));
        Assert.Equal(GroundLayer.Soil, GroundCover.Of(new GroundPoint(10f, 0.1f, 0.8f), 1f, -0.1f, []));
    }

    /// <summary>A step that has a note sounds like a toy: no narrow band may stand out of it.</summary>
    [Theory]
    [InlineData("StepConcrete")]
    [InlineData("StepRock")]
    [InlineData("StepSoil")]
    [InlineData("StepGrass")]
    [InlineData("StepLeaves")]
    [InlineData("StepSand")]
    [InlineData("StepGravel")]
    [InlineData("StepSnow")]
    public void AStepHasNoNote(string id)
    {
        var made = new SoundFactory(new ClipLibrary(_ => { }), seed: 3).Build(Load().Index<SoundPrototype>(id))!;
        var wave = new float[AudioFormat.SampleRate / 2];
        made.Render(wave);
        // A third of an octave at a time, from where notes are clear.
        const int parts = 12;
        for (float low = 400f; low < 5000f; low *= MathF.Pow(2f, 1f / 3f))
        {
            var power = new float[parts];
            for (int i = 0; i < parts; i++) power[i] = Power(wave, low * MathF.Pow(2f, i / (3f * parts)));
            Assert.True(power.Max() < power.Sum() * 0.6f, $"{id} rings near {low:0} Hz.");
        }
    }

    /// <summary>How much of a pitch there is (Goertzel).</summary>
    private static float Power(float[] wave, float hertz)
    {
        float turn = 2f * MathF.Cos(MathF.Tau * hertz / AudioFormat.SampleRate), a = 0f, b = 0f;
        foreach (float v in wave) (a, b) = (v + turn * a - b, a);
        return a * a + b * b - turn * a * b;
    }

    [Fact]
    public void FasterIsLouderAndASquealComesJustBeforeItStands()
    {
        Assert.Equal(0f, Rules.RollLevel(0f));
        Assert.True(Rules.RollLevel(20f) > Rules.RollLevel(5f) && Rules.RollLevel(5f) > 0.2f);
        Assert.Equal(0f, Rules.SkidLevel(0f, 20f));
        Assert.True(Rules.SkidLevel(1f, 12f) > Rules.SkidLevel(1f, 0f) && Rules.SkidLevel(1f, 0f) > 0f);
        Assert.Equal(0f, Rules.BrakeLevel(0f, 20f));
        Assert.Equal(0f, Rules.SquealLevel(1f, 0f));
        Assert.Equal(0f, Rules.SquealLevel(1f, 15f));
        Assert.True(Rules.SquealLevel(1f, 2f) > 0.9f);
    }

    private static (int Thuds, int Stops, int Creaks) Ride(Func<float, float> drop, float seconds = 2f)
    {
        var spring = new SpringStroke();
        var (thuds, stops, creaks) = (0, 0, 0);
        for (float t = 0f; t < seconds; t += Tick)
        {
            var heard = spring.Step(Rules, drop(t), 0.05f, Tick);
            Assert.InRange(MathF.Max(heard.Thud, MathF.Max(heard.Stop, heard.Creak)), 0f, 1f);
            if (heard.Thud > 0f) thuds++;
            if (heard.Stop > 0f) stops++;
            if (heard.Creak > 0f) creaks++;
        }
        return (thuds, stops, creaks);
    }

    [Fact]
    public void SpringsAreHeardWhenTheyWork()
    {
        Assert.Equal((0, 0, 0), Ride(_ => 0.2f));
        // Small bumps, and a report from the server that puts the car a little higher.
        Assert.Equal((0, 0, 0), Ride(t => 0.2f + 0.01f * MathF.Sin(t * 20f)));
        Assert.Equal((0, 0, 0), Ride(t => t < 1f ? 0.2f : 0.17f));
        // It lands: softly enough for the spring, and too hard for it.
        Assert.Equal((1, 0, 0), Ride(t => Math.Clamp(0.4f - (t - 1f) * 2f, 0.15f, 0.4f)));
        Assert.Equal((0, 1, 0), Ride(t => Math.Clamp(0.4f - (t - 1f) * 3f, 0.05f, 0.4f)));
        // It rocks slowly.
        var rocks = Ride(t => 0.2f + 0.08f * MathF.Sin(t * 4f), 4f);
        Assert.Equal((0, 0), (rocks.Thuds, rocks.Stops));
        Assert.InRange(rocks.Creaks, 3, 6);
    }
}
