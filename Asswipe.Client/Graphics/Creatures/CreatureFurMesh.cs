using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Client.Graphics.Creatures;

/// <summary>
/// Evaluates per-part <see cref="CreatureFur"/> overrides and bone-local <see cref="FurBrushStroke"/> stamps
/// onto a creature's welded mesh, producing a compact masked fur sub-mesh (only furry triangles, with per-vertex
/// normalized fur length in <see cref="Vertex.Color"/>.W) for procedural shell-texturing.
/// </summary>
public static class CreatureFurMesh
{
    public const string KeySuffix = ":fur";

    /// <summary>Returns true if the creature has any active fur on its body, any attached part, or any grow brush stroke.</summary>
    public static bool HasAnyFur(CreaturePrototype creature)
    {
        if (creature.Fur is { Active: true }) return true;
        for (int i = 0; i < creature.Parts.Count; i++)
            if (creature.Parts[i].Fur is { Active: true }) return true;
        for (int i = 0; i < creature.FurBrushes.Count; i++)
            if (creature.FurBrushes[i].LengthScale > 0.02f) return true;
        return false;
    }

    /// <summary>
    /// Computes the effective global <see cref="CreatureFur"/> envelope (maximum length across parts/brushes)
    /// and a masked <see cref="MeshData"/> containing only triangles with non-zero fur, packing each vertex's
    /// local length multiplier (<c>0..1</c>) into <see cref="Vertex.Color"/>.W.
    /// </summary>
    public static (CreatureFur? EffectiveFur, MeshData? MaskedMesh) Build(
        CreaturePrototype creature,
        MeshData sourceMesh,
        BoneSource[] sources)
    {
        if (!HasAnyFur(creature) || sourceMesh.Skeleton is not { } skel || sourceMesh.Vertices.Length == 0)
            return (null, null);

        // Pick primary fur parameters from body (or first furry part, or Plush fallback if only grow brushes exist)
        CreatureFur baseParams = creature.Fur is { Active: true } bf
            ? bf
            : creature.Parts.FirstOrDefault(p => p.Fur is { Active: true })?.Fur
              ?? CreatureFur.FromPreset(FurPreset.Plush)!;

        // Compute maximum possible fur length across body, parts, and grow brushes so per-vertex scale stays in [0..1]
        float maxLen = creature.Fur?.Length ?? 0f;
        for (int i = 0; i < creature.Parts.Count; i++)
        {
            var pf = creature.Parts[i].Fur;
            if (pf != null && pf.Length > maxLen) maxLen = pf.Length;
        }
        if (maxLen < 0.002f) maxLen = baseParams.Length;

        float maxBrushScale = 1f;
        for (int i = 0; i < creature.FurBrushes.Count; i++)
            if (creature.FurBrushes[i].LengthScale > maxBrushScale)
                maxBrushScale = Math.Min(creature.FurBrushes[i].LengthScale, 2.0f);

        float envelopeLen = Math.Clamp(maxLen * maxBrushScale, 0.004f, 0.075f);
        var effective = new CreatureFur
        {
            Length = envelopeLen,
            Density = baseParams.Density,
            Clumpiness = baseParams.Clumpiness,
            Droop = baseParams.Droop,
            Thickness = baseParams.Thickness,
            Shells = baseParams.Shells,
            TipColor = baseParams.TipColor,
            TipMix = baseParams.TipMix,
        };

        // Precompute bind-pose world positions for every bone-local fur brush stroke
        var brushes = new List<(Vector3 Center, float Radius, float TargetLen)>(creature.FurBrushes.Count);
        for (int i = 0; i < creature.FurBrushes.Count; i++)
        {
            var b = creature.FurBrushes[i];
            if (b.Radius <= 1e-4f || string.IsNullOrEmpty(b.Bone)) continue;
            if (!skel.BoneInfo.TryGetValue(b.Bone, out var info)) continue;
            if (!Matrix4x4.Invert(info.InvBindPose, out var boneWorld)) continue;
            Vector3 worldCenter = Vector3.Transform(b.LocalPos, boneWorld);
            float targetLen = Math.Clamp(baseParams.Length * Math.Clamp(b.LengthScale, 0f, 2f), 0f, envelopeLen);
            brushes.Add((worldCenter, Math.Clamp(b.Radius, 0.01f, 0.6f), targetLen));
        }

        // Compute per-vertex fur length (m) smoothly blended across bone shares + bone-local brush stamps!
        float bodyLen = creature.Fur?.Length ?? 0f;
        float PartLenOfBone(int boneIdx)
        {
            if (boneIdx < 0 || boneIdx >= sources.Length) return bodyLen;
            int jointIdx = sources[boneIdx].Joint;
            if (jointIdx < 0 || jointIdx >= creature.Parts.Count) return bodyLen;
            return creature.Parts[jointIdx].Fur is { } own ? own.Length : bodyLen;
        }

        int vCount = sourceMesh.Vertices.Length;
        var scales = new float[vCount];
        for (int vi = 0; vi < vCount; vi++)
        {
            ref readonly var v = ref sourceMesh.Vertices[vi];
            float lenSum = 0f, wSum = 0f;
            for (int k = 0; k < 4; k++)
            {
                float w = v.BoneWeights[k];
                if (w <= 0f) continue;
                lenSum += PartLenOfBone((int)v.BoneIndices[k]) * w;
                wSum += w;
            }
            float localLen = wSum > 1e-4f ? lenSum / wSum : bodyLen;

            // Apply bone-local zero-texture brush strokes in chronological paint order (crisp core plateau + feathered rim!)
            for (int bi = 0; bi < brushes.Count; bi++)
            {
                var (center, rad, targetLen) = brushes[bi];
                float d = Vector3.Distance(v.Position, center);
                if (d >= rad) continue;
                float u = Math.Clamp((rad - d) / (rad * 0.55f), 0f, 1f);
                float smooth = u * u * (3f - 2f * u);
                localLen = float.Lerp(localLen, targetLen, smooth);
            }

            scales[vi] = Math.Clamp(localLen / envelopeLen, 0f, 1f);
        }

        // Build compact triangle list skipping completely bald triangles (0 overdraw on paws/snouts/eyes!)
        var srcIdx = sourceMesh.Indices;
        var furIndices = new List<uint>(srcIdx.Length);
        var furVerts = (Vertex[])sourceMesh.Vertices.Clone();
        for (int vi = 0; vi < vCount; vi++)
            furVerts[vi].Color = new Vector4(furVerts[vi].Color.X, furVerts[vi].Color.Y, furVerts[vi].Color.Z, scales[vi]);

        for (int ti = 0; ti + 2 < srcIdx.Length; ti += 3)
        {
            uint i0 = srcIdx[ti], i1 = srcIdx[ti + 1], i2 = srcIdx[ti + 2];
            if (scales[i0] > 0.005f || scales[i1] > 0.005f || scales[i2] > 0.005f)
            {
                furIndices.Add(i0);
                furIndices.Add(i1);
                furIndices.Add(i2);
            }
        }

        if (furIndices.Count == 0) return (null, null);
        return (effective, new MeshData(furVerts, furIndices.ToArray(), skel));
    }
}
