using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Data.Body;

/// <summary>Every wound on one body. What a limb has taken is the sum of its wounds.</summary>
/// <param name="types">Finds a kind of wound by its id.</param>
public sealed class WoundList(WoundHealingPrototype rules, Func<string, WoundPrototype?>? types = null)
{
    /// <summary>Damage under which a wound is healed.</summary>
    private const float Healed = 0.01f;

    private readonly List<Wound> _all = [];
    private readonly List<Scar> _scars = [];

    public WoundHealingPrototype Rules { get; } = rules;
    public IReadOnlyList<Wound> All => _all;
    public WoundPrototype? Type(string id) => types?.Invoke(id);
    public IReadOnlyList<Scar> Scars => _scars;

    /// <summary>All the damage on a limb, or on the head and trunk (null).</summary>
    public float Damage(Limb? limb)
    {
        float sum = 0f;
        foreach (var w in _all) if (w.Limb == limb) sum += w.Damage;
        return sum;
    }

    // ------------------------------------------------------------------ getting hurt

    /// <summary>A new wound. With too many on the body it may end up in another one, which is then the answer.</summary>
    public Wound Add(WoundPrototype type, string bone, Limb? limb, float damage)
    {
        var wound = new Wound(type, bone, limb) { Damage = damage, Depth = damage * type.DepthPerDamage, Dirt = type.Dirt };
        _all.Add(wound);
        while (_all.Count > Math.Max(1, Rules.Most) && Smallest() is var (from, into))
        {
            Merge(from, into);
            if (wound == from) wound = into;
        }
        return wound;
    }

    /// <summary>Harm that goes on, like a burn: it makes the wound it already left there worse.</summary>
    public Wound Worsen(WoundPrototype type, string bone, Limb? limb, float damage)
    {
        if (_all.Find(w => w.Type == type && w.Bone == bone && !w.Shut) is not { } wound) return Add(type, bone, limb, damage);
        wound.Damage += damage;
        wound.Depth = MathF.Max(wound.Depth, wound.Damage * type.DepthPerDamage);
        wound.Quiet = 0f;
        return wound;
    }

    /// <summary>The two smallest of one kind on one bone. Failing that, two that at least hurt the same limb.</summary>
    private (Wound From, Wound Into)? Smallest() =>
        Pair((a, b) => a.Type == b.Type && a.Bone == b.Bone) ?? Pair((a, b) => a.Limb == b.Limb);

    private (Wound From, Wound Into)? Pair(Func<Wound, Wound, bool> alike)
    {
        (Wound, Wound)? best = null;
        float least = float.MaxValue;
        for (int i = 0; i < _all.Count; i++)
            for (int j = i + 1; j < _all.Count; j++)
            {
                var (a, b) = (_all[i], _all[j]);
                if (a.Damage + b.Damage >= least || !alike(a, b)) continue;
                least = a.Damage + b.Damage;
                best = a.Damage <= b.Damage ? (a, b) : (b, a);
            }
        return best;
    }

    private void Merge(Wound from, Wound into)
    {
        float both = from.Damage + into.Damage;
        into.Dirt = both > 0f ? (into.Dirt * into.Damage + from.Dirt * from.Damage) / both : into.Dirt;
        into.Damage = both;
        into.Depth = MathF.Max(into.Depth, from.Depth);
        into.Foul = MathF.Max(into.Foul, from.Foul);
        into.Quiet = MathF.Min(into.Quiet, from.Quiet);
        into.Shut &= from.Shut;
        into.Set &= from.Set;
        into.Care = Math.Min(into.Care, from.Care);
        if (from.Layer > into.Layer) into.Layer = from.Layer;
        into.Stuck.AddRange(from.Stuck);
        if (into.Organ.Length == 0) into.Organ = from.Organ;
        if (into.BleedId < 0) into.BleedId = from.BleedId;
        _all.Remove(from);
    }

    // ------------------------------------------------------------------ getting better

    /// <summary>Time passes. A limb heals at <paramref name="rate"/> damage a second, shared by its wounds.</summary>
    public void Heal(float seconds, float rate)
    {
        if (_all.Count == 0) return;
        foreach (var w in _all) w.Quiet += seconds;
        Span<float> sums = stackalloc float[Limbs + 1];
        foreach (var w in _all) if (Ready(w)) sums[Region(w)] += w.Damage;
        foreach (var w in _all)
        {
            if (!Ready(w)) continue;
            float speed = w.State == WoundState.Clotted ? Rules.Clotted : w.Care < 0 ? Rules.Botched : 1f + w.Care * Rules.PerCare;
            w.Damage -= rate * seconds * speed * w.Damage / sums[Region(w)];
        }
        Close();
    }

    /// <summary>Whether <see cref="Feed"/> would do anything for a limb.</summary>
    public bool CanFeed(Limb limb) => _all.Exists(w => w.Limb == limb && w.Heals);

    /// <summary>Takes up to so much damage off a limb's wounds that can heal. Returns how much.</summary>
    public float Feed(Limb limb, float points)
    {
        float sum = 0f;
        foreach (var w in _all) if (w.Limb == limb && w.Heals) sum += w.Damage;
        float healed = MathF.Min(sum, points);
        if (healed <= 0f) return 0f;
        foreach (var w in _all) if (w.Limb == limb && w.Heals) w.Damage -= healed * w.Damage / sum;
        Close();
        return healed;
    }

    /// <summary>Takes away the wounds that a limb has: all of them, or those of one kind.</summary>
    public void Remove(Limb limb, string? kind = null) => _all.RemoveAll(w => w.Limb == limb && (kind == null || w.Type.ID == kind));

    public void Clear()
    {
        _all.Clear();
        _scars.Clear();
    }

    private const int Limbs = 4;
    private static int Region(Wound w) => w.Limb is { } limb ? (int)limb : Limbs;
    private bool Ready(Wound w) => w.Heals && w.Quiet >= Rules.Rest;

    private void Close()
    {
        for (int i = _all.Count - 1; i >= 0; i--)
        {
            var w = _all[i];
            if (w.Damage > Healed) continue;
            if (w.Type.Open && w.Depth > Rules.ScarDepth && (!w.Shut || w.Care < 0)) _scars.Add(new Scar(w.Type.ID, w.Bone, w.Local));
            _all.RemoveAt(i);
        }
    }

    // ------------------------------------------------------------------ dirt

    /// <summary>
    /// Time passes for what is dirty. Returns the litres of toxin that infected wounds put in the blood meanwhile.
    /// </summary>
    public float Fester(float seconds)
    {
        float litres = 0f;
        foreach (var w in _all)
        {
            w.Foul = w.Dirt >= Rules.DirtyAt ? w.Foul + seconds : 0f;
            if (w.Foul >= Rules.InfectSeconds) litres += Rules.ToxinRate * w.Dirt * w.Damage / 10f * seconds;
        }
        return litres;
    }
}
