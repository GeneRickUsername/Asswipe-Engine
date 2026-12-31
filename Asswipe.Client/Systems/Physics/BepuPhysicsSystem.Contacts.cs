using BepuPhysics;
using BepuPhysics.CollisionDetection;

namespace Asswipe.Systems.Physics;

public sealed partial class BepuPhysicsSystem
{
    /// <summary>Looks for the one of two bodies in a contact that isn't the one that asks.</summary>
    private struct OtherBody(int self) : BepuUtilities.IForEach<int>
    {
        public int Index = -1;
        public void LoopBody(int body)
        {
            int index = body & Bodies.BodyReferenceMask;
            if (index != self) Index = index;
        }
    }

    /// <summary>Whether an awake body touches something in this step, and which body that is. Null for what stands still.</summary>
    public bool Touches(BodyHandle handle, out BodyHandle? other)
    {
        other = null;
        var simulation = _physics.Simulation;
        var body = simulation.Bodies[handle];
        if (!body.Awake) return false;
        bool touches = false;
        var constraints = body.Constraints;
        for (int i = 0; i < constraints.Count && other == null; i++)
        {
            var constraint = constraints[i].ConnectingConstraintHandle;
            if (!NarrowPhase.IsContactConstraintType(simulation.Solver.HandleToConstraint[constraint.Value].TypeId)) continue;
            touches = true;
            var found = new OtherBody(body.MemoryLocation.Index);
            simulation.Solver.EnumerateConnectedRawBodyReferences(constraint, ref found);
            if (found.Index >= 0) other = simulation.Bodies.ActiveSet.IndexToHandle[found.Index];
        }
        return touches;
    }

    /// <summary>A body of someone's ragdoll, or of someone standing.</summary>
    public bool IsLimb(BodyHandle handle) => _physics.CollisionGroups.Get(handle) != 0;
}
