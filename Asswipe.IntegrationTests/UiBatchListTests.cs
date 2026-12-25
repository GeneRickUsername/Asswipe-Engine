using Asswipe.Client.Graphics.UI;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Widgets alternate flat rects and text, so those must not split the draw: only a change of texture does.</summary>
public class UiBatchListTests
{
    private sealed class Tex { }

    private static UiBatchList<Tex> Build(params Tex?[] quads)
    {
        var list = new UiBatchList<Tex>();
        for (int i = 0; i < quads.Length; i++) list.Add(quads[i], i);
        return list;
    }

    [Fact]
    public void AlternatingRectsAndTextAreOneDraw()
    {
        var font = new Tex();
        // rect, text, rect, text, rect: the pattern a labelled-row list produces
        var list = Build(null, font, null, font, null);
        var b = Assert.Single(list.Batches);
        Assert.Same(font, b.Texture);
        Assert.Equal(0, b.FirstQuad);
        Assert.Equal(5, b.QuadCount);
    }

    [Fact]
    public void RectsAloneStayTextureless()
    {
        var b = Assert.Single(Build(null, null, null).Batches);
        Assert.Null(b.Texture);
        Assert.Equal(3, b.QuadCount);
    }

    [Fact]
    public void ADifferentTextureStartsANewBatchAndShapesJoinTheOpenOne()
    {
        var font = new Tex();
        var icons = new Tex();
        var list = Build(font, null, icons, null, icons, font);
        Assert.Equal(3, list.Batches.Count);
        Assert.Equal((font, 0, 2), (list.Batches[0].Texture, list.Batches[0].FirstQuad, list.Batches[0].QuadCount));
        Assert.Equal((icons, 2, 3), (list.Batches[1].Texture, list.Batches[1].FirstQuad, list.Batches[1].QuadCount));
        Assert.Equal((font, 5, 1), (list.Batches[2].Texture, list.Batches[2].FirstQuad, list.Batches[2].QuadCount));
    }

    [Fact]
    public void ABreakStartsANewBatchEvenWithTheSameTexture()
    {
        var font = new Tex();
        var list = Build(font, font);
        Assert.Equal(1, list.Break());
        Assert.Equal(1, list.Break()); // nothing was drawn in between
        list.Add(font, 2);
        list.Add(null, 3);
        Assert.Equal([(0, 2), (2, 2)], list.Batches.Select(b => (b.FirstQuad, b.QuadCount)));
    }

    [Fact]
    public void ClearStartsOver()
    {
        var list = Build(new Tex(), null);
        list.Clear();
        Assert.Empty(list.Batches);
    }
}
