namespace Asswipe.Client.Graphics.UI;

/// <summary>
/// Groups consecutive UI quads into draw batches. Quads are written in draw order, so a batch is a run of quads that can share
/// one draw call: same texture, or no texture of their own. A flat rect samples nothing (the shader ignores the bound texture
/// in shape mode), so it joins whatever batch is open instead of forcing a split; a batch of only such quads takes the texture
/// of the first textured quad that follows. Clipping is done per vertex in the shader, so it never splits a batch either.
/// </summary>
public sealed class UiBatchList<TTexture> where TTexture : class
{
    public struct Batch
    {
        /// <summary>The texture to bind, or null when every quad is a flat shape (bind any texture).</summary>
        public TTexture? Texture;
        public int FirstQuad;
        public int QuadCount;
    }

    private readonly List<Batch> _batches = new();

    public IReadOnlyList<Batch> Batches => _batches;

    private bool _apart;

    public void Clear()
    {
        _batches.Clear();
        _apart = false;
    }

    /// <summary>The next quad starts a new batch, whatever its texture. Returns the index that batch will have.</summary>
    public int Break()
    {
        _apart = true;
        return _batches.Count;
    }

    /// <summary>Adds the quad at <paramref name="quadIndex"/> (the next one in draw order). <paramref name="texture"/> null = a flat shape.</summary>
    public void Add(TTexture? texture, int quadIndex)
    {
        if (_batches.Count > 0 && !_apart)
        {
            var last = _batches[^1];
            if (texture == null || last.Texture == null || ReferenceEquals(last.Texture, texture))
            {
                last.Texture ??= texture;
                last.QuadCount++;
                _batches[^1] = last;
                return;
            }
        }
        _apart = false;
        _batches.Add(new Batch { Texture = texture, FirstQuad = quadIndex, QuadCount = 1 });
    }
}
