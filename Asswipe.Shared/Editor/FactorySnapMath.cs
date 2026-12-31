using System.Numerics;

namespace Asswipe.Shared.Editor;

/// <summary>
/// Pure-math KSP-style attach-node generation, node-to-node snapping, symmetry transform generation with
/// dead-center/overlap deduplication, and duplicate-part merge checks for the Factory Floor Editor.
/// </summary>
public static class FactorySnapMath
{
    public readonly struct SymmetryPlacement
    {
        public readonly Vector3 Position;
        public readonly Quaternion Rotation;
        public readonly bool Mirrored;

        public SymmetryPlacement(Vector3 position, Quaternion rotation, bool mirrored)
        {
            Position = position;
            Rotation = rotation;
            Mirrored = mirrored;
        }
    }

    /// <summary>Generates canonical KSP-style attach nodes for a part centered at the origin.</summary>
    public static List<SnapSocketDef> GenerateDefaultNodes(Vector3 size, bool isPipe = false, bool isWing = false) =>
        GenerateDefaultNodes(Vector3.Zero, size, isPipe, isWing);

    /// <summary>Generates canonical KSP-style attach nodes on the actual face centers of a part's local bounding box.</summary>
    public static List<SnapSocketDef> GenerateDefaultNodes(Vector3 localCenter, Vector3 size, bool isPipe = false, bool isWing = false)
    {
        Vector3 half = Vector3.Max(size * 0.5f, new Vector3(0.05f));
        var portal = isPipe ? SnapPortalKind.PipePort : SnapPortalKind.Solid;
        string tag = isPipe ? "pipe" : isWing ? "wing" : "hull";

        var nodes = new List<SnapSocketDef>(6)
        {
            new() { Name = "front",  LocalPosition = localCenter + new Vector3(0f, 0f,  half.Z), LocalNormal =  Vector3.UnitZ, LocalUp = Vector3.UnitY, Portal = portal, Tag = tag },
            new() { Name = "back",   LocalPosition = localCenter + new Vector3(0f, 0f, -half.Z), LocalNormal = -Vector3.UnitZ, LocalUp = Vector3.UnitY, Portal = portal, Tag = tag },
            new() { Name = "top",    LocalPosition = localCenter + new Vector3(0f,  half.Y, 0f), LocalNormal =  Vector3.UnitY, LocalUp = Vector3.UnitZ, Portal = portal, Tag = tag },
            new() { Name = "bottom", LocalPosition = localCenter + new Vector3(0f, -half.Y, 0f), LocalNormal = -Vector3.UnitY, LocalUp = Vector3.UnitZ, Portal = portal, Tag = tag },
            new() { Name = "right",  LocalPosition = localCenter + new Vector3( half.X, 0f, 0f), LocalNormal =  Vector3.UnitX, LocalUp = Vector3.UnitY, Portal = portal, Tag = tag },
            new() { Name = "left",   LocalPosition = localCenter + new Vector3(-half.X, 0f, 0f), LocalNormal = -Vector3.UnitX, LocalUp = Vector3.UnitY, Portal = portal, Tag = tag }
        };
        return nodes;
    }

    /// <summary>Transforms a single attach socket by a part's user scale and optional X-mirror flag.</summary>
    public static SnapSocketDef TransformSocket(SnapSocketDef sock, Vector3 userScale, bool mirrorX = false)
    {
        Vector3 s = new(
            MathF.Max(0.01f, MathF.Abs(userScale.X)),
            MathF.Max(0.01f, MathF.Abs(userScale.Y)),
            MathF.Max(0.01f, MathF.Abs(userScale.Z)));
        Vector3 pos = sock.LocalPosition * s;
        Vector3 norm = sock.LocalNormal / s;
        Vector3 up = sock.LocalUp;
        if (mirrorX)
        {
            pos.X = -pos.X;
            norm.X = -norm.X;
            up.X = -up.X;
        }
        norm = norm.LengthSquared() > 1e-8f ? Vector3.Normalize(norm) : Vector3.UnitZ;
        up = up.LengthSquared() > 1e-8f ? Vector3.Normalize(up) : Vector3.UnitY;
        return new SnapSocketDef
        {
            Name = sock.Name,
            LocalPosition = pos,
            LocalNormal = norm,
            LocalUp = up,
            Portal = sock.Portal,
            Tag = sock.Tag
        };
    }

    /// <summary>Transforms all attach sockets of a part by its user scale and optional X-mirror flag.</summary>
    public static List<SnapSocketDef> TransformSockets(IReadOnlyList<SnapSocketDef> sockets, Vector3 userScale, bool mirrorX = false)
    {
        var result = new List<SnapSocketDef>(sockets.Count);
        for (int i = 0; i < sockets.Count; i++)
            result.Add(TransformSocket(sockets[i], userScale, mirrorX));
        return result;
    }

    /// <summary>Returns the overlap merge radius for a part of the given bounding size.</summary>
    public static float MergeRadius(Vector3 partSize)
    {
        float minDim = MathF.Min(partSize.X, MathF.Min(partSize.Y, partSize.Z));
        return MathF.Max(0.10f, minDim * 0.35f);
    }

    /// <summary>
    /// Computes symmetry placements (1x Single, 2x Mirror, or Nx Radial) and collapses dead-center or
    /// mutually overlapping copies into a single centered piece so identical parts never stack on top of each other.
    /// </summary>
    public static void ComputeSymmetryDeduplicated(
        Vector3 pos,
        Quaternion rot,
        Vector3 partSize,
        int symmetryCount,
        bool isMirror2,
        Vector3 symOrigin,
        Vector3 radialAxis,
        List<SymmetryPlacement> output)
    {
        output.Clear();
        float mergeDist = MergeRadius(partSize);
        float centerSnap = mergeDist * 0.55f;

        if (symmetryCount <= 1)
        {
            output.Add(new SymmetryPlacement(pos, rot, mirrored: false));
            return;
        }

        if (isMirror2)
        {
            // Dead-center on the X mirror plane -> snap cleanly to center and emit ONE piece!
            if (MathF.Abs(pos.X - symOrigin.X) <= centerSnap)
            {
                output.Add(new SymmetryPlacement(pos with { X = symOrigin.X }, rot, mirrored: false));
                return;
            }
            output.Add(new SymmetryPlacement(pos, rot, mirrored: false));
            Vector3 mirroredPos = pos with { X = 2f * symOrigin.X - pos.X };
            if (Vector3.Distance(pos, mirroredPos) > mergeDist)
                output.Add(new SymmetryPlacement(mirroredPos, MirrorQuaternionX(rot), mirrored: true));
            return;
        }

        // Radial symmetry (3x, 4x, 6x) around radialAxis passing through symOrigin
        Vector3 axis = radialAxis.LengthSquared() > 1e-6f ? Vector3.Normalize(radialAxis) : Vector3.UnitZ;
        Vector3 rel = pos - symOrigin;
        float along = Vector3.Dot(rel, axis);
        Vector3 axialPoint = symOrigin + axis * along;
        Vector3 radial = pos - axialPoint;

        // Dead-center on the radial axis -> snap cleanly onto the axis and emit ONE piece!
        if (radial.Length() <= centerSnap)
        {
            output.Add(new SymmetryPlacement(axialPoint, rot, mirrored: false));
            return;
        }

        output.Add(new SymmetryPlacement(pos, rot, mirrored: false));
        float mergeDistSq = mergeDist * mergeDist;
        for (int k = 1; k < symmetryCount; k++)
        {
            float angle = MathF.Tau * k / symmetryCount;
            Quaternion q = Quaternion.CreateFromAxisAngle(axis, angle);
            Vector3 candPos = axialPoint + Vector3.Transform(radial, q);
            bool overlapsExisting = false;
            for (int j = 0; j < output.Count; j++)
            {
                if (Vector3.DistanceSquared(output[j].Position, candPos) <= mergeDistSq)
                {
                    overlapsExisting = true;
                    break;
                }
            }
            if (!overlapsExisting)
                output.Add(new SymmetryPlacement(candPos, Quaternion.Normalize(q * rot), mirrored: false));
        }
    }

    /// <summary>
    /// Computes the node-to-node KSP snapped transform of a held part onto a parent's snap socket.
    /// For grid pieces, preserves clean upright/grid-aligned orientation unless rotated by <paramref name="userRotOffset"/>.
    /// </summary>
    public static void ComputeNodeSnapTransform(
        Vector3 parentPos,
        Quaternion parentRot,
        SnapSocketDef parentSocket,
        IReadOnlyList<SnapSocketDef> childSockets,
        Quaternion userRotOffset,
        bool isGridPiece,
        out Vector3 childPos,
        out Quaternion childRot,
        out Vector3 snapWorldPos,
        out Vector3 snapWorldNormal)
    {
        snapWorldNormal = Vector3.Normalize(Vector3.Transform(parentSocket.LocalNormal, parentRot));
        snapWorldPos = parentPos + Vector3.Transform(parentSocket.LocalPosition, parentRot);

        // Pick the child socket whose rotated outward normal points most opposite to parentSocket's world normal.
        SnapSocketDef bestChild = childSockets[0];
        if (isGridPiece)
        {
            // Grid piece stays aligned to parent's orientation * userRotOffset; pick the child face facing -snapWorldNormal.
            Quaternion desiredRot = Quaternion.Normalize(parentRot * userRotOffset);
            float bestDot = float.MaxValue;
            for (int i = 0; i < childSockets.Count; i++)
            {
                Vector3 cWorldN = Vector3.Normalize(Vector3.Transform(childSockets[i].LocalNormal, desiredRot));
                float d = Vector3.Dot(cWorldN, snapWorldNormal);
                if (d < bestDot)
                {
                    bestDot = d;
                    bestChild = childSockets[i];
                }
            }
            childRot = desiredRot;
            childPos = snapWorldPos - Vector3.Transform(bestChild.LocalPosition, childRot);
            return;
        }

        // Non-grid vehicle/ship part: find the child socket with matching opposite local normal (or bottom/back default)
        float bestAlign = float.MaxValue;
        for (int i = 0; i < childSockets.Count; i++)
        {
            Vector3 cNorm = Vector3.Normalize(Vector3.Transform(childSockets[i].LocalNormal, userRotOffset));
            float d = Vector3.Dot(cNorm, parentSocket.LocalNormal);
            if (d < bestAlign)
            {
                bestAlign = d;
                bestChild = childSockets[i];
            }
        }
        ComputeAlignedTransform(parentPos, parentRot, parentSocket, bestChild, rollDegrees: 0f, out childPos, out childRot);
        // Apply user's extra rotation around the snapped socket pivot
        if (Quaternion.Dot(userRotOffset, Quaternion.Identity) < 0.9999f)
        {
            Quaternion spun = Quaternion.Normalize(childRot * userRotOffset);
            childRot = spun;
            childPos = snapWorldPos - Vector3.Transform(bestChild.LocalPosition, childRot);
        }
    }

    public static void ComputeAlignedTransform(
        Vector3 parentPos, Quaternion parentRot, SnapSocketDef parentSocket,
        SnapSocketDef childSocket, float rollDegrees,
        out Vector3 childPos, out Quaternion childRot)
    {
        Vector3 targetNormal = Vector3.Normalize(Vector3.Transform(parentSocket.LocalNormal, parentRot));
        Vector3 targetUp = Vector3.Normalize(Vector3.Transform(parentSocket.LocalUp, parentRot));
        Vector3 desiredChildNormal = -targetNormal;
        Vector3 childLocalN = Vector3.Normalize(childSocket.LocalNormal);
        Vector3 childLocalU = Vector3.Normalize(childSocket.LocalUp);

        float dot = Vector3.Dot(childLocalN, desiredChildNormal);
        Quaternion alignN;
        if (dot > 0.9999f) alignN = Quaternion.Identity;
        else if (dot < -0.9999f)
        {
            Vector3 ortho = MathF.Abs(childLocalN.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
            alignN = Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(childLocalN, ortho)), MathF.PI);
        }
        else
        {
            Vector3 axis = Vector3.Cross(childLocalN, desiredChildNormal);
            alignN = Quaternion.Normalize(new Quaternion(axis.X, axis.Y, axis.Z, 1f + dot));
        }

        Vector3 rotatedUp = Vector3.Transform(childLocalU, alignN);
        rotatedUp -= targetNormal * Vector3.Dot(rotatedUp, targetNormal);
        Vector3 projTargetUp = targetUp - targetNormal * Vector3.Dot(targetUp, targetNormal);
        Quaternion alignUp = Quaternion.Identity;
        if (rotatedUp.LengthSquared() > 1e-6f && projTargetUp.LengthSquared() > 1e-6f)
        {
            rotatedUp = Vector3.Normalize(rotatedUp);
            projTargetUp = Vector3.Normalize(projTargetUp);
            float uDot = Math.Clamp(Vector3.Dot(rotatedUp, projTargetUp), -1f, 1f);
            float angle = MathF.Acos(uDot);
            if (Vector3.Dot(Vector3.Cross(rotatedUp, projTargetUp), targetNormal) < 0f) angle = -angle;
            alignUp = Quaternion.CreateFromAxisAngle(targetNormal, angle);
        }

        Quaternion roll = MathF.Abs(rollDegrees) > 1e-4f
            ? Quaternion.CreateFromAxisAngle(targetNormal, rollDegrees * (MathF.PI / 180f))
            : Quaternion.Identity;

        childRot = Quaternion.Normalize(roll * alignUp * alignN);
        Vector3 worldAnchor = parentPos + Vector3.Transform(parentSocket.LocalPosition, parentRot);
        childPos = worldAnchor - Vector3.Transform(childSocket.LocalPosition, childRot);
    }

    public static Quaternion MirrorQuaternionX(Quaternion q) => new(q.X, -q.Y, -q.Z, q.W);

    /// <summary>Quantizes a point onto a uniform grid step (returns unchanged when step &lt;= 0).</summary>
    public static Vector3 Quantize(Vector3 p, float gridStep)
    {
        if (gridStep <= 1e-5f) return p;
        return new Vector3(
            MathF.Round(p.X / gridStep) * gridStep,
            MathF.Round(p.Y / gridStep) * gridStep,
            MathF.Round(p.Z / gridStep) * gridStep);
    }

    /// <summary>Returns the distance from point <paramref name="p"/> to ray (<paramref name="origin"/>, <paramref name="dir"/>), or +Inf if behind ray.</summary>
    public static float RayPointDistance(Vector3 origin, Vector3 dir, Vector3 p, out float alongRay)
    {
        Vector3 rel = p - origin;
        alongRay = Vector3.Dot(rel, dir);
        if (alongRay <= 0.05f) return float.MaxValue;
        return Vector3.Cross(dir, rel).Length();
    }
}
