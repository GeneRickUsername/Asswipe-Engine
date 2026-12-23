using System.Numerics;
using Asswipe.Client.Audio.Acoustics;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.IntegrationTests;

/// <summary>A made-up place for sound tests: solid boxes, each with a material.</summary>
public sealed class BoxScene : IAcousticScene
{
    private readonly List<(Vector3 Center, Vector3 Half, AcousticMaterialPrototype Material)> _boxes = new();

    public BoxScene Add(Vector3 center, Vector3 size, AcousticMaterialPrototype material)
    {
        _boxes.Add((center, size * 0.5f, material));
        return this;
    }

    /// <summary>A closed room centred on the origin, its walls 0.4 m thick outside <paramref name="inside"/>.</summary>
    public static BoxScene Room(Vector3 inside, AcousticMaterialPrototype material)
    {
        const float wall = 0.4f;
        var outside = inside + new Vector3(wall * 2f);
        var scene = new BoxScene();
        foreach (float side in new[] { -1f, 1f })
        {
            scene.Add(new Vector3(side * (inside.X + wall) / 2f, 0f, 0f), new Vector3(wall, outside.Y, outside.Z), material);
            scene.Add(new Vector3(0f, side * (inside.Y + wall) / 2f, 0f), new Vector3(outside.X, wall, outside.Z), material);
            scene.Add(new Vector3(0f, 0f, side * (inside.Z + wall) / 2f), new Vector3(outside.X, outside.Y, wall), material);
        }
        return scene;
    }

    public bool Trace(Vector3 origin, Vector3 direction, float maxDistance, out AcousticHit hit)
    {
        hit = default;
        bool found = false;
        for (int i = 0; i < _boxes.Count; i++)
        {
            var (center, half, material) = _boxes[i];
            if (!MapMath.RayBox(origin, direction, center, Quaternion.Identity, half, maxDistance, out float distance, out var normal)) continue;
            maxDistance = distance;
            hit = new AcousticHit { Distance = distance, Normal = normal, Material = material, Surface = i };
            found = true;
        }
        return found;
    }
}
