namespace Asswipe.Shared.Components.Spills;

public enum CleaningKind : byte
{
    /// <summary>Soaks up liquid along the stroke and leaves some of what it holds. Needs a <see cref="FluidVesselComponent"/>.</summary>
    Mop,
    /// <summary>Pushes powder along the stroke.</summary>
    Broom,
    /// <summary>Scoops up when there is something to scoop, and pours out otherwise. Needs a <see cref="FluidVesselComponent"/>.</summary>
    Scoop
}

/// <summary>What an item does when its holder draws it over a surface (<c>- type: CleaningTool</c>).</summary>
public struct CleaningToolComponent : IComponent
{
    public CleaningKind Kind;
    /// <summary>Width of its head, how far from the feet it reaches, and how far from its head it is held (m).</summary>
    public float Width, Reach, Length;
    /// <summary>Most litres a second it takes up or pours out.</summary>
    public float Speed;
    /// <summary>How well one pass cleans: 1 leaves about a third of what is under the head, 3 a twentieth.</summary>
    public float Thorough;
    /// <summary>Mop: the share of what it holds that a full one leaves on each square metre.</summary>
    public float Leaves;
    /// <summary>Mop: the share of the powder under it that it drags along.</summary>
    public float Drags;
    /// <summary>Scoop: liquid shallower than this (m) stays on the floor.</summary>
    public float LeastDepth;

    public CleaningToolComponent()
    {
        Kind = CleaningKind.Mop;
        Width = 0.3f;
        Reach = 2.2f;
        Length = 1.2f;
        Speed = 1f;
        Thorough = 3f;
        Leaves = 0.3f;
        Drags = 0.3f;
        LeastDepth = 0.02f;
    }
}
