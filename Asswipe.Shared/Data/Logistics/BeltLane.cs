namespace Asswipe.Shared.Data.Logistics;

/// <summary>
/// Factorio-style distance/gap-based transport lane: stores only the spacing between consecutive items rather than
/// moving every item entity each tick. Advancing a flowing lane of 1,000 items is O(1) — only the front gap decrements!
/// </summary>
public sealed class BeltLane
{
    public struct Slot
    {
        public string ItemId;
        /// <summary>Distance (m) from the exit (for slot 0) or from the previous item ahead of it (for slot i > 0).</summary>
        public float Gap;
    }

    public readonly float Length;
    public readonly float ItemSpacing;
    private readonly List<Slot> _slots = new();
    private float _usedLength;

    public BeltLane(float length = 4.0f, float itemSpacing = 0.25f)
    {
        Length = MathF.Max(0.25f, length);
        ItemSpacing = MathF.Max(0.05f, itemSpacing);
    }

    public IReadOnlyList<Slot> Slots => _slots;
    public int Count => _slots.Count;
    public bool HasFrontItem => _slots.Count > 0 && _slots[0].Gap <= 1e-4f;

    /// <summary>O(1) lane advance when flowing; compresses gaps behind blocked items when backed up.</summary>
    public void Advance(float distance)
    {
        if (distance <= 0f || _slots.Count == 0) return;

        // Fast path: lead item hasn't reached the exit yet -> single O(1) subtraction moves the entire line!
        var head = _slots[0];
        if (head.Gap > 0f)
        {
            float move = MathF.Min(distance, head.Gap);
            head.Gap -= move;
            _slots[0] = head;
            _usedLength -= move;
            distance -= move;
            if (distance <= 1e-5f) return;
        }

        // Back-pressure compression: lead item is stopped at exit (Gap == 0); close the first positive gap behind it.
        for (int i = 1; i < _slots.Count && distance > 1e-5f; i++)
        {
            var s = _slots[i];
            if (s.Gap <= ItemSpacing) continue;
            float slack = s.Gap - ItemSpacing;
            float move = MathF.Min(distance, slack);
            s.Gap -= move;
            _slots[i] = s;
            _usedLength -= move;
            distance -= move;
        }
    }

    /// <summary>Inserts an item at the back of the lane if there is at least <see cref="ItemSpacing"/> clearance.</summary>
    public bool TryInsertAtBack(string itemId)
    {
        if (string.IsNullOrEmpty(itemId)) return false;
        if (_slots.Count == 0)
        {
            _slots.Add(new Slot { ItemId = itemId, Gap = Length });
            _usedLength = Length;
            return true;
        }
        float tailFree = Length - _usedLength;
        if (tailFree < ItemSpacing) return false;
        _slots.Add(new Slot { ItemId = itemId, Gap = tailFree });
        _usedLength = Length;
        return true;
    }

    /// <summary>Takes the item waiting at the front exit (Gap == 0) in O(1).</summary>
    public bool TryTakeFromFront(out string itemId)
    {
        if (_slots.Count == 0 || _slots[0].Gap > 1e-4f)
        {
            itemId = string.Empty;
            return false;
        }
        itemId = _slots[0].ItemId;
        _slots.RemoveAt(0);
        if (_slots.Count == 0) _usedLength = 0f;
        return true;
    }
}
