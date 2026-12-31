using System.Numerics;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Graphics;

namespace Asswipe.Shared.Components.Inventory;

/// <summary>
/// Marks a bag created from a cleaned-up corpse so UI and inspection know which origin/faction it came from,
/// and holds the adaptive delay &amp; tint helpers shared by runtime and tests.
/// </summary>
public struct CorpseBagComponent : IComponent
{
    public FactionId Faction;
    public string SourceName;
    public string CauseOfDeath;
    public int OriginSlot;

    public CorpseBagComponent()
    {
        Faction = FactionId.Neutral;
        SourceName = string.Empty;
        CauseOfDeath = string.Empty;
        OriginSlot = 0;
    }

    /// <summary>Neutral gray used for unaligned / non-faction corpses.</summary>
    public static readonly Vector3 NeutralGray = new(0.44f, 0.45f, 0.47f);

    /// <summary>
    /// Adaptive corpse-to-bag delay (seconds) based on how many ragdolls are currently in the same local origin:
    /// 300 s (5 minutes) when few ragdolls are present, scaling smoothly down to 30 s under heavy ragdoll load.
    /// </summary>
    public static float ComputeDelaySeconds(
        int ragdollsInOrigin,
        float minDelaySeconds = 30f,
        float maxDelaySeconds = 300f,
        int lowRagdollThreshold = 6,
        int highRagdollThreshold = 30)
    {
        if (maxDelaySeconds <= minDelaySeconds) return minDelaySeconds;
        if (ragdollsInOrigin <= lowRagdollThreshold) return maxDelaySeconds;
        if (ragdollsInOrigin >= highRagdollThreshold) return minDelaySeconds;
        float span = MathF.Max(1f, highRagdollThreshold - lowRagdollThreshold);
        float t = Math.Clamp((ragdollsInOrigin - lowRagdollThreshold) / span, 0f, 1f);
        // Smooth ease-out so performance relief ramps quickly once battle casualties climb.
        float eased = 1f - (1f - t) * (1f - t);
        return maxDelaySeconds - (maxDelaySeconds - minDelaySeconds) * eased;
    }

    /// <summary>Returns the primary RGB tint for a corpse bag: neutral gray for unaligned, or the faction's color.</summary>
    public static Vector3 ResolveBaseColor(FactionId faction)
    {
        if (faction == FactionId.Neutral) return NeutralGray;
        var c = new FactionComponent { Faction = faction }.Color;
        return new Vector3(c.X, c.Y, c.Z);
    }

    /// <summary>Builds a fresh 4-slot <see cref="MaterialSlot"/> list tinted gray or to the corpse's faction color.</summary>
    public static List<MaterialSlot> BuildMaterialSlots(FactionId faction)
    {
        Vector3 main = ResolveBaseColor(faction);
        Vector3 trim = main * 0.48f;
        Vector3 clasp = new(0.56f, 0.58f, 0.62f);
        Vector3 seam = main * 0.14f;
        return
        [
            new MaterialSlot(SurfaceMaterial.Leather, main, main * 0.80f, main * 0.62f),
            new MaterialSlot(SurfaceMaterial.Leather, trim, trim * 0.80f, trim * 0.62f),
            new MaterialSlot(SurfaceMaterial.Metal, clasp, clasp * 0.82f, clasp * 0.64f),
            new MaterialSlot(SurfaceMaterial.Leather, seam, seam * 0.80f, seam * 0.60f),
        ];
    }
}
