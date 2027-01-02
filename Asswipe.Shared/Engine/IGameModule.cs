namespace Asswipe.Shared.Engine;

/// <summary>
/// Optional lifecycle entry point implemented by third-party games or mods built on top of Asswipe Engine
/// (for example when using Asswipe Engine as a git submodule). Discovered automatically across all loaded assemblies
/// without modifying any engine code.
///
/// <para>Games can also hook any engine event directly by defining <see cref="EntitySystem"/> classes with
/// <c>[Event(Priority = ..., Before = ..., After = ...)]</c> handlers or calling <c>EventBus.Subscribe&lt;T&gt;(...)</c>
/// inside <see cref="OnSystemsRegistered"/>.</para>
/// </summary>
public interface IGameModule
{
    /// <summary>Human-readable name of the game or mod module.</summary>
    string Name { get; }

    /// <summary>Called after all base + overlay YAML prototypes and CSV/XLSX dialogue tables finish loading.</summary>
    void OnPrototypesLoaded(Core core) { }

    /// <summary>Called after all engine and game <see cref="EntitySystem"/>s and <see cref="EventBus"/> handlers are wired.</summary>
    void OnSystemsRegistered(Core core) { }
}
