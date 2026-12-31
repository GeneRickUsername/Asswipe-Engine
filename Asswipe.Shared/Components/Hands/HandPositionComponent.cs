using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Hands;

/// <summary>
/// Runtime override driving one or both hands using authored <see cref="Prototypes.Hands.HandPositionPrototype"/>
/// FABRIK targets (either Definite or Procedural).
/// </summary>
[NotReplicated]
public struct HandPositionComponent : IComponent
{
    public string RightId;
    public string LeftId;
    public float RightWeight;
    public float LeftWeight;
    public bool Enabled;

    public HandPositionComponent()
    {
        RightId = string.Empty;
        LeftId = string.Empty;
        RightWeight = 1f;
        LeftWeight = 1f;
        Enabled = true;
    }
}
