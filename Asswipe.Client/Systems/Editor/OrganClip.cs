namespace Asswipe.Client.Systems.Editor;

/// <summary>What an organ in the Creature Editor runs into.</summary>
/// <param name="Skin">How far (m) it comes out of the skin.</param>
/// <param name="Outside">It isn't in the body at all.</param>
/// <param name="Organ">The organ it is deepest in, or empty.</param>
/// <param name="Depth">How deep (m) it is in that.</param>
public readonly record struct OrganClip(float Skin, bool Outside, string Organ, float Depth)
{
    public bool Any => Skin > 0f || Outside || Organ.Length > 0;

    public override string ToString()
    {
        if (Outside) return "outside the body";
        var parts = new List<string>();
        if (Skin > 0f) parts.Add($"out of the skin by {Skin * 100f:0.0} cm");
        if (Organ.Length > 0) parts.Add($"in {Organ} by {Depth * 100f:0.0} cm");
        return parts.Count == 0 ? "fits" : string.Join(", ", parts);
    }
}
