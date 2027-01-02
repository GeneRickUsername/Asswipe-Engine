using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Spawning;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Furniture;
using Asswipe.Shared.Systems.Furniture;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Client.Systems.Craft;

/// <summary>Takes a saved craft out to the test planet: it stands on the ground ahead of the spawn, with the player in its first seat.</summary>
public sealed class CraftLaunchSystem : EntitySystem
{
    [Dependency] private SinglePlayerSystem _game = default!;
    [Dependency] private LevelStampSystem _stamps = default!;
    [Dependency] private SpawnSurfaceSystem _surface = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ChairSystem _chairs = default!;

    public const string LaunchMap = "Sky";
    /// <summary>Metres between the spawn point and the near end of the craft.</summary>
    private const float Clear = 6f;
    /// <summary>It is set down from this high (m), so that it never starts in the ground.</summary>
    private const float Drop = 0.3f;
    private const float LookFrom = 60f;
    private const double WaitSeconds = 10.0;

    private static readonly QueryDescription Seats = new QueryDescription().WithAll<ChairComponent, TransformComponent, MapEntityComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -39; // after SinglePlayerSystem

    private string _craft = string.Empty;
    private double _waited;

    /// <summary>A craft is on its way out.</summary>
    public bool Busy => _craft.Length > 0;
    /// <summary>The craft that was launched last, as a stamp.</summary>
    public Entity Launched { get; private set; } = Entity.Null;
    public string LastError { get; private set; } = string.Empty;

    public bool Launch(string craft)
    {
        LastError = string.Empty;
        Launched = Entity.Null;
        if (!_game.Play(LaunchMap)) { LastError = _game.LastError; return false; }
        (_craft, _waited) = (craft, 0.0);
        return true;
    }

    public override void Update(float deltaTime)
    {
        if (!Busy) return;
        var player = _game.PlayerEntity;
        _waited += deltaTime;
        if (!player.IsAlive() || _game.ActiveMap.Length == 0) { _craft = string.Empty; return; }
        // The ground round the spawn needs a moment to be there.
        var from = player.Get<TransformComponent>();
        var up = Vector3.Transform(Vector3.UnitY, _surface.Upright(from.Position));
        if (!_stamps.TryLevel(_craft, out _, out var hull, out string error)) { Fail(error); return; }
        var ahead = from.Position + (Vector3.Transform(-Vector3.UnitZ, from.Rotation) * (Clear + hull.Half.Z)).ToDouble();
        var rayStart = ahead + (up * LookFrom).ToDouble();
        SpawnSpot spot;
        // Prefer actual physics ground so the craft waits for streamed terrain colliders instead of using the analytical sphere on frame 1.
        if (Core.WorldQuery.RaycastWorld(rayStart, -up, LookFrom * 2.5f, out var hit))
        {
            var at = rayStart + (-up).ToDouble() * hit.Distance;
            spot = new SpawnSpot(at, _surface.Upright(at));
        }
        else if (_waited < 1.5 || !_surface.TryAlong(rayStart, -up, from.Position.Y, out spot))
        {
            if (_waited > WaitSeconds) Fail("There is no ground to put it on.");
            return;
        }

        string craft = _craft;
        _craft = string.Empty;
        var stands = new TransformComponent
        {
            Position = spot.At + (up * (Drop + hull.Half.Y - hull.Center.Y)).ToDouble(),
            Rotation = spot.Turn,
            Scale = Vector3.One
        };
        Launched = _stamps.Make(new LevelStampComponent { Level = craft }, stands, mapInit: true, out error);
        if (Launched == Entity.Null) { Fail(error); return; }
        LogInfo(Seat(player) ? $"Launched '{craft}'." : $"Launched '{craft}'. It has no free seat, so you stand next to it.");
    }

    private void Fail(string why)
    {
        _craft = string.Empty;
        LastError = why;
        LogError($"Launch: {why}");
    }

    private bool Seat(Entity player)
    {
        int stamp = Launched.Get<LevelStampStateComponent>().Id;
        var chair = Entity.Null;
        Core.World.Query(in Seats, (Entity e, ref MapEntityComponent of) => { if (of.Stamp == stamp && (chair == Entity.Null || e.Id < chair.Id)) chair = e; });
        if (chair == Entity.Null || _chairs.Refusal(player, chair) != null) return false;
        var place = chair.Get<TransformComponent>();
        var back = player.Get<TransformComponent>().Position;
        _spaces.Cross(player, Chairs.Place(place, chair.Get<ChairComponent>()), Quaternion.Identity);
        if (_chairs.Sit(player, chair) is not { } why) return true;
        LogWarning($"Launch: can't sit, {why}.");
        _spaces.Cross(player, back, Quaternion.Identity);
        return false;
    }
}
