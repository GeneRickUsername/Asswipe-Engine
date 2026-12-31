namespace Asswipe.Shared.Data.Machines;

/// <summary>A note someone wrote. Its number is its own among all notes, so a wire can say which one is meant.</summary>
public sealed class Note
{
    public int Number;
    public string Text = string.Empty;
}
