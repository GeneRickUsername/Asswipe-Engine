using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Foliage;
using Silk.NET.Shaderc;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Verifies that all planetary foliage, impostor, terrain POM, and G-buffer POM shaders compile cleanly.</summary>
public sealed class FoliageShaderTests
{
    [Theory]
    [InlineData("foliage.vert")]
    [InlineData("foliage.frag")]
    [InlineData("impostor.vert")]
    [InlineData("impostor.frag")]
    [InlineData("terrain.vert")]
    [InlineData("terrain.frag")]
    [InlineData("gbuffer.vert")]
    [InlineData("gbuffer.frag")]
    [InlineData("interaction_stamp.comp")]
    [InlineData("grass_cull.comp")]
    [InlineData("grass.vert")]
    [InlineData("grass.frag")]
    public void ShadersCompile(string file)
    {
        var kind = file.EndsWith(".vert") ? ShaderKind.VertexShader
                 : file.EndsWith(".comp") ? ShaderKind.ComputeShader
                 : ShaderKind.FragmentShader;
        using var compiler = new RuntimeShaderCompiler();
        Assert.NotEmpty(compiler.LoadShaderFromFile(Path.Combine(AppContext.BaseDirectory, "Assets", "Shaders", file), kind));
    }

    [Fact]
    public void HemiOctahedralDirectionMapping_CoversUpperHemisphereCleanly()
    {
        // Center cell (0.5, 0.5) looks straight down from zenith (+Y)
        var zenith = ImpostorBaker.HemiOctToDir(0.5f, 0.5f);
        Assert.True(zenith.Y > 0.999f, $"Expected zenith +Y, got {zenith}");

        // Four mid-edge cells lie near the horizon
        foreach (var (u, v) in new[] { (0f, 0.5f), (1f, 0.5f), (0.5f, 0f), (0.5f, 1f) })
        {
            var d = ImpostorBaker.HemiOctToDir(u, v);
            Assert.InRange(d.Length(), 0.999f, 1.001f);
            Assert.True(d.Y >= 0f);
        }
    }
}
