using System.Numerics;

namespace Asswipe.Shared.Editor;

/// <summary>
/// The part tree of a craft, as in KSP: one root, every other part attached to exactly one parent. Parts that don't lead
/// back to the root are loose.
/// </summary>
public static class CraftTree
{
    public static T? Find<T>(IReadOnlyList<T> parts, int id) where T : CraftNode
    {
        for (int i = 0; i < parts.Count; i++)
            if (parts[i].PartId == id) return parts[i];
        return null;
    }

    /// <summary>The seeds and everything attached below them.</summary>
    public static HashSet<int> Branch<T>(IReadOnlyList<T> parts, IEnumerable<int> seeds) where T : CraftNode
    {
        var children = parts.Where(p => p.ParentPartId >= 0).ToLookup(p => p.ParentPartId, p => p.PartId);
        var ids = new HashSet<int>();
        var open = new Stack<int>(seeds);
        while (open.Count > 0)
        {
            int id = open.Pop();
            if (!ids.Add(id)) continue;
            foreach (int child in children[id]) open.Push(child);
        }
        return ids;
    }

    /// <summary>The part at the top of the branch that <paramref name="id"/> is in.</summary>
    public static int Top<T>(IReadOnlyList<T> parts, int id) where T : CraftNode
    {
        var seen = new HashSet<int>();
        while (seen.Add(id) && Find(parts, id) is { ParentPartId: >= 0 } part && Find(parts, part.ParentPartId) != null)
            id = part.ParentPartId;
        return id;
    }

    /// <summary>Makes a part the top of its branch: every link between it and the old top turns round. False if it already was.</summary>
    public static bool Reroot<T>(IReadOnlyList<T> parts, int id) where T : CraftNode
    {
        if (Find(parts, id) is not { ParentPartId: >= 0 } part) return false;
        int newParent = -1;
        var seen = new HashSet<int>();
        for (T? at = part; at != null && seen.Add(at.PartId);)
        {
            int above = at.ParentPartId;
            at.ParentPartId = newParent;
            newParent = at.PartId;
            at = above >= 0 ? Find(parts, above) : null;
        }
        return true;
    }

    /// <summary>
    /// Attaches every part that <paramref name="needsParent"/> picks to the nearest part already attached to
    /// <paramref name="root"/>, nearest first (crafts saved without a tree, things dropped by hand).
    /// </summary>
    public static void AttachNearest<T>(IReadOnlyList<T> parts, int root, Func<T, bool> needsParent, Func<T, (Vector3 Min, Vector3 Max)> box) where T : CraftNode
    {
        var inTree = Branch(parts, [root]);
        var waiting = parts.Where(p => !inTree.Contains(p.PartId) && needsParent(p)).ToList();
        var best = waiting.ToDictionary(p => p, _ => (Gap: float.MaxValue, Parent: -1));

        void Offer(T parent)
        {
            var (min, max) = box(parent);
            foreach (var p in waiting)
            {
                var (pMin, pMax) = box(p);
                float gap = BoxGap(min, max, pMin, pMax);
                if (gap < best[p].Gap) best[p] = (gap, parent.PartId);
            }
        }

        foreach (var p in parts) if (inTree.Contains(p.PartId)) Offer(p);
        while (waiting.Count > 0)
        {
            T next = waiting.MinBy(p => best[p].Gap)!;
            if (best[next].Parent < 0) return;
            waiting.Remove(next);
            next.ParentPartId = best[next].Parent;
            Offer(next);
        }
    }

    /// <summary>Distance between two axis-aligned boxes, 0 when they touch.</summary>
    public static float BoxGap(Vector3 aMin, Vector3 aMax, Vector3 bMin, Vector3 bMax) =>
        Vector3.Max(Vector3.Max(aMin - bMax, bMin - aMax), Vector3.Zero).Length();
}
