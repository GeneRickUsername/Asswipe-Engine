using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Wormholes;
using Asswipe.Client.Systems.Movement;
using Asswipe.Client.Graphics.Passes;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Wormholes;

/// <summary>Puts a dark sphere where a mouth is that isn't seen through (WormholeSightSystem), keeps the camera out of it, and has it come close to the player on their way through (WormholeZoom): someone who has just come through has the mouth right
/// behind them, where the camera wants to be. Runs before CameraSystem builds the view.</summary>
public sealed class WormholeViewSystem : EntitySystem
{
    private const string Surface = "WormholeSurface";

    [Dependency] private WormholeSystem _wormholes = default!;
    [Dependency] private AimCameraSystem _aim = default!;

    [Dependency] private WormholePass _pass = default!;

    private readonly List<Entity> _surfaces = [];
    private readonly List<Wormhole> _dark = [];

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => -8; // after AimCameraFramingSystem

    public override void Update(float deltaTime)
    {
        ShowMouths();
        if (_wormholes.Open.Count > 0) KeepOut();
    }

    private void ShowMouths()
    {
        _dark.Clear();
        // The one that is seen through is drawn by the pass, and nothing may stand in front of its far mouth.
        foreach (var hole in _wormholes.Open) if (_pass.Sight is not { } sight || !hole.Joins(sight.Hole) && !hole.Joins(sight.Hole.Back)) _dark.Add(hole);
        _surfaces.RemoveAll(e => !SkeletonHierarchy.IsAlive(e));
        while (_surfaces.Count > _dark.Count)
        {
            DespawnEntity(_surfaces[^1]);
            _surfaces.RemoveAt(_surfaces.Count - 1);
        }
        while (_surfaces.Count < _dark.Count) _surfaces.Add(Proto.SpawnFromPrototype(Surface));
        for (int i = 0; i < _surfaces.Count; i++)
        {
            var hole = _dark[i];
            ref var at = ref _surfaces[i].Get<TransformComponent>();
            var size = new Vector3((float)hole.Radius);
            if ((at.Position - hole.Near.Center).LengthSquared < 1e-8 && at.Scale == size && at.Rotation == hole.Near.Facing) continue;
            (at.Position, at.Rotation, at.Scale) = (hole.Near.Center, hole.Near.Facing, size);
            at.WorldMatrix = at.LocalMatrix;
            if (!_surfaces[i].Has<TransformDirtyComponent>()) AddComponent(_surfaces[i], new TransformDirtyComponent());
        }
    }

    private void KeepOut()
    {
        if (!_aim.Active || !SkeletonHierarchy.IsAlive(_aim.Player) || !_aim.Player.Has<CharacterRigComponent>()) return;
        var rig = _aim.Player.Get<CharacterRigComponent>();
        if (!SkeletonHierarchy.IsAlive(rig.Camera)) return;
        ref var camera = ref rig.Camera.Get<TransformComponent>();
        float gap = _wormholes.Rules.CameraGap;
        // From over the player's head, which is out of every mouth that their feet are out of.
        var from = _aim.Player.Get<TransformComponent>().Position + (CombatMovementSystem.UpOf(_aim.Player) * _wormholes.Rules.CameraHeight).ToDouble();
        var way = camera.Position - from;
        double length = way.Length;
        if (length < 1e-6) return;
        way /= length;
        var feet = _aim.Player.Get<TransformComponent>().Position;
        // It comes closer on the way in, stays close in the throat, and goes back on the way out.
        double away = double.PositiveInfinity;
        var throat = _wormholes.ThroatAround(feet, out var into);
        if (throat is { } within)
        {
            double depth = WormholeThroat.At(within, into.Of(feet)).Depth;
            away = Math.Min(depth, within.Length - depth);
        }
        else foreach (var hole in _wormholes.Open) if (_wormholes.From(feet, hole) is { } seen) away = Math.Min(away, seen.Before(feet));
        length = WormholeZoom.Length(length, away, throat != null, _wormholes.Rules.CameraClose, _wormholes.Rules.CameraNear, gap);
        if (throat is { } around)
        {
            // Between both ends of the throat. Near one it is right behind the player, who has just come in or is about to go out.
            var place = WormholeThroat.At(around, into.Of(from));
            double goes = place.Depth - WormholeThroat.At(around, into.Of(from + way)).Depth;
            double least = Math.Min(gap, around.Length / 2.0), room = goes > 0.0 ? place.Depth - least : around.Length - least - place.Depth;
            if (Math.Abs(goes) > 1e-6) length = Math.Clamp(room / Math.Abs(goes), 0.0, Math.Max(length, 0.0));
        }
        foreach (var hole in _wormholes.Open)
        {
            if (_wormholes.From(from, hole) is not { } seen) continue;
            var wide = seen with { Radius = hole.Radius + gap };
            if (!wide.Meets(from, way.ToFloat(), out double at) || at >= length) continue;
            length = at;
        }
        camera.Position = from + way * length;
        // Whoever rides in front of the middle of a car is past the surface before the car is through: the camera waits outside.
        foreach (var hole in _wormholes.Open)
        {
            if (_wormholes.From(from, hole) is not { } seen || seen == hole || !seen.Holds(camera.Position)) continue;
            var off = camera.Position - seen.Near.Center;
            if (off.Length > 1e-6) camera.Position = seen.Near.Center + off / off.Length * (seen.Radius + gap);
        }
        camera.WorldMatrix = camera.LocalMatrix;
    }
}
