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

/// <summary>Puts a dark sphere where a mouth is that isn't seen through (WormholeSightSystem), and keeps the camera out of it: someone who has just come through has the mouth right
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
        foreach (var hole in _wormholes.Open) if (_pass.Sight is not { } sight || hole != sight.Hole && hole != sight.Hole.Back) _dark.Add(hole);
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
            if (at.Position == hole.Near.Center && at.Scale == size && at.Rotation == hole.Near.Facing) continue;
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
        foreach (var hole in _wormholes.Open)
        {
            var wide = hole with { Radius = hole.Radius + gap };
            if (!wide.Meets(from, way.ToFloat(), out double at) || at >= length) continue;
            length = at;
        }
        camera.Position = from + way * length;
        camera.WorldMatrix = camera.LocalMatrix;
    }
}
