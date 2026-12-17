using System.Numerics;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>
/// The Animation Editor's three strike points: high, middle and low, in front of the body at about arm's reach, each with
/// a sphere around it. They stand for the opponent's vital spots (the head, the trunk, down to the legs and feet): a strike pose
/// is aimed by putting the limbs that should land the blow inside one sphere. On save, <see cref="Capture"/> takes every
/// striking limb (fists, feet, elbows, knees, head) found inside a sphere, gives the pose that sphere's band, and stores
/// each limb's offset from the point; in a fight those limbs converge on the opponent's vital spot plus their offsets.
/// </summary>
public static class StrikeZones
{
    /// <summary>How far in front of the body (m) the points stand when the pose has no strike distance.</summary>
    public static float Reach = 0.6f;
    /// <summary>Heights (m above the feet) of the high, middle and low points, half a metre apart: the high sphere's top
    /// is at the top of the head, the low sphere's bottom at the feet, the middle one on the trunk.</summary>
    public static float HighHeight = 1.4f, MidHeight = 0.9f, LowHeight = 0.4f;
    /// <summary>Radius (m) of each point's sphere (a bone in two spheres belongs to the nearer point).</summary>
    public static float Radius = 0.4f;

    /// <summary>The bones that can land a blow: the fists, feet, elbows (the forearm's head), knees (the shin's head) and
    /// the head.</summary>
    public static readonly string[] StrikingBones = { "hand.L", "hand.R", "foot.L", "foot.R", "forearm.L", "forearm.R", "shin.L", "shin.R", "head" };

    public static readonly AttackHeight[] Bands = { AttackHeight.High, AttackHeight.Mid, AttackHeight.Low };

    /// <summary>How far out the points stand for a strike distance: that distance, or <see cref="Reach"/> when it is 0.</summary>
    public static float Out(float distance) => distance > 0f ? distance : Reach;

    /// <summary>A band's point in the body's frame (x right, y up, z forward; m, from the feet), at the strike distance
    /// (<see cref="Out"/>).</summary>
    public static Vector3 Point(AttackHeight band, float distance = 0f) => new(0f, band switch
    {
        AttackHeight.High => HighHeight,
        AttackHeight.Low => LowHeight,
        _ => MidHeight,
    }, Out(distance));

    /// <summary>
    /// The strike a pose makes, from where its striking bones are (<paramref name="bones"/>: name and position in the
    /// body's frame), with the points out at <paramref name="distance"/> (the strike distance; 0: <see cref="Reach"/>). Each bone inside a sphere belongs to the nearest point it is in; the pose takes the band that holds
    /// the most of them (a tie: the one with the bone nearest its point), and keeps those bones with their offsets from
    /// that band's point. Null when no striking bone is inside any sphere.
    /// A bone in <paramref name="tips"/> (a hand holding a weapon: bone name to the weapon tip's position in the body's
    /// frame) lands the blow with that tip: the tip is what is tested against the spheres and what the offset is taken from,
    /// and the hand-to-tip vector is stored with it.
    /// </summary>
    public static PoseStrike? Capture(IEnumerable<(string Bone, Vector3 Local)> bones, float distance = 0f, IReadOnlyDictionary<string, Vector3>? tips = null)
    {
        var inside = new List<(string Bone, AttackHeight Band, Vector3 Offset, float Distance, Vector3 Tip)>();
        foreach (var (bone, hand) in bones)
        {
            if (Array.IndexOf(StrikingBones, bone) < 0 || !float.IsFinite(hand.X + hand.Y + hand.Z)) continue;
            Vector3 tipVec = Vector3.Zero;
            if (tips != null && tips.TryGetValue(bone, out var tipAt) && float.IsFinite(tipAt.X + tipAt.Y + tipAt.Z)) tipVec = tipAt - hand;
            Vector3 local = hand + tipVec;
            AttackHeight best = AttackHeight.Mid;
            float bestD = float.MaxValue;
            foreach (var band in Bands)
            {
                float d = Vector3.Distance(local, Point(band, distance));
                if (d <= Radius && d < bestD) { bestD = d; best = band; }
            }
            if (bestD < float.MaxValue) inside.Add((bone, best, local - Point(best, distance), bestD, tipVec));
        }
        if (inside.Count == 0) return null;
        AttackHeight pick = inside
            .GroupBy(i => i.Band)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Min(i => i.Distance))
            .First().Key;
        var strike = new PoseStrike { Band = pick, Distance = MathF.Max(0f, distance) };
        foreach (var i in inside)
            if (i.Band == pick)
                strike.Effectors.Add(new PoseStrikeEffector { Bone = i.Bone, Offset = Round(i.Offset), Tip = Round(i.Tip) });
        return strike;
    }

    private static Vector3 Round(Vector3 v) => new(MathF.Round(v.X, 4), MathF.Round(v.Y, 4), MathF.Round(v.Z, 4));
}
