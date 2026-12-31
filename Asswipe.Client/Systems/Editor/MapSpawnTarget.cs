using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Spawning;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Maps;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Editor;

/// <summary>What the spawn menu puts down while the Map Editor is open becomes a part of the map.</summary>
public sealed class MapSpawnTarget(MapEditorSystem editor, PrototypeManager proto, LevelStampSystem stamps) : ISpawnTarget
{
    private const string DefaultFoe = "ArmoredFoe";

    public double Floor => 0.0;

    public bool Put(string prototype, in SpawnSpot spot, out string said)
    {
        var entry = editor.AddAt(prototype, "prop", spot);
        editor.Added(entry);
        said = editor.StatusText;
        return true;
    }

    public bool Put(SpawnPartPrototype part, in SpawnSpot spot, out string said)
    {
        var entry = editor.AddAt(part.Entity, part.ID.ToLowerInvariant(), spot, part.Lift, part.Turn);
        if (proto.Has<LaneTrackComponent>(entry)) proto.Edit(entry, (ref LaneTrackComponent l) => l.HalfLength = 12f);
        if (proto.Has<SpawnPointComponent>(entry) && proto.Get<SpawnPointComponent>(entry) is { Kind: SpawnKind.Enemy, Prototype: "" } && proto.HasEntityPrototype(DefaultFoe))
            proto.Edit(entry, (ref SpawnPointComponent s) => s.Prototype = DefaultFoe);
        editor.Added(entry);
        said = editor.StatusText;
        return true;
    }

    public bool Stamp(in LevelStampComponent what, in TransformComponent at, Entity replaced, out string said)
    {
        if (!stamps.Check(what, out said) || !stamps.TryPreview(what, at, 0, [], out _, out _, out _, out _, out said)) return false;
        var entry = replaced != Entity.Null && replaced.IsAlive() && replaced.Has<MapEntityComponent>() ? editor.Document.Find(replaced.Get<MapEntityComponent>().Uid) : null;
        entry ??= editor.Document.Add("LevelStamp");
        var (stamp, place) = (what, at);
        proto.Edit(entry, (ref LevelStampComponent s) => s = stamp);
        if (what.On.Length == 0)
        {
            proto.Edit(entry, (ref TransformComponent t) => t.Position = place.Position);
            proto.SetEuler(entry, QuaternionExtensions.ToEulerZYX(at.Rotation) * (180f / MathF.PI));
        }
        editor.Added(entry);
        said = editor.StatusText;
        return true;
    }

    public bool Remove(Entity stamp, out string said)
    {
        said = "That one isn't in the map.";
        if (!stamp.IsAlive() || !stamp.Has<MapEntityComponent>() || editor.Document.Find(stamp.Get<MapEntityComponent>().Uid) is not { } entry) return false;
        editor.Select(entry.Uid);
        editor.Handle("map:delete");
        said = editor.StatusText;
        return true;
    }

    public bool Go(Entity stamp, out string said)
    {
        said = "That one isn't in the map.";
        if (!stamp.IsAlive() || !stamp.Has<MapEntityComponent>() || editor.Document.Find(stamp.Get<MapEntityComponent>().Uid) is not { } entry) return false;
        editor.Select(entry.Uid);
        editor.Handle("map:focus");
        said = $"Looking at {editor.Describe(entry.Uid)}.";
        return true;
    }
}
