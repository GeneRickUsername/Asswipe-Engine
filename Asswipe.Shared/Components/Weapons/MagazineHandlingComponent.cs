using System.Numerics;
using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Weapons;

/// <summary>On a character whose off hand puts a magazine in a gun.</summary>
[NotReplicated]
public struct MagazineHandlingComponent : IComponent
{
    /// <summary>The magazine that goes in.</summary>
    public Entity Magazine;
    /// <summary>What it is scaled to when it can be seen. In the well the gun's own magazine is drawn instead.</summary>
    public Vector3 Scale;

    public MagazineHandlingComponent()
    {
        Magazine = Entity.Null;
        Scale = Vector3.One;
    }
}
