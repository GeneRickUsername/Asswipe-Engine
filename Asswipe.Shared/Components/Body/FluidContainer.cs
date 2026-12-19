using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>A live fluid container: what is in it now.</summary>
public sealed class FluidContainer
{
    public string Id = string.Empty;
    public float Capacity;
    public FluidContainerDefinition Definition = new();
    /// <summary>
    /// The entity the container is part of (an organ), or <see cref="Entity.Null"/>. Each tick FluidSystem asks it how
    /// whole the container is (<see cref="FluidContainerIntegrityEvent"/>, raised on it), so it never searches for it.
    /// </summary>
    public Entity Attached = Entity.Null;
    /// <summary>How whole it is, 0 (torn open) .. 1 (sealed), as of the last tick.</summary>
    public float Integrity = 1f;
    /// <summary>Fluid id â†’ litres.</summary>
    public readonly Dictionary<string, float> Contents = new(StringComparer.Ordinal);

    public float Volume
    {
        get { float v = 0f; foreach (var l in Contents.Values) v += l; return v; }
    }

    public float Get(string fluid) => Contents.TryGetValue(fluid, out var l) ? l : 0f;

    /// <summary>Adds litres of a fluid (negative takes; never below zero). Returns the change made.</summary>
    public float Add(string fluid, float litres)
    {
        float have = Get(fluid);
        float next = MathF.Max(0f, have + litres);
        if (next <= 1e-7f) Contents.Remove(fluid); else Contents[fluid] = next;
        return next - have;
    }

    /// <summary>Takes the same share of everything in it (bleeding, a leak). Returns litres taken.</summary>
    public float RemoveShare(float share)
    {
        share = Math.Clamp(share, 0f, 1f);
        if (share <= 0f) return 0f;
        float taken = 0f;
        foreach (var id in Contents.Keys.ToList()) taken -= Add(id, -Contents[id] * share);
        return taken;
    }

    public void Reset()
    {
        Contents.Clear();
        Capacity = Definition.Capacity;
        foreach (var (id, litres) in Definition.Contents) if (litres > 0f) Contents[id] = litres;
    }
}

