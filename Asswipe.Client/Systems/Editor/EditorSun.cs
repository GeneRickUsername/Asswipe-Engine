using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// The editors' key light: a <c>LightSun</c> prototype entity spawned with an editor's camera and despawned with it.
/// The deferred pass only outputs direct light, so a stage with no directional light (the main menu, or a level without
/// a sun) renders black; and a fixed sun leaves the side facing away from it black too. The editor sun therefore turns
/// with the orbit camera: it shines from over the camera's shoulder (<see cref="Elevation"/> above and
/// <see cref="Azimuth"/> to the side of the view), so whatever the camera looks at is lit.
/// </summary>
public static class EditorSun
{
    public const string PrototypeId = "LightSun";
    /// <summary>How far above the view direction the light comes from (radians).</summary>
    public const float Elevation = 0.6f;
    /// <summary>How far to the camera's left the light comes from (radians).</summary>
    public const float Azimuth = 0.45f;
    /// <summary>Editor intensity. The level sun's 0.2 is tuned for a lit level with lamps; one key light needs more.</summary>
    public const float Intensity = 1.0f;

    /// <summary>Spawns the sun (prototype <c>LightSun</c>; a plain directional light if the prototype is missing).</summary>
    public static Entity Spawn(EntitySystem owner, PrototypeManager proto)
    {
        Entity sun = proto.HasEntityPrototype(PrototypeId) ? proto.SpawnFromPrototype(PrototypeId) : Entity.Null;
        if (!sun.IsAlive())
        {
            sun = owner.SpawnEntity();
            owner.AddComponent(sun, new LightComponent { LightType = LightType.Directional, Color = Vector3.One, Range = 100f });
        }
        if (!sun.Has<TransformComponent>()) owner.AddComponent(sun, new TransformComponent { Scale = Vector3.One });
        if (sun.Has<LightComponent>())
        {
            ref var light = ref sun.Get<LightComponent>();
            light.LightType = LightType.Directional;
            light.Intensity = Intensity;
        }
        Aim(sun, Quaternion.Identity);
        return sun;
    }

    /// <summary>Turns the sun to shine along the camera's view, from above and to the left of it.</summary>
    public static void Follow(Entity sun, Quaternion cameraRotation)
    {
        if (!sun.IsAlive() || !sun.Has<TransformComponent>()) return;
        // The light shines along its -Z (LightGatherSystem), as the camera looks down its -Z.
        Aim(sun, Quaternion.Normalize(cameraRotation * Quaternion.CreateFromYawPitchRoll(Azimuth, -Elevation, 0f)));
    }

    public static void Despawn(EntitySystem owner, ref Entity sun)
    {
        if (sun.IsAlive()) owner.DespawnEntity(sun);
        sun = Entity.Null;
    }

    private static void Aim(Entity sun, Quaternion rotation)
    {
        ref var transform = ref sun.Get<TransformComponent>();
        transform.Rotation = rotation;
        transform.Scale = Vector3.One;
        transform.WorldMatrix = transform.LocalMatrix; // no parent: world = local, visible to LightGatherSystem this frame
    }
}
