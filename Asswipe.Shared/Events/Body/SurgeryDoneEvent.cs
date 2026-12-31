using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Events.Body;

/// <summary>Raised on whoever finished a step of surgery.</summary>
/// <param name="Quality">How it went: null did harm, below 0 worked badly, above 0 better than usual.</param>
public record struct SurgeryDoneEvent(Entity Patient, SurgeryStepPrototype Step, Wound? Wound, int? Quality);
