using System.Numerics;

namespace Asswipe.Shared.Components.Combat;

/// <summary>The blows that a creature's parts can strike, and the one it is striking now.</summary>
public struct CreatureBlowsComponent : IComponent
{
    public List<CreatureBlow> Blows;
    /// <summary>Which one is on its way. -1: none.</summary>
    public int Now;
    /// <summary>Which one was last, so they take turns.</summary>
    public int Last;
    public float Time;
    /// <summary>Seconds until it may strike again.</summary>
    public float Wait;
    public Entity Target;
    public bool Landed;
    /// <summary>Where it goes, from the creature (world directions).</summary>
    public Vector3 Aim;

    public CreatureBlowsComponent()
    {
        Blows = new();
        Now = Last = -1;
    }
}
