namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// How a fighter handles what it holds (authored in the entity prototype, <c>- type: CombatWeaponryConfig</c>): the fallback
/// draw and swap times, where a shot leaves the body, the bow's partial-draw speed and the range a shot travels. The values
/// written here are the fallbacks when a prototype leaves a field out; CombatWeaponrySystem reads everything from the
/// component.
/// </summary>
public struct CombatWeaponryConfigComponent : IComponent
{
    /// <summary>Draw time of a swap when the target weapon has none (s).</summary>
    public float DefaultSwapDrawTime = 0.15f;
    /// <summary>Bow draw seconds when the weapon does not say, and the least draw time used (s).</summary>
    public float DefaultDrawSeconds = 0.6f, MinDrawSeconds = 0.05f;
    /// <summary>A partial bow draw shoots at this share of full speed, plus this share times the draw amount.</summary>
    public float PartialDrawSpeed = 0.3f, DrawSpeedSpan = 0.7f;
    /// <summary>Where a shot leaves the body: this far up (m) and forward (m) from the feet.</summary>
    public float MuzzleHeight = 1.4f, MuzzleForward = 0.3f;
    /// <summary>Furthest a shot is cast (m).</summary>
    public float FireRange = 300f;
    /// <summary>How far past the weapon's reach (m) an attack still counts as in range, and the padding added after that.</summary>
    public float ReachMargin = 0.25f, ReachPadding = 0.3f;

    public CombatWeaponryConfigComponent() { }
}
