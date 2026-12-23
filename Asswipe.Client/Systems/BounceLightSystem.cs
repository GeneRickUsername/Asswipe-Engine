using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Lights;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Blocks;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Graphics;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Client.Systems;

/// <summary>
/// Tells the passes that bounce light which space the camera is in, how big it is, what light comes from its sky, and where walls
/// were built or broken.
/// </summary>
public sealed class BounceLightSystem : EntitySystem
{
    [Dependency] private KeptLightPass _kept = default!;
    [Dependency] private LiveLightPass _live = default!;
    [Dependency] private AtmospherePass _atmosphere = default!;
    [Dependency] private SpaceSystem _spaces = default!;

    private static readonly QueryDescription Brushes = new QueryDescription().WithAll<MapBrushComponent, TransformComponent>();
    private static readonly QueryDescription Grids = new QueryDescription().WithAll<BlockGridComponent, TransformComponent>();

    private readonly List<LightKey> _lights = [];
    private Vector3 _min, _max;
    private float _wait;
    private int _slot = -1;

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>After the lights and the sky are known, before VulkanRenderSystem draws.</summary>
    public override int Order => -5;

    public KeptLightPass Kept => _kept;
    public LiveLightPass Live => _live;
    /// <summary>The light of the sky this frame.</summary>
    public SkyLight Sky { get; private set; } = SkyLight.Plain;
    /// <summary>What lies outside of the space's walls is under that sky.</summary>
    public bool OpenSky { get; private set; }
    /// <summary>This frame's lights, in the order the shaders have them.</summary>
    public IReadOnlyList<LightKey> Lights => _lights;

    public override void RegisterSystem() =>
        _kept.Rules = _live.Rules = Proto.TryIndex<BounceLightPrototype>(BounceLightPrototype.DefaultId) ?? new BounceLightPrototype();

    [Event]
    public void OnMapUnloaded(ref MapUnloadedEvent ev)
    {
        _kept.Clear();
        _live.Clear();
        _slot = -1;
    }

    [Event]
    public void OnBlockChanged(Entity<BlockGridComponent> ent, ref BlockChangedEvent ev)
    {
        if (ev.Before == ev.After || !ent.Owner.Has<TransformComponent>()) return;
        ref var place = ref ent.Owner.Get<TransformComponent>();
        Vector3 at = place.Position.ToFloat() + Vector3.Transform(ev.Cell.Center, place.Rotation);
        _kept.Disturb(at);
        _wait = MathF.Min(_wait, 0.1f); // it may have outgrown its probes
    }

    public override unsafe void Update(float deltaTime)
    {
        _lights.Clear();
        ref readonly var lights = ref RenderFrameContext.LightBufferContext;
        for (int i = 0; lights.HostLightsPtr != null && i < lights.ActiveLightCount; i++) _lights.Add(new LightKey(lights.HostLightsPtr[i]));

        Sky = SkyLight.Of(_atmosphere.View, _atmosphere.Space);
        OpenSky = _atmosphere.View != null || _atmosphere.Space != null;

        int slot = _spaces.SlotAt(RenderFrameContext.CameraPosition.ToDouble());
        if ((_wait -= deltaTime) > 0f && slot == _slot) return;
        (_wait, _slot) = (_kept.Rules.Often, slot);
        if (Measure(slot)) _kept.Enter(slot, _min, _max);
        else _kept.Leave();
    }

    /// <summary>The box round everything solid in a space.</summary>
    private bool Measure(int slot)
    {
        (_min, _max) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
        Core.World.Query(in Brushes, (Entity e, ref MapBrushComponent brush, ref TransformComponent t) =>
        {
            if (!brush.Visible || _spaces.SlotOf(e) != slot) return;
            Add(t.Position.ToFloat(), -brush.Size * 0.5f, brush.Size * 0.5f, t.Rotation);
        });
        Core.World.Query(in Grids, (Entity e, ref BlockGridComponent grid, ref TransformComponent t) =>
        {
            if (grid.Grid.BlockCount == 0 || _spaces.SlotOf(e) != slot) return;
            var (min, end) = grid.Grid.Bounds();
            Add(t.Position.ToFloat(), min.Corner, end.Corner, t.Rotation);
        });
        return _min.X <= _max.X;
    }

    private void Add(Vector3 at, Vector3 min, Vector3 max, Quaternion turn)
    {
        for (int corner = 0; corner < 8; corner++)
        {
            Vector3 p = at + Vector3.Transform(new Vector3((corner & 1) == 0 ? min.X : max.X, (corner & 2) == 0 ? min.Y : max.Y, (corner & 4) == 0 ? min.Z : max.Z), turn);
            (_min, _max) = (Vector3.Min(_min, p), Vector3.Max(_max, p));
        }
    }
}
