using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>
/// High, middle and low targeting, shared by everything that picks a pose by where on the body it goes (strikes now,
/// blocks next): which band a vital spot sits in, the order bands are tried in when none of the wanted one fits, and the
/// best-fit pick over a pose pool. A pose is picked from the wanted band when the pool has one there (the one that needs
/// the least bending to land, its misfit), else from the next band in <see cref="FallbackOrder"/>: a middle strike falls
/// back to a high one, then a low one.
/// </summary>
public static class TargetBands
{
    /// <summary>Every named vital spot (CombatActionSystem.TryVitalPoint knows where each is on a body).</summary>
    public static readonly string[] VitalSpots = { "Jaw", "Temple", "Nose", "SolarPlexus", "Ribs", "Liver", "Kidney", "Groin", "Thigh", "Knee" };

    /// <summary>The band a vital spot is in: the head is high, the trunk middle, the groin and legs low. A bone name (a
    /// counter at an arm) or an unknown spot is middle.</summary>
    public static AttackHeight SpotBand(string? spot) => spot switch
    {
        "Jaw" or "Temple" or "Nose" => AttackHeight.High,
        "Groin" or "Thigh" or "Knee" => AttackHeight.Low,
        _ => AttackHeight.Mid,
    };

    private static readonly AttackHeight[] MidOrder = { AttackHeight.Mid, AttackHeight.High, AttackHeight.Low };
    private static readonly AttackHeight[] HighOrder = { AttackHeight.High, AttackHeight.Mid, AttackHeight.Low };
    private static readonly AttackHeight[] LowOrder = { AttackHeight.Low, AttackHeight.Mid, AttackHeight.High };

    /// <summary>The bands tried for <paramref name="want"/>, in order: the band itself, then the middle (or the top for a
    /// middle want), then the far one.</summary>
    public static IReadOnlyList<AttackHeight> FallbackOrder(AttackHeight want) => want switch
    {
        AttackHeight.High => HighOrder,
        AttackHeight.Low => LowOrder,
        _ => MidOrder,
    };

    /// <summary>
    /// The best fit for <paramref name="want"/> among <paramref name="items"/>: the first band in
    /// <see cref="FallbackOrder"/> that has any item, and in it the item with the smallest misfit (ties: the first).
    /// Returns its index (-1 for an empty list) and the band it came from.
    /// </summary>
    public static int PickBest<T>(IReadOnlyList<T> items, Func<T, AttackHeight> band, Func<T, float> misfit, AttackHeight want, out AttackHeight used)
    {
        used = want;
        foreach (var b in FallbackOrder(want))
        {
            int best = -1;
            float bestMisfit = float.MaxValue;
            for (int i = 0; i < items.Count; i++)
            {
                if (band(items[i]) != b) continue;
                float m = misfit(items[i]);
                if (!float.IsFinite(m)) m = float.MaxValue * 0.5f;
                if (best < 0 || m < bestMisfit) { best = i; bestMisfit = m; }
            }
            if (best >= 0) { used = b; return best; }
        }
        return -1;
    }

    /// <summary>
    /// The vital spot within the sphere of influence (<paramref name="radius"/>) of a strike's tip: the nearest one, its
    /// point and the tip's offset from it (tip minus point). False when none is inside the sphere.
    /// </summary>
    public static bool NearestInSphere(Vector3 tip, IEnumerable<(string Spot, Vector3 Point)> spots, float radius,
        out string spot, out Vector3 point, out Vector3 offset)
    {
        spot = string.Empty; point = default; offset = default;
        float best = radius;
        bool found = false;
        foreach (var (name, p) in spots)
        {
            float d = Vector3.Distance(tip, p);
            if (!float.IsFinite(d) || d > best) continue;
            best = d; spot = name; point = p; found = true;
        }
        if (found) offset = tip - point;
        return found;
    }
}
