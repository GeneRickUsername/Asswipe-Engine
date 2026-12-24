using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Animation;

/// <summary>
/// Its skeleton is put together from parts. Poses that were made for people don't fit it, even where a bone has the same name.
/// It breathes, shifts its weight and looks around by itself, by the numbers here.
/// </summary>
public struct CreatureRigComponent : IComponent
{
    /// <summary>How often it breathes (per second), and how far that bends its back (degrees).</summary>
    public float BreathRate = 0.28f, Breath = 1.4f;
    public float SwayRate = 0.11f, Sway = 1.2f;
    public float LookRate = 0.07f, Look = 16f;

    /// <summary>The bones of its body, from the first to the last. The last one looks around.</summary>
    [YamlIgnore] public string[] Spine = [];
    /// <summary>It holds still, such as while it is being worked on.</summary>
    [YamlIgnore] public bool Still;
    [YamlIgnore] public float Time, Weight;

    public CreatureRigComponent() { }
}
