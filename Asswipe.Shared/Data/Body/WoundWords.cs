using System.Text;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Data.Body;

/// <summary>What someone who looks closely sees of a wound.</summary>
public static class WoundWords
{
    /// <summary>Metres, damage and litres from which a wound is called deep, bad or small.</summary>
    private const float Deep = 0.03f, Bad = 20f, Small = 5f;

    /// <summary>For example "Deep cut, left forearm, clotted, dirty".</summary>
    public static string Of(Wound w, WoundHealingPrototype rules)
    {
        var words = new StringBuilder();
        if (w.Type.Open && w.Depth >= Deep) words.Append("Deep ");
        else if (w.Damage >= Bad) words.Append("Bad ");
        else if (w.Damage < Small) words.Append("Small ");
        words.Append(words.Length > 0 ? w.Type.Name : Capital(w.Type.Name)).Append(", ").Append(Place(w.Bone));
        if (w.Layer != WoundLayer.None) words.Append(w.Layer switch { WoundLayer.Skin => ", cut open", WoundLayer.Muscle => ", held open", _ => ", open to the organs" });
        if (w.Set && !w.Shut) words.Append(", set");
        if (w.Shut && !w.Type.Open) words.Append(", healing");
        if (w.Type.Open) words.Append(w.State switch { WoundState.Open => ", bleeding", WoundState.Clotted => ", clotted", _ => ", closed" });
        foreach (string thing in w.Stuck) words.Append(", ").Append(thing).Append(" in it");
        if (w.Foul >= rules.InfectSeconds) words.Append(", infected");
        else if (w.Dirt >= rules.DirtyAt) words.Append(", dirty");
        return words.ToString();
    }

    private static string Place(string bone)
    {
        string name = LimbConditionComponent.WithoutSide(bone).Replace('_', ' ');
        return bone.EndsWith(".L", StringComparison.Ordinal) ? "left " + name : bone.EndsWith(".R", StringComparison.Ordinal) ? "right " + name : name;
    }

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
