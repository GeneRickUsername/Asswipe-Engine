using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>
/// High, middle and low targeting, shared by everything that picks a pose by where on the body it goes (strikes now,
/// blocks next). A pick takes the poses that fit (the caller's filter: distance, button, free limb...), keeps those of
/// the band wanted and draws one of them from the fighter's <see cref="SharedRandom"/>, so every machine picks the same.
/// When none of the wanted band fits, it looks one band away (from the middle that is high or low alike), then two away
/// (a high want reaching down to low, or a low want up to high).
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

    /// <summary>The vital spot a band aims at when the move names none: the jaw, the solar plexus, and low the knee (the
    /// lowest spot, down by the feet). <paramref name="leg"/> is kept for callers that tell kicks apart.</summary>
    public static string BandSpot(AttackHeight band, bool leg = false) => band switch
    {
        AttackHeight.High => "Jaw",
        AttackHeight.Low => "Knee",
        _ => "SolarPlexus",
    };

    /// <summary>Bands from high (0) to low (2).</summary>
    public static int Level(AttackHeight band) => band switch { AttackHeight.High => 0, AttackHeight.Low => 2, _ => 1 };

    /// <summary>How many bands apart two bands are (0, 1 or 2).</summary>
    public static int Steps(AttackHeight a, AttackHeight b) => Math.Abs(Level(a) - Level(b));

    /// <summary>
    /// Picks one of <paramref name="items"/> for <paramref name="want"/>: among those that pass <paramref name="fits"/>
    /// (null: all), the ones of the wanted band, else one band away, else two; one of them drawn at random from
    /// <paramref name="random"/>. Returns its index (-1 when none fits) and its band. Draws one number only when more than
    /// one is left to choose from.
    /// </summary>
    public static int PickRandom<T>(IReadOnlyList<T> items, Func<T, AttackHeight> band, Func<T, bool>? fits, AttackHeight want,
        ref SharedRandom random, out AttackHeight used)
    {
        used = want;
        Span<int> pool = items.Count <= 64 ? stackalloc int[items.Count] : new int[items.Count];
        for (int steps = 0; steps <= 2; steps++)
        {
            int n = 0;
            for (int i = 0; i < items.Count; i++)
                if ((fits == null || fits(items[i])) && Steps(band(items[i]), want) == steps) pool[n++] = i;
            if (n == 0) continue;
            int pick = pool[random.Range(n)];
            used = band(items[pick]);
            return pick;
        }
        return -1;
    }
}
