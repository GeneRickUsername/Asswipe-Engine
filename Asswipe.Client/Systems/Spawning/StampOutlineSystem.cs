using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Overlay;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Spawning;

/// <summary>Draws the box round a level where it would be stamped, at its true size, and the way it would go from there.</summary>
public sealed class StampOutlineSystem : EntitySystem
{
    [Dependency] private LevelStampSystem _stamps = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;

    private static readonly Vector4 Fine = new(0.4f, 1f, 0.6f, 0.95f), Bad = new(1f, 0.35f, 0.3f, 0.95f), Way = new(0.4f, 0.75f, 1f, 0.8f);
    private const int PathPoints = 96;

    private readonly OverlayPen _pen = new();
    private readonly List<Vector3D<double>> _path = new();
    private Entity _canvas = Entity.Null;

    /// <summary>Lines drawn in the last frame (tests).</summary>
    public int Lines => _canvas.IsAlive() ? _pen.LineCount : 0;

    /// <summary>Shows where a stamp would be. False, with the reason, when it can't be there.</summary>
    public bool Show(in LevelStampComponent what, in TransformComponent stands, out string error)
    {
        bool fine = _stamps.TryPreview(what, stands, PathPoints, _path, out int slot, out var at, out var turn, out var hull, out error);
        Begin();
        if (at == default && !fine) return false;
        // Seen from another space it lies where that one is.
        int here = _spaces.SlotAt(RenderFrameContext.CameraPosition.ToDouble());
        if (!_ships.Between(slot, here, out var pose)) return fine;
        Box(pose.Of(at), Quaternion.Normalize(pose.TurnFloat * turn), hull, fine ? Fine : Bad);
        for (int i = 1; i < _path.Count; i++) _pen.Line(pose.Of(_path[i - 1]), pose.Of(_path[i]), Way);
        return fine;
    }

    /// <summary>Marks a point, for something that is about to be put there.</summary>
    public void Show(in SpawnSpot spot, float size = 0.5f)
    {
        Begin();
        _pen.Axes(spot.At, spot.Turn, size);
        _pen.Circle(spot.At, Vector3.Transform(Vector3.UnitX, spot.Turn), Vector3.Transform(Vector3.UnitZ, spot.Turn), size * 0.5f, Fine);
    }

    public void Hide()
    {
        if (_canvas.IsAlive()) Proto.DespawnWidget(_canvas);
        _canvas = Entity.Null;
    }

    private void Begin()
    {
        if (!_canvas.IsAlive()) _canvas = Proto.SpawnWidget("SpawnOverlay", layer: 4);
        _pen.Begin(this, _canvas);
    }

    private void Box(in Vector3D<double> at, Quaternion turn, in ShipHull hull, Vector4 color) => DrawBox(_pen, at, turn, hull, color);

    public static void DrawBox(OverlayPen pen, in Vector3D<double> at, Quaternion turn, ShipHull hull, Vector4 color, float thickness = 2f)
    {
        var middle = at;
        Vector3D<double> Corner(int i) => middle + Vector3.Transform(hull.Center + hull.Half * new Vector3((i & 1) != 0 ? 1f : -1f, (i & 2) != 0 ? 1f : -1f, (i & 4) != 0 ? 1f : -1f), turn).ToDouble();
        for (int i = 0; i < 8; i++)
            for (int bit = 1; bit <= 4; bit <<= 1)
                if ((i & bit) == 0) pen.Line(Corner(i), Corner(i | bit), color, thickness);
    }
}
