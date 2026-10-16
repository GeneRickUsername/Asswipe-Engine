using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Components.Graphics;

public struct RadianceCascadeManagerComponent : IComponent
{
    public int GridDimension = 8; // 8x8x8 = 512 probes per cascade level
    public int CascadeCount = 3;   // Level 0 (Near), Level 1 (Mid), Level 2 (Far)
    public float[] CascadeSpacings = new float[] { 1.0f, 4.0f, 16.0f }; // Spacing in world units

    public bool IsInitialized = false;

    public RadianceCascadeManagerComponent() { }
}
