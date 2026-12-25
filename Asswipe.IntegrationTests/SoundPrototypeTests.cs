using System.Collections;
using System.Numerics;
using Arch.Core;
using Asswipe.Client.Audio;
using Asswipe.Client.Audio.Synth;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The shipped sounds, surfaces and cues: they load, point at each other correctly, and make a noise.</summary>
[Collection("Game")]
public sealed class SoundPrototypeTests
{
    private static PrototypeManager Load()
    {
        var core = new Core();
        core.Initialize(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Audio"));
        return core.PrototypeManager;
    }

    /// <summary>Every sound id in a prototype's fields and tables.</summary>
    private static IEnumerable<string> SoundsIn(object prototype)
    {
        foreach (var field in prototype.GetType().GetFields())
        {
            object value = field.GetValue(prototype);
            if (value is ProtoId<SoundPrototype> { IsValid: true } id) yield return id.Id;
            if (value is IDictionary table)
                foreach (object entry in table.Values)
                    if (entry is ProtoId<SoundPrototype> { IsValid: true } listed) yield return listed.Id;
        }
    }

    [Fact]
    public void EveryCueAndSurfaceNamesSomethingThatExists()
    {
        var protos = Load();
        var cues = protos.Index<SoundCuesPrototype>(SoundCuesPrototype.DefaultId);
        var acoustics = protos.Index<AcousticsPrototype>(AcousticsPrototype.DefaultId);
        var materials = protos.EnumeratePrototypes<AcousticMaterialPrototype>().ToList();
        Assert.NotEmpty(materials);
        Assert.NotEmpty(cues.Wounds);
        Assert.NotEmpty(cues.StepDone);

        var water = protos.Index<WaterSoundsPrototype>(WaterSoundsPrototype.DefaultId);
        Assert.Equal(13, SoundsIn(water).Count());
        foreach (var loop in new[] { water.Rumble, water.OpenSea, water.Surf }) Assert.True(protos.Index<SoundPrototype>(loop.Id!).Loop);

        foreach (string id in SoundsIn(cues).Concat(SoundsIn(water)).Concat(materials.SelectMany(SoundsIn)))
            Assert.True(protos.TryIndex<SoundPrototype>(id) != null, $"No sound '{id}'.");
        foreach (var id in acoustics.BrushSurfaces.Values.Concat(acoustics.MaterialSurfaces.Values).Append(acoustics.DefaultSurface))
            Assert.True(protos.TryIndex<AcousticMaterialPrototype>(id.Id) != null, $"No acoustic material '{id}'.");
    }

    [Fact]
    public void EverySoundIsHeardAndEnds()
    {
        var protos = Load();
        var warnings = new List<string>();
        var factory = new SoundFactory(new ClipLibrary(warnings.Add), seed: 1);
        var sounds = protos.EnumeratePrototypes<SoundPrototype>().ToList();
        Assert.NotEmpty(sounds);
        foreach (var sound in sounds)
        {
            var generator = factory.Build(sound);
            Assert.True(generator != null, $"{sound.ID} has nothing to play.");
            float peak = 0f;
            bool going = true;
            for (int block = 0; block < 5 * AudioFormat.SampleRate / 256 && going; block++)
            {
                var buffer = new float[256];
                going = generator.Render(buffer);
                foreach (float v in buffer)
                {
                    Assert.True(float.IsFinite(v), $"{sound.ID} blew up.");
                    peak = MathF.Max(peak, MathF.Abs(v));
                }
            }
            Assert.True(peak is > 0.01f and < 4f, $"{sound.ID} peaks at {peak}.");
            Assert.True(going == sound.Loop, $"{sound.ID} {(going ? "never ends" : "stops, but is meant to loop")}.");
        }
        Assert.Empty(warnings);
    }

    [Fact]
    public void AWorldRayTellsWhichBrushItHit()
    {
        var world = World.Create();
        world.Create(new MapBrushComponent { Size = new Vector3(1f) }, new TransformComponent { Position = new Vector3D<double>(0, 0, 9) });
        var near = world.Create(new MapBrushComponent { Size = new Vector3(1f) }, new TransformComponent { Position = new Vector3D<double>(0, 0, 5) });
        Assert.True(new MapCollisionQuery(world, new BlockCatalog(_ => null)).RaycastWorld(Vector3.Zero, Vector3.UnitZ, 50f, out var hit));
        Assert.Equal(near, hit.Surface);
        Assert.Equal(4.5f, hit.Distance, 3);
        World.Destroy(world);
    }
}
