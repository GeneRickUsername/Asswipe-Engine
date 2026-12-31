using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>Strikes that are pulled back to the guard when the attack button is let go early (<c>- type: Feint</c>, FeintSystem).</summary>
[NotReplicated]
public struct FeintComponent : IComponent
{
    /// <summary>Share of the strike's window up to which letting go pulls it back. The strike pose is fully out at 0.75.</summary>
    public float FeintUntil;
    /// <summary>Seconds (at agility 1001) back to the guard from a strike that was fully out; less when it was not.</summary>
    public float ReturnTime;
    /// <summary>Shortest way back (s).</summary>
    public float MinReturnTime;

    /// <summary>The strike that is out has met something: too late to pull it back.</summary>
    [YamlIgnore] public bool Connected;

    public FeintComponent()
    {
        FeintUntil = 0.75f;
        ReturnTime = 0.2f;
        MinReturnTime = 0.08f;
        Connected = false;
    }
}
