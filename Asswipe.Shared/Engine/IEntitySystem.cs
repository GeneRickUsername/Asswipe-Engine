namespace Asswipe.Shared.Engine;

/// <summary>
/// Contract for systems that automatically register themselves to the Flecs world.
/// </summary>

public interface IEntitySystem
{
    void Register();
    void Update(float deltaTime);
    ExecutionPhase Phase { get; } // Optional: Define which phase this system ticks in
}