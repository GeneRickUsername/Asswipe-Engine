namespace Asswipe.Shared.Data.Skills;

/// <summary>One line of a character sheet.</summary>
/// <param name="Explained">What it does, in one line.</param>
public readonly record struct SheetEntry(string Name, string Value, string Explained);
