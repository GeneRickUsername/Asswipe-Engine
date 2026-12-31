using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;
using Asswipe.Shared.Movement;

namespace Asswipe.Shared.Systems.Movement;

/// <summary>
/// The combat lanes: a cache of the world's <see cref="LaneTrackComponent"/> tracks and <see cref="FreeRoamZoneComponent"/>
/// zones (refreshed each frame by CombatMovementSystem), which track a position belongs to (<see cref="NearestTrack"/>), the
/// pull that draws free characters onto one (<see cref="LanePull"/>), arena-end release (<see cref="UpdateArenaRelease"/>) and
/// the lookups the camera and AI use. How far a track captures and pulls is on the track itself
/// (<see cref="LaneTrackComponent"/>), so it is authored per track.
/// </summary>
public sealed class LaneTrackSystem : EntitySystem
{
    private readonly QueryDescription _tracks = new QueryDescription().WithAll<LaneTrackComponent, TransformComponent>();
    private readonly QueryDescription _zones = new QueryDescription().WithAll<FreeRoamZoneComponent, TransformComponent>();

    private readonly List<(Vector3D<double> Origin, Quaternion Rotation, LaneTrackComponent Track)> _trackList = new();
    private readonly List<(Vector3D<double> Center, Quaternion Rotation, Vector3 HalfExtents)> _zoneList = new();
    /// <summary>Each track's end behaviour with Auto resolved (parallel to <see cref="_trackList"/>).</summary>
    private readonly List<(LaneEndMode Min, LaneEndMode Max)> _trackEnds = new();
    private readonly List<(Vector3 Center, Quaternion Rotation, Vector3 HalfExtents)> _zonesRelative = new();
    /// <summary>Characters that walked off an Arena end and move freely until they come back onto the track.</summary>
    private readonly Dictionary<Entity, bool> _arenaRelease = new();

    /// <summary>The track at an index <see cref="NearestTrack"/> returned: its origin, rotation and data.</summary>
    public (Vector3D<double> Origin, Quaternion Rotation, LaneTrackComponent Track) TrackAt(int index) => _trackList[index];

    /// <summary>The resolved end behaviour of the track at an index.</summary>
    public (LaneEndMode Min, LaneEndMode Max) TrackEnds(int index) => _trackEnds[index];

    /// <summary>Reads the tracks and zones from the world and resolves each track's ends (once a frame, before characters move).</summary>
    public void Refresh()
    {
        _trackList.Clear();
        Core.World.Query(in _tracks, (ref LaneTrackComponent track, ref TransformComponent t) =>
            _trackList.Add((t.Position, t.Rotation, track)));
        _zoneList.Clear();
        Core.World.Query(in _zones, (ref FreeRoamZoneComponent zone, ref TransformComponent t) =>
            _zoneList.Add((t.Position, t.Rotation, zone.HalfExtents)));
        _trackEnds.Clear();
        foreach (var (origin, rotation, track) in _trackList)
        {
            _zonesRelative.Clear();
            foreach (var (c, r, h) in _zoneList) _zonesRelative.Add(((c - origin).ToFloat(), r, h));
            _trackEnds.Add((LaneMath.ResolveEnd(track, Vector3.Zero, rotation, -1, _zonesRelative),
                            LaneMath.ResolveEnd(track, Vector3.Zero, rotation, +1, _zonesRelative)));
        }
    }

    /// <summary>The lane track frame nearest a position (cameras and aim), with the track's origin.</summary>
    public bool TryGetTrackFrame(Vector3D<double> pos, out TrackFrame frame, out Vector3D<double> origin)
    {
        int track = NearestTrack(pos);
        frame = default; origin = default;
        if (track < 0) return false;
        frame = TrackFrame.From(_trackList[track].Rotation, _trackList[track].Track);
        origin = _trackList[track].Origin;
        return true;
    }

    public int NearestTrack(Vector3D<double> pos)
    {
        int best = -1;
        double bestDist = double.MaxValue;
        for (int i = 0; i < _trackList.Count; i++)
        {
            var frame = TrackFrame.From(_trackList[i].Rotation, _trackList[i].Track);
            var rel = (pos - _trackList[i].Origin).ToFloat();
            var (along, across) = frame.Project(rel);
            float height = Vector3.Dot(rel, frame.Up);
            // A local zone: the lanes plus a small margin, over the track's length (plus the Arena-end run-off).
            float halfWidth = frame.Track.LaneCount * frame.Track.LaneWidth * 0.5f + frame.Track.CaptureMargin;
            if (frame.Track.HalfLength > 0f && MathF.Abs(along) > frame.Track.HalfLength + frame.Track.EndRunOff) continue;
            if (MathF.Abs(height) > frame.Track.HeightLimit) continue;
            if (MathF.Abs(across) > halfWidth) continue;
            double d = MathF.Abs(across) + MathF.Abs(height) * 0.1f;
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    /// <summary>
    /// Free characters near a lane zone are drawn onto it: a sideways velocity towards the nearest track, strongest at the
    /// capture line and fading out over the track's PullRange, unless the character is already moving away from it.
    /// </summary>
    public Vector3 LanePull(Vector3D<double> pos, Vector3 hVel)
    {
        Vector3 best = Vector3.Zero;
        float bestStrength = 0f;
        for (int i = 0; i < _trackList.Count; i++)
        {
            var frame = TrackFrame.From(_trackList[i].Rotation, _trackList[i].Track);
            var rel = (pos - _trackList[i].Origin).ToFloat();
            var (along, across) = frame.Project(rel);
            if (frame.Track.HalfLength > 0f && MathF.Abs(along) > frame.Track.HalfLength) continue;
            if (MathF.Abs(Vector3.Dot(rel, frame.Up)) > frame.Track.PullHeightLimit) continue;
            float edge = frame.Track.LaneCount * frame.Track.LaneWidth * 0.5f + frame.Track.CaptureMargin;
            float outside = MathF.Abs(across) - edge;
            if (outside <= 0f || outside >= frame.Track.PullRange) continue;
            Vector3 toward = -frame.Across * MathF.Sign(across);
            if (Vector3.Dot(hVel, -toward) > 0.5f) continue; // walking away: let it go
            float strength = 1f - outside / frame.Track.PullRange;
            if (strength > bestStrength) { bestStrength = strength; best = toward * (frame.Track.PullSpeed * strength); }
        }
        return best;
    }

    /// <summary>
    /// Arena ends: past the end of a track whose end resolves to <see cref="LaneEndMode.Arena"/>, the character is released
    /// into free movement; it returns to lane mode once it is <see cref="LaneMath.ArenaReturnMargin"/> back inside the track
    /// (the gap stops it flickering between modes at the line). Off every track the last state holds.
    /// </summary>
    public bool UpdateArenaRelease(Entity entity, Vector3D<double> pos, int trackIndex)
    {
        bool released = _arenaRelease.GetValueOrDefault(entity);
        if (trackIndex < 0) return released;
        var track = _trackList[trackIndex].Track;
        if (track.HalfLength <= 0f) { _arenaRelease.Remove(entity); return false; }
        var frame = TrackFrame.From(_trackList[trackIndex].Rotation, track);
        float along = Vector3.Dot((pos - _trackList[trackIndex].Origin).ToFloat(), frame.Along);
        var ends = _trackEnds[trackIndex];
        var end = along < 0f ? ends.Min : ends.Max;
        if (MathF.Abs(along) > track.HalfLength) released = end == LaneEndMode.Arena;
        else if (MathF.Abs(along) < track.HalfLength - LaneMath.ArenaReturnMargin) released = false;
        _arenaRelease[entity] = released;
        return released;
    }

    /// <summary>True while the character is in free movement because it walked off an Arena end of a track.</summary>
    public bool IsReleasedToArena(Entity entity) => _arenaRelease.GetValueOrDefault(entity);

    /// <summary>The resolved end behaviour (-X end, +X end) of the track nearest <paramref name="pos"/>.</summary>
    public bool TryGetTrackEnds(Vector3D<double> pos, out LaneEndMode min, out LaneEndMode max)
    {
        int track = NearestTrack(pos);
        min = max = LaneEndMode.Block;
        if (track < 0 || track >= _trackEnds.Count) return false;
        (min, max) = _trackEnds[track];
        return true;
    }

    public bool InZone(Vector3D<double> pos)
    {
        foreach (var (center, rotation, half) in _zoneList)
            if (LaneMath.InsideZone((pos - center).ToFloat() + new Vector3(0f, 0.01f, 0f), rotation, half)) return true;
        return false;
    }

    /// <summary>Lane centre (world) of a lane on the track nearest <paramref name="pos"/> (AI and tests).</summary>
    public bool TryGetLanePosition(Vector3D<double> pos, int lane, out Vector3D<double> lanePos)
    {
        lanePos = pos;
        int track = NearestTrack(pos);
        if (track < 0) return false;
        var frame = TrackFrame.From(_trackList[track].Rotation, _trackList[track].Track);
        var rel = (pos - _trackList[track].Origin).ToFloat();
        var (along, _) = frame.Project(rel);
        lanePos = _trackList[track].Origin + (frame.Along * along + frame.Across * frame.LaneOffset(frame.ClampLane(lane)) + frame.Up * Vector3.Dot(rel, frame.Up)).ToDouble();
        return true;
    }
}
