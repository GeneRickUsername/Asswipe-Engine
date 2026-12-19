using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Physics;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace Asswipe.Systems.Physics;

/// <summary>A collider set built into one Bepu shape (plain shape for a single centred collider, else a compound).</summary>
public struct CompoundShape
{
    public TypedIndex Shape;
    public BodyInertia Inertia;
    /// <summary>Centre of mass in the entity frame; the body's pose is the entity pose plus this (rotated). Zero for a plain shape.</summary>
    public Vector3 Center;
    public int ShapeCount;
    public bool IsCompound;
}

