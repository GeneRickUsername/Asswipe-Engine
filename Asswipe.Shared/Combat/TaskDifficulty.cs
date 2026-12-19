namespace Asswipe.Shared.Combat;

/// <summary>How hard a task is: the modifier moves the roll (a trivial task is rolled at -90).</summary>
public enum TaskDifficulty : sbyte { Trivial = -90, Easy = -80, Average = -40, Difficult = 0, VeryDifficult = 10 }

