using System.Numerics;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Globs;
using Asswipe.IntegrationTests.Scenarios;
using Asswipe.Shared.Prototypes.Spills;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The shape rules of spilled liquid: how patches grow into one skin, and how each one wobbles.</summary>
public sealed class GlobTests
{
    private static readonly SpillLookPrototype Look = new();
    private static readonly (Vector4 Skin, Vector4 Look) K = GlobField.Constants(Look);

    private static GpuPuddle[] Linked(params GpuPuddle[] puddles)
    {
        new GlobLinker().Link(puddles, Look.PoolDepth);
        return puddles;
    }

    [Fact]
    public void ALonePatchIsAsWideAsItsRadius()
    {
        var one = Linked(GlobChecks.Patch(Vector3.Zero, 0.4f, 0.003f));
        Assert.True(GlobField.At(one, 0, new(0.39f, 0, 0), K.Look).Total > Look.Skin);
        Assert.True(GlobField.At(one, 0, new(0.41f, 0, 0), K.Look).Total < Look.Skin);
    }

    [Fact]
    public void PatchesThatComeCloseGrowTogether()
    {
        var middle = new Vector3(0.5f, 0, 0);
        var apart = Linked(GlobChecks.Patch(Vector3.Zero, 0.46f, 0.003f));
        var close = Linked(GlobChecks.Patch(Vector3.Zero, 0.46f, 0.003f), GlobChecks.Patch(Vector3.UnitX, 0.46f, 0.003f));
        Assert.True(GlobField.At(apart, 0, middle, K.Look).Total < Look.Skin);
        Assert.True(GlobField.At(close, 0, middle, K.Look).Total > Look.Skin);
    }

    [Fact]
    public void AFilmOnAWallMeetsTheFloorsUnderIt()
    {
        // Neither reaches the corner on its own.
        var both = Linked(GlobChecks.Patch(new(0.3f, 0, 0), 0.28f, 0.003f), GlobChecks.Patch(new(0, 0.3f, 0), 0.28f, 0.003f, Vector3.UnitX));
        Assert.True(GlobField.At(both, 0, Vector3.Zero, K.Look) is { Mine: true } corner && corner.Total > Look.Skin);
        Assert.True(GlobField.At(both, 1, Vector3.Zero, K.Look) is { Mine: true } wall && wall.Total > Look.Skin);
    }

    [Fact]
    public void EveryPointOfAPoolIsDrawnByOnePatchAtOneLevel()
    {
        // Five by five cells, a little uneven in depth and in the height of the floor.
        var random = new Random(3);
        var pool = Linked(Enumerable.Range(0, 25).Select(i =>
        {
            float floor = random.NextSingle() * 0.05f;
            return GlobChecks.Patch(new(i % 5 + 0.5f, floor, i / 5 + 0.5f), 0.8f, 0.4f - floor);
        }).ToArray());
        for (int n = 0; n < 500; n++)
        {
            var p = new Vector3(random.NextSingle() * 5f, 0, random.NextSingle() * 5f);
            int drawn = 0;
            for (int i = 0; i < pool.Length; i++)
            {
                var on = p with { Y = pool[i].Center.Y };
                var f = GlobField.At(pool, i, on, K.Look);
                if (!f.Mine) continue;
                drawn++;
                Assert.True(f.Total > Look.Skin, $"a gap at {p}");
                Assert.Equal(0.4f, on.Y + f.Level, 3);
            }
            Assert.Equal(1, drawn);
        }
    }

    [Fact]
    public void FilmsComeFirstAndWhateverTouchesAPoolIsDrawnLikeOne()
    {
        var puddles = new[]
        {
            GlobChecks.Patch(new(0, 0, 0), 0.8f, 0.3f), GlobChecks.Patch(new(1, 0, 0), 0.6f, 0.003f),
            GlobChecks.Patch(new(9, 0, 0), 0.6f, 0.003f), GlobChecks.Patch(new(30, 0, 0), 0.6f, 0.003f),
        };
        Assert.Equal(2, new GlobLinker().Link(puddles, Look.PoolDepth));
        Assert.Equal([9f, 30f, 0f, 1f], puddles.Select(p => p.Center.X));
        Assert.Equal((0, 0, 1, -1), (puddles[0].Near[0], puddles[1].Near[0], puddles[2].Near[0], puddles[3].Near[0]));
    }

    [Fact]
    public void LandedDropsNeverCrowdOutPatches()
    {
        var puddles = Enumerable.Range(0, 40).Select(i => GlobChecks.Patch(new(i * 0.01f, 0, 0), 0.01f, 0.01f) with { Along = new Vector4(1, 0, 0, 1) }).ToList();
        for (int i = 0; i < 9; i++) puddles.Add(GlobChecks.Patch(new(i % 3 - 1, 0, i / 3 - 1), 0.8f, 0.01f));
        var all = Linked(puddles.ToArray());
        int middle = Array.FindIndex(all, p => p.Reach > 0.5f && p.Center == Vector3.Zero);
        var near = Enumerable.Range(0, GpuPuddle.NearSteps.Count).Select(k => all[middle + all[middle].Near[k]]).ToList();
        Assert.Equal(8, near.Take(8).Count(p => p.Along.W == 0f));
        Assert.Equal(4, near.Skip(8).Count(p => p.Along.W == 1f));
    }

    [Fact]
    public void AWobbleDiesDownAndStaysSmall()
    {
        var wobble = new GlobWobble(0.4f, 0.003f);
        wobble.Splash(1f, Look);
        float most = 0f;
        for (int i = 0; i < 300; i++)
        {
            wobble.Step(0.4f, 0.003f, i < 10 ? new Vector3(200f, 0, 0) : Vector3.Zero, 1f / 60f, Look);
            most = MathF.Max(most, MathF.Abs(wobble.Radius / 0.4f - 1f));
            Assert.True(wobble.Trail.Length() <= Look.MostTrail + 1e-4f);
            if (i == 5) Assert.True(wobble.Trail.X < -0.01f, "it trails behind");
        }
        Assert.InRange(most, 0.02f, Look.MostSwell + 1e-4f);
        Assert.InRange(wobble.Radius, 0.399f, 0.401f);
        Assert.True(wobble.Trail.Length() < 1e-3f);
    }

    [Theory]
    [InlineData("puddle.vert"), InlineData("puddle.frag"), InlineData("pool.vert"), InlineData("pool.frag"), InlineData("glob_check.comp")]
    public void ShadersCompile(string file)
    {
        var kind = Path.GetExtension(file) switch { ".vert" => Silk.NET.Shaderc.ShaderKind.VertexShader, ".frag" => Silk.NET.Shaderc.ShaderKind.FragmentShader, _ => Silk.NET.Shaderc.ShaderKind.ComputeShader };
        using var compiler = new RuntimeShaderCompiler();
        Assert.NotEmpty(compiler.LoadShaderFromFile(Path.Combine(AppContext.BaseDirectory, "Assets", "Shaders", file), kind));
    }
}
