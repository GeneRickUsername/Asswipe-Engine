namespace Asswipe.Shared.Data.Skills;

/// <summary>One part of a character sheet. It stays, also with nothing in it.</summary>
public sealed record SheetSection(string Title, List<SheetEntry> Entries);
