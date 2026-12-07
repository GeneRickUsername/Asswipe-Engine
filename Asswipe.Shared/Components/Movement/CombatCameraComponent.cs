namespace Asswipe.Shared.Components.Movement;

/// <summary>
/// Marks a camera as the combat camera (<c>- type: CombatCamera</c>). While it is the active camera, CombatCameraSystem
/// follows the player-controlled combat character (side view on lanes, chase view in free-roam zones) and
/// CombatInputSystem reads the keyboard into that character's movement. Other cameras (the dev fly camera) are left alone.
/// </summary>
public struct CombatCameraComponent : IComponent
{
    public float SideDistance;
    public float SideHeight;
    public float ChaseDistance;
    public float ChaseHeight;
    public float Smoothing;

    public CombatCameraComponent() { SideDistance = 9f; SideHeight = 3f; ChaseDistance = 4.5f; ChaseHeight = 2.2f; Smoothing = 6f; }
}
