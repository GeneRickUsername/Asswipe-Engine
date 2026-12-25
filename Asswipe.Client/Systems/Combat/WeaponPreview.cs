using Asswipe.Shared.Components.Weapons;

namespace Asswipe.Client.Systems.Combat;

/// <summary>A weapon worked by an editor instead of a body.</summary>
public sealed class WeaponPreview
{
    /// <summary>The item of the model it stands for (null for an editor's own model).</summary>
    public Entity Item = Entity.Null;
    public FirearmComponent Firearm;
    /// <summary>Bows: how far the string is back (m), and whether an arrow is on it.</summary>
    public float Pull;
    public bool Arrow = true;
}
