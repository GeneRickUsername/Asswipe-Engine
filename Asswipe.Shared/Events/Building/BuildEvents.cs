using Silk.NET.Maths;
namespace Asswipe.Shared.Events.Building;

/// <summary>Raised on whoever works on a step, and sent to all, for as long as it takes. Only where the world runs.</summary>
/// <param name="Point">Where, in the world.</param>
public record struct BuildWorkedEvent(Data.Building.BuildMove Move, Silk.NET.Maths.Vector3D<double> Point, float Seconds);

/// <summary>Sent when a step forward is finished, before it counts, to find out how well it was done.</summary>
/// <param name="Tool">What the tool is worth on the roll.</param>
/// <param name="Quality">-2 to 2. Null: its material is ruined and the step has to be done again.</param>
public record struct BuildRollEvent(Entity Actor, Prototypes.Building.BuildStepPrototype Step, int Tool, int? Quality = 0);

/// <summary>Raised on whoever finished a step.</summary>
/// <param name="Step">A <see cref="Prototypes.Building.BuildStepPrototype"/>.</param>
/// <param name="Undo">It was taken apart.</param>
/// <param name="Quality">How well it was done; null when it was ruined.</param>
public record struct BuildStepDoneEvent(string Step, bool Undo, Entity Grid, int? Quality);

/// <summary>Sent when building made something: a loose item, or a ship. Whoever runs the world gives it its place in it.</summary>
public record struct BuildMadeEvent(Entity Made, bool Grid);

/// <summary>Sent to ask whether something lies around for anyone to use. Cancelled: someone has it.</summary>
public record struct BuildReachForEvent(Entity Item, bool Cancelled = false);

/// <summary>Sent just before something is gone because it was built in.</summary>
public record struct BuildUsedUpEvent(Entity Actor, Entity Item);
