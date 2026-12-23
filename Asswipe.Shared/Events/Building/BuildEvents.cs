namespace Asswipe.Shared.Events.Building;

/// <summary>Raised on whoever works on a step, and sent to all, for as long as it takes. Only where the world runs.</summary>
/// <param name="Point">Where, in the world.</param>
public record struct BuildWorkedEvent(Data.Building.BuildMove Move, System.Numerics.Vector3 Point, float Seconds);

/// <summary>Raised on whoever finished a step.</summary>
/// <param name="Step">A <see cref="Prototypes.Building.BuildStepPrototype"/>.</param>
/// <param name="Undo">It was taken apart.</param>
public record struct BuildStepDoneEvent(string Step, bool Undo, Entity Grid);

/// <summary>Sent when building made something: a loose item, or a ship. Whoever runs the world gives it its place in it.</summary>
public record struct BuildMadeEvent(Entity Made, bool Grid);

/// <summary>Sent to ask whether something lies around for anyone to use. Cancelled: someone has it.</summary>
public record struct BuildReachForEvent(Entity Item, bool Cancelled = false);

/// <summary>Sent just before something is gone because it was built in.</summary>
public record struct BuildUsedUpEvent(Entity Actor, Entity Item);
