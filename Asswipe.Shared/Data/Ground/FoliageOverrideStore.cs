using System.Collections.Concurrent;

namespace Asswipe.Shared.Data.Ground;

public enum FoliageOverrideState : byte
{
    None = 0,
    Removed = 1,
    Felled = 2,
    Burned = 3,
    Damaged = 4,
    PromotedToEntity = 5
}

public readonly record struct FoliageOverrideRecord(
    FoliageOverrideState State,
    float Health = 1f,
    ulong TimestampTick = 0);

/// <summary>
/// Sparse, thread-safe store of modified/felled/removed planetary foliage instances keyed by <see cref="FoliageId"/>.
/// Untouched forests consume zero memory and zero save-file bytes.
/// </summary>
public sealed class FoliageOverrideStore
{
    private readonly ConcurrentDictionary<ulong, FoliageOverrideRecord> _overrides = new();
    private int _version;

    /// <summary>Monotonically incremented whenever an override changes so render/collider cell caches know to refresh.</summary>
    public int Version => Volatile.Read(ref _version);

    public int Count => _overrides.Count;

    public bool TryGet(FoliageId id, out FoliageOverrideRecord record) => _overrides.TryGetValue(id.Value, out record);

    public bool IsSuppressed(FoliageId id)
    {
        if (!_overrides.TryGetValue(id.Value, out var rec)) return false;
        return rec.State is FoliageOverrideState.Removed or FoliageOverrideState.Felled or FoliageOverrideState.PromotedToEntity;
    }

    public void Set(FoliageId id, FoliageOverrideRecord record)
    {
        if (record.State == FoliageOverrideState.None)
            _overrides.TryRemove(id.Value, out _);
        else
            _overrides[id.Value] = record;
        Interlocked.Increment(ref _version);
    }

    public void MarkRemoved(FoliageId id, ulong tick = 0) => Set(id, new FoliageOverrideRecord(FoliageOverrideState.Removed, 0f, tick));
    public void MarkFelled(FoliageId id, ulong tick = 0) => Set(id, new FoliageOverrideRecord(FoliageOverrideState.Felled, 0f, tick));
    public void MarkPromoted(FoliageId id, ulong tick = 0) => Set(id, new FoliageOverrideRecord(FoliageOverrideState.PromotedToEntity, 1f, tick));

    public void Clear()
    {
        if (_overrides.IsEmpty) return;
        _overrides.Clear();
        Interlocked.Increment(ref _version);
    }

    public IEnumerable<KeyValuePair<FoliageId, FoliageOverrideRecord>> Enumerate()
    {
        foreach (var (k, v) in _overrides)
            yield return new KeyValuePair<FoliageId, FoliageOverrideRecord>(new FoliageId(k), v);
    }
}
