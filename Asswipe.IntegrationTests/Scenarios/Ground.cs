using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Systems.Space;
using System.Numerics;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Maps have no gravity of their own. This gives them 1 g toward their floor, for scenarios in which people stand on it.</summary>
public static class Ground
{
    /// <summary>Reaches everywhere in a space, and not into the next one.</summary>
    private const float Reach = 6000f;

    /// <summary>Plays a map, with gravity in it and in every space it brings.</summary>
    public static bool PlayOnGround(this SinglePlayerSystem sp, string map)
    {
        if (!sp.Play(map)) return false;
        foreach (int slot in ScenarioApp.Sys<SpaceSystem>().Map.Open.ToList()) Pull(slot);
        return true;
    }

    /// <summary>Opens a map as one more space, with gravity in it.</summary>
    public static int OpenOnGround(this SpaceSystem spaces, string map, out string error)
    {
        int slot = spaces.Open(map, mapInit: true, out error);
        if (slot > 0) Pull(slot);
        return slot;
    }

    /// <summary>Gravity for a whole space. It goes when its map does.</summary>
    public static Entity Pull(int slot)
    {
        var spaces = ScenarioApp.Sys<SpaceSystem>();
        var box = ScenarioApp.C.PrototypeManager.SpawnFromPrototype("GravityBox");
        box.Get<TransformComponent>().Position = spaces.Map.Middle(slot);
        box.Get<GravityBoxComponent>().Size = new Vector3(Reach);
        box.Add(new MapEntityComponent { MapId = spaces.EntityOf(slot).Get<MapEntityComponent>().MapId });
        return box;
    }
}
