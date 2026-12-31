using System.Numerics;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Data.Body;

/// <summary>One wound on a body, from the blow until it has healed.</summary>
public sealed class Wound(WoundPrototype type, string bone, Limb? limb)
{
    public WoundPrototype Type { get; } = type;
    public string Bone { get; } = bone;
    /// <summary>The arm or leg it hurts, or null on the head and trunk.</summary>
    public Limb? Limb { get; } = limb;

    /// <summary>Where it is in its bone's frame, and which way it faces out.</summary>
    public Vector3 Local, LocalOut = Vector3.UnitY;
    public bool HasLocal;

    /// <summary>How bad it is. A limb is as hurt as all its wounds together.</summary>
    public float Damage;
    /// <summary>What the bone is built of, and the share of <see cref="Damage"/> that each of its layers took. Null without layers.</summary>
    public BodyPartPrototype? Part;
    public float[]? Shares;
    /// <summary>Metres.</summary>
    public float Depth;
    /// <summary>The organ it reached (<see cref="OrganComponent.Id"/>), or empty.</summary>
    public string Organ = string.Empty;
    /// <summary>0 clean .. 1.</summary>
    public float Dirt;
    /// <summary>Things still in it, by name.</summary>
    public readonly List<string> Stuck = [];
    /// <summary>How far someone opened it on purpose.</summary>
    public WoundLayer Layer;
    /// <summary>The bone is in place, but doesn't hold yet.</summary>
    public bool Set;
    /// <summary>Someone closed it, and how well: below 0 badly, above 0 better than usual.</summary>
    public bool Shut;
    public int Care;

    /// <summary>The <see cref="Bleed.Id"/> of its bleed, -1 when it doesn't bleed.</summary>
    public int BleedId = -1;
    /// <summary>Seconds since it was last hurt, that it has been dirty, and of hard running on it.</summary>
    public float Quiet, Foul, Strain;

    public WoundState State => !Type.Open || Shut ? WoundState.Closed : BleedId >= 0 ? WoundState.Open : WoundState.Clotted;

    /// <summary>It gets better by itself.</summary>
    public bool Heals => Stuck.Count == 0 && Layer == WoundLayer.None && State != WoundState.Open && (Shut || Type.Heals && Depth <= Type.HealsAbove);
}
