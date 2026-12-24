using System.Numerics;
using Asswipe.Shared.Maps;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>The maps someone came through on the way into a stamped level, outermost first.</summary>
public sealed class MapEditorLevels
{
    /// <summary>A map as it was left, with what was looked at.</summary>
    public sealed record Place(MapDocument Doc, string MapId, bool Unsaved, int Selected, Vector3D<double> Focus, float Distance);

    private readonly List<Place> _outer = new();

    /// <summary>It was already said that the changes to the inner level would be lost.</summary>
    public bool Warned { get; set; }
    public bool Any => _outer.Count > 0;
    public IEnumerable<string> Names => _outer.Select(p => p.MapId);

    public bool Holds(string mapId) => _outer.Any(p => p.MapId.Equals(mapId, StringComparison.OrdinalIgnoreCase));

    public void Push(Place from)
    {
        _outer.Add(from);
        Warned = false;
    }

    public Place Pop()
    {
        var place = _outer[^1];
        _outer.RemoveAt(_outer.Count - 1);
        Warned = false;
        return place;
    }

    public void Clear()
    {
        _outer.Clear();
        Warned = false;
    }
}

/// <summary>Measures from one click to the next.</summary>
public sealed class MapRuler
{
    public bool On { get; private set; }
    public Vector3D<double>? From { get; private set; }
    public Vector3D<double>? To { get; private set; }
    public double? Length => From is { } from && To is { } to ? (to - from).Length : null;

    public void Toggle()
    {
        On = !On;
        Clear();
    }

    public void Clear() => (From, To) = (null, null);

    public void Click(in Vector3D<double> at)
    {
        if (From == null || To != null) (From, To) = (at, null);
        else To = at;
    }
}
