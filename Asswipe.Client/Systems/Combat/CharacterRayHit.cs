using System.Numerics;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>A ray or sweep that found a character's bone collider.</summary>
public readonly record struct CharacterRayHit(Entity Target, string Bone, BoneColliderDefinition Collider, Vector3D<double> Point, Vector3 Normal, float Distance);

